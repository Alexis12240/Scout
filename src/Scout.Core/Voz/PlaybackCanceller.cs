using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Scout.Core;

/// <summary>Takes away from the microphone what the computer itself is playing, so that «Hey Scout» is heard over a song.
/// It learns how the speakers sound from the microphone (delay and room, up to 320 ms) with a Kalman filter in frequency,
/// which keeps what it learnt while somebody talks. 16 kHz mono. The sound stays in memory and is zeroed.</summary>
public sealed class PlaybackCanceller
{
    const int Rate = PcmAudioResampler.TargetSampleRate;
    const int Hop = 256, Size = Hop * 2, Bins = Hop + 1, Parts = 20;
    /// <summary>What is playing arrives a little after the microphone that hears it: the microphone waits this long.</summary>
    const int Wait = 768;
    /// <summary>With the computer busy it may arrive later. The microphone waits up to this long for it: without it the song
    /// stays, and what was learnt of the room is spoiled for a second.</summary>
    const int Late = 4800;
    /// <summary>The clocks of both are only good to some milliseconds: a sound may seem to be heard before it was played, and
    /// that could not be learnt. What plays is taken this much before its time.</summary>
    const int Ahead = 160;
    /// <summary>When a program plays again, or the computer chokes, the song jumps some milliseconds. That is looked for in the
    /// last eighth of a second, up to this far (50 ms were measured), and what was learnt of the room is kept.</summary>
    const int Jump = 800, Looked = 2048, LookEvery = 2;
    /// <summary>When nothing is taken away for half a second, the song is looked for further, in the last half second: heard before
    /// Windows says that it was played, it can never be learnt.</summary>
    const int Wide = 8192, Before = 3200, After = 4800, Stuck = 32;
    const int Kept = Rate * 2;
    /// <summary>How much of what it knows it still believes a moment later. With more, a small jump in the sound of Windows
    /// took seconds to be learnt; with less, a voice over the song spoils it.</summary>
    const float Keep = .998f;
    const float Unsure = .1f;
    /// <summary>How much of what is left counts as somebody talking, which stops the learning. Part of it is the song itself:
    /// counting it whole, it took three seconds to follow a song that came back a little earlier or later.</summary>
    const float Talking = .5f;
    /// <summary>Arrivals looked at to know when a sample was heard: the earliest is the one nobody delayed.</summary>
    const int Arrivals = 24;

    readonly object sync = new();
    readonly float[] played = new float[Kept];
    long playedUntil = long.MinValue / 2, soundUntil = long.MinValue / 2;

    float[] waiting = new float[Rate / 2];
    int waitingCount;
    long heardCount, taken;
    long? start;
    long earliest = long.MaxValue;
    int arrivals;
    long shift, settled;

    readonly Complex[] work = new Complex[Size], echo = new Complex[Bins], error = new Complex[Bins];
    readonly Complex[][] history = New(), path = New();
    readonly float[][] doubt = [.. Enumerable.Range(0, Parts).Select(_ => new float[Bins])];
    readonly float[] before = new float[Hop], reference = new float[Hop], block = new float[Hop], voice = new float[Bins], total = new float[Bins];
    float powerIn, powerOut;
    int newest, turn;
    readonly float[] lately = new float[Looked], guessed = new float[Looked];
    readonly Complex[] search = new Complex[Looked * 2];
    readonly float[] pair = new float[Size];
    readonly Complex[][] older = [.. Enumerable.Range(0, Parts + (Looked / Hop)).Select(_ => new Complex[Bins])];
    /// <summary>The room as it was the last time that almost nothing of the song was left.</summary>
    readonly Complex[][] well = New();
    readonly float[][] wellDoubt = [.. Enumerable.Range(0, Parts).Select(_ => new float[Bins])];
    bool known, forgot;
    int looked, seen;
    readonly float[] wide = new float[Wide];
    Complex[]? wideSearch;
    int stuck, tries;
    int? once;

    public PlaybackCanceller() => Reset();

    static Complex[][] New() => [.. Enumerable.Range(0, Parts).Select(_ => new Complex[Bins])];

    /// <summary>Forgets the sound, and what it had learnt of the room.</summary>
    public void Reset()
    {
        lock (sync)
        {
            foreach (var part in new[] { work, echo, error, search }.Concat(older).Concat(well).Append(wideSearch ?? []))
            {
                Array.Clear(part);
            }

            Forget();
            foreach (float[] sound in new[] { played, waiting, before, reference, block, voice, total, lately, guessed, pair, wide })
            {
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(sound.AsSpan()));
            }

            playedUntil = soundUntil = long.MinValue / 2;
            waitingCount = arrivals = newest = turn = 0;
            heardCount = taken = shift = settled = 0;
            looked = seen = stuck = tries = 0;
            once = null;
            known = false;
            start = null;
            earliest = long.MaxValue;
            powerIn = powerOut = 0;
        }
    }

    /// <summary>What the computer began to play at that moment, in seconds of any clock that is also given to <see cref="Hear"/>.</summary>
    public void Play(ReadOnlySpan<float> samples, double at)
    {
        lock (sync)
        {
            long from = (long)Math.Round(at * Rate);
            if (Math.Abs(from - playedUntil) < Rate / 100)
            {
                from = playedUntil; // The same sound going on: the clock only tells to about a millisecond.
            }
            else if (from < playedUntil)
            {
                return;
            }
            else
            {
                Forget();
                for (long i = Math.Max(playedUntil, from - Kept); i < from; i++)
                {
                    played[Slot(i)] = 0;
                }
            }

            float loudest = 0;
            for (int i = 0; i < samples.Length; i++)
            {
                played[Slot(from + i)] = samples[i];
                loudest = Math.Max(loudest, Math.Abs(samples[i]));
            }

            playedUntil = from + samples.Length;
            if (loudest > .0005f)
            {
                soundUntil = playedUntil;
            }
        }
    }

    /// <summary>What the microphone heard until now, without what was playing. It comes out about 50 ms later, and more only while a piece of what plays is missing.</summary>
    public float[] Hear(ReadOnlySpan<float> microphone, double now)
    {
        lock (sync)
        {
            if (waitingCount + microphone.Length > waiting.Length)
            {
                var larger = new float[(waitingCount + microphone.Length) * 2];
                waiting.AsSpan(0, waitingCount).CopyTo(larger);
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(waiting.AsSpan()));
                waiting = larger;
            }

            microphone.CopyTo(waiting.AsSpan(waitingCount));
            waitingCount += microphone.Length;
            heardCount += microphone.Length;
            Place((long)Math.Round(now * Rate) - heardCount);

            int blocks = Math.Max(0, waitingCount - Wait) / Hop;
            for (int b = 0; b < blocks; b++)
            {
                long ends = start!.Value + taken + ((b + 1) * Hop) + Ahead - shift;
                // Long after the last piece nothing is playing any more: there is nothing to wait for.
                if (ends > playedUntil && ends <= playedUntil + Late && waitingCount - (b * Hop) < Late)
                {
                    blocks = b;
                }
            }

            return Clean(blocks);
        }
    }

    /// <summary>What was still waiting, when the microphone closes: the end of the last word.</summary>
    public float[] Rest()
    {
        lock (sync)
        {
            int left = waitingCount, blocks = (left + Hop - 1) / Hop;
            if (left == 0 || start is null)
            {
                return [];
            }

            if (waiting.Length < blocks * Hop)
            {
                var larger = new float[blocks * Hop];
                waiting.AsSpan(0, left).CopyTo(larger);
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(waiting.AsSpan()));
                waiting = larger;
            }

            waiting.AsSpan(left, (blocks * Hop) - left).Clear();
            waitingCount = blocks * Hop;
            float[] clean = Clean(blocks);
            Array.Resize(ref clean, left);
            return clean;
        }
    }

    /// <summary>The first blocks that wait, without what was playing.</summary>
    float[] Clean(int blocks)
    {
        var clean = new float[blocks * Hop];
        for (int b = 0; b < blocks; b++)
        {
            var into = clean.AsSpan(b * Hop, Hop);
            waiting.AsSpan(b * Hop, Hop).CopyTo(into);
            long at = start!.Value + taken + Ahead - shift;
            taken += Hop;
            if (at > soundUntil + (Parts * Hop))
            {
                continue; // Nothing is playing, nor still sounding in the room.
            }

            Take(at, reference);
            into.CopyTo(Moved(wide));
            Subtract(into);
            if (Astray(at) is var away and not 0)
            {
                shift += away;
                settled = shift;
                known = false;
                Forget();
                Remember(at - away);
                continue;
            }

            if (++looked >= LookEvery)
            {
                looked = 0;
                if (Jumped(at) is { } far)
                {
                    shift += far;
                    Follow(at - far);
                }
            }
        }

        int used = blocks * Hop;
        waiting.AsSpan(used, waitingCount - used).CopyTo(waiting);
        waitingCount -= used;
        waiting.AsSpan(waitingCount, used).Clear();
        return clean;
    }

    /// <summary>What was playing from that moment.</summary>
    void Take(long at, Span<float> into)
    {
        for (int i = 0; i < into.Length; i++)
        {
            into[i] = at + i < playedUntil && at + i >= playedUntil - Kept ? played[Slot(at + i)] : 0;
        }
    }

    /// <summary>How many samples later than expected the song is heard now: what is heard looks like what was expected, moved. Null when
    /// there is nothing to change; 0 when it comes back after a silence to where it was, and only the room has to be remembered.</summary>
    int? Jumped(long at)
    {
        if (powerIn > 1e-4f && powerOut < powerIn * .05f)
        {
            forgot = false;
            for (int p = 0; p < Parts; p++)
            {
                path[p].CopyTo(well[p], 0);
                doubt[p].CopyTo(wellDoubt[p], 0);
            }

            known = true;
        }

        if (!known || powerIn < 1e-4f || powerOut < powerIn * .1f)
        {
            seen = 0;
            return null;
        }

        // What would be heard now with the room as it was when it was well known.
        long from = at - Looked + Hop;
        for (int n = 0; n < Looked / Hop; n++)
        {
            Array.Clear(echo);
            for (int q = 0; q < Parts; q++)
            {
                Complex[] sound = older[(n - q + older.Length) % older.Length];
                if (n == 0 || q == 0)
                {
                    Spectrum(from + ((n - q) * Hop), sound);
                }

                for (int k = 0; k < Bins; k++)
                {
                    echo[k] += sound[k] * well[q][k];
                }
            }

            Mirror(echo);
            Fft(work, back: true);
            for (int i = 0; i < Hop; i++)
            {
                guessed[(n * Hop) + i] = (float)work[Hop + i].Real;
            }
        }

        // Both at once, one in each half of the complex numbers.
        double heard = 0, expected = 0;
        for (int i = 0; i < Looked; i++)
        {
            search[i] = new Complex(lately[i], guessed[i]);
            search[Looked + i] = 0;
            heard += lately[i] * lately[i];
            expected += guessed[i] * guessed[i];
        }

        if (heard < .001 || expected < heard * .2 || expected > heard * 2.5)
        {
            seen = 0;
            return null; // Not enough of it yet, or somebody talks louder.
        }

        int size = search.Length;
        double whole = Alike(search, heard, expected);
        int best = 0;
        for (int far = -Jump; far <= Jump; far++)
        {
            if (search[(far + size) % size].Real > search[(best + size) % size].Real)
            {
                best = far;
            }
        }

        double like = search[(best + size) % size].Real / whole, still = search[0].Real / whole;
        if (forgot && like > .5 && Math.Abs(best) <= 2)
        {
            seen = 0;
            return best;
        }

        best = like > .3 && Math.Abs(best) > 2 && like > still * 1.5 ? best : 0;
        // Very clear, or twice in the same place: a note alone also looks like itself a little later.
        bool sure = best != 0 && ((like > .5 && like > still * 3) || Math.Abs(best - seen) <= 2);
        seen = sure ? 0 : best;
        return sure ? best : null;
    }

    /// <summary>How much two sounds, one in each half of the complex numbers, are alike at each distance. Returns what it would be if they were the same.</summary>
    static double Alike(Complex[] search, double first, double second)
    {
        int size = search.Length;
        Fft(search, back: false);
        double whole = 0, floor = Math.Sqrt(first * second) * size * 1e-5;
        for (int k = 0; k <= size / 2; k++)
        {
            Complex one = search[k], other = Complex.Conjugate(search[(size - k) % size]);
            Complex both = (one + other) * Complex.Conjugate((one - other) / Complex.ImaginaryOne) / 4;
            // Every tone counts about the same: a long note is like itself in many places, all of them together only in one.
            double strong = both.Magnitude;
            both /= strong + floor;
            whole += strong / (strong + floor) * 2 / size;
            search[k] = both;
            search[(size - k) % size] = Complex.Conjugate(both);
        }

        Fft(search, back: true);
        return whole;
    }

    static Span<float> Moved(float[] sound)
    {
        sound.AsSpan(Hop).CopyTo(sound);
        return sound.AsSpan(sound.Length - Hop);
    }

    /// <summary>How far the song is from where it could be learnt, or 0. Only looked for while nothing of it is taken away.</summary>
    int Astray(long at)
    {
        if (powerIn < 1e-4f || powerOut < powerIn * .7f)
        {
            stuck = tries = 0;
            once = null;
            return 0;
        }

        // With headphones the microphone never hears it: after some tries, only every two seconds.
        if (++stuck < Stuck || stuck % (tries < 8 ? Stuck / 2 : Stuck * 4) != 0)
        {
            return 0;
        }

        tries++;
        Complex[] both = wideSearch ??= new Complex[Wide * 2];
        long from = at - Wide + Hop;
        double heard = 0, sounded = 0;
        for (int i = 0; i < Wide; i++)
        {
            float song = from + i < playedUntil && from + i >= playedUntil - Kept ? played[Slot(from + i)] : 0;
            both[i] = new Complex(wide[i], song);
            both[Wide + i] = 0;
            heard += wide[i] * wide[i];
            sounded += song * song;
        }

        if (heard < .001 || sounded < .001)
        {
            return 0;
        }

        double whole = Alike(both, heard, sounded);
        int size = both.Length, best = -Before;
        for (int far = -Before; far <= After; far++)
        {
            if (both[(far + size) % size].Real > both[(best + size) % size].Real)
            {
                best = far;
            }
        }

        bool same = once is { } last && Math.Abs(best - last) <= 3;
        once = best;
        if (!same || both[(best + size) % size].Real < whole * .08)
        {
            return 0;
        }

        // Where it is learnt by itself there is nothing to move.
        once = null;
        return best is >= Ahead / 4 and < (Parts - 4) * Hop ? 0 : best - Ahead;
    }

    /// <summary>Goes on from another moment of what plays, with the room as it was learnt.</summary>
    void Follow(long at)
    {
        for (int p = 0; p < Parts; p++)
        {
            well[p].CopyTo(path[p], 0);
            wellDoubt[p].CopyTo(doubt[p], 0);
        }

        forgot = false;
        Remember(at);
        Array.Clear(voice);
        powerIn = powerOut = 0;
    }

    void Remember(long at)
    {
        for (int p = 0; p < Parts; p++)
        {
            Spectrum(at - (p * Hop), history[(newest + p) % Parts]);
        }

        Take(at, before);
    }

    /// <summary>The spectrum of the piece that begins at that moment, with the one before it.</summary>
    void Spectrum(long at, Complex[] into)
    {
        Take(at - Hop, pair);
        for (int i = 0; i < Size; i++)
        {
            work[i] = pair[i];
        }

        Fft(work, back: false);
        Array.Copy(work, into, Bins);
    }

    static int Slot(long at) => (int)(((at % Kept) + Kept) % Kept);

    /// <summary>When the first sample was heard, by the arrival that was delayed the least.</summary>
    void Place(long arrival)
    {
        earliest = Math.Min(earliest, arrival);
        if (start is null || (arrivals < Arrivals && arrival < start - 80))
        {
            start = arrival;
            shift = 0;
            Forget();
        }

        if (++arrivals < Arrivals)
        {
            return;
        }

        if (Math.Abs(earliest - start.Value) > 80)
        {
            // The microphone stopped for a while, or its clock is not the one of the computer. While a song is followed it is
            // already known where it is: only the count changes.
            shift += earliest - start.Value;
            start = earliest;
            if (Math.Abs(shift - settled) > Jump)
            {
                shift = settled;
                Forget();
            }
        }

        arrivals = 0;
        earliest = long.MaxValue;
    }

    /// <summary>After a silence the same sound comes some samples earlier or later, and correcting what it knew took seconds:
    /// from nothing it learns in half a second.</summary>
    void Forget()
    {
        foreach (Complex[] part in path.Concat(history))
        {
            Array.Clear(part);
        }

        forgot = true;
        Array.Clear(voice);
        powerIn = powerOut = 0;
        foreach (float[] part in doubt)
        {
            Array.Fill(part, Unsure);
        }
    }

    void Subtract(Span<float> microphone)
    {
        newest = (newest + Parts - 1) % Parts;
        for (int i = 0; i < Hop; i++)
        {
            work[i] = before[i];
            work[Hop + i] = before[i] = reference[i];
        }

        Fft(work, back: false);
        Array.Copy(work, history[newest], Bins);
        Array.Clear(echo);
        for (int p = 0; p < Parts; p++)
        {
            Complex[] sound = history[(newest + p) % Parts], room = path[p];
            for (int k = 0; k < Bins; k++)
            {
                echo[k] += sound[k] * room[k];
            }
        }

        Mirror(echo);
        Fft(work, back: true);
        lately.AsSpan(Hop).CopyTo(lately);
        float loudIn = 0, loudOut = 0;
        for (int i = 0; i < Hop; i++)
        {
            float expected = (float)work[Hop + i].Real;
            lately[Looked - Hop + i] = microphone[i];
            block[i] = microphone[i] - expected;
            loudIn += microphone[i] * microphone[i];
            loudOut += block[i] * block[i];
        }

        for (int i = 0; i < Hop; i++)
        {
            work[i] = 0;
            work[Hop + i] = block[i];
        }

        Fft(work, back: false);
        Array.Copy(work, error, Bins);
        for (int k = 0; k < Bins; k++)
        {
            voice[k] = (.8f * voice[k]) + (.2f * Power(error[k]));
            total[k] = (Talking * voice[k]) + 1e-6f;
        }

        for (int p = 0; p < Parts; p++)
        {
            Complex[] sound = history[(newest + p) % Parts];
            float[] unsure = doubt[p];
            for (int k = 0; k < Bins; k++)
            {
                total[k] += Power(sound[k]) * unsure[k];
            }
        }

        for (int p = 0; p < Parts; p++)
        {
            Complex[] sound = history[(newest + p) % Parts], room = path[p];
            float[] unsure = doubt[p];
            for (int k = 0; k < Bins; k++)
            {
                float step = unsure[k] / total[k];
                room[k] += Complex.Conjugate(sound[k]) * error[k] * step;
                unsure[k] = Math.Max(1e-7f, (Keep * Keep * (1 - (.5f * step * Power(sound[k]))) * unsure[k]) + ((1 - (Keep * Keep)) * Power(room[k])));
            }
        }

        // A few parts each time are held to what a room can do: all of them would cost five times more for the same.
        for (int n = 0; n < 4; n++)
        {
            Complex[] room = path[turn = (turn + 1) % Parts];
            Mirror(room);
            Fft(work, back: true);
            Array.Clear(work, Hop, Hop);
            Fft(work, back: false);
            Array.Copy(work, room, Bins);
        }

        // Before it has learnt, or when what plays is not what the microphone hears (headphones), it is left as it was.
        powerIn = (.9f * powerIn) + (.1f * loudIn);
        powerOut = (.9f * powerOut) + (.1f * loudOut);
        if (powerOut < powerIn)
        {
            block.CopyTo(microphone);
        }
        else if (powerOut > powerIn * 1.5f)
        {
            Forget(); // It adds instead of taking away: the speakers, the volume or the place changed.
        }
    }

    void Mirror(Complex[] half)
    {
        Array.Copy(half, work, Bins);
        for (int k = 1; k < Hop; k++)
        {
            work[Size - k] = Complex.Conjugate(half[k]);
        }
    }

    static float Power(Complex value) => (float)((value.Real * value.Real) + (value.Imaginary * value.Imaginary));

    static readonly Complex[] Turns = [.. Enumerable.Range(0, Wide).Select(k => Complex.FromPolarCoordinates(1, -Math.PI * k / Wide))];

    static void Fft(Complex[] a, bool back)
    {
        for (int i = 1, j = 0; i < a.Length; i++)
        {
            int bit = a.Length >> 1;
            for (; (j & bit) != 0; bit >>= 1)
            {
                j ^= bit;
            }

            j ^= bit;
            if (i < j)
            {
                (a[i], a[j]) = (a[j], a[i]);
            }
        }

        for (int length = 2; length <= a.Length; length <<= 1)
        {
            int half = length / 2, stride = Turns.Length * 2 / length;
            for (int i = 0; i < a.Length; i += length)
            {
                for (int k = 0; k < half; k++)
                {
                    Complex turned = a[i + k + half] * (back ? Complex.Conjugate(Turns[k * stride]) : Turns[k * stride]);
                    a[i + k + half] = a[i + k] - turned;
                    a[i + k] += turned;
                }
            }
        }

        if (back)
        {
            for (int i = 0; i < a.Length; i++)
            {
                a[i] /= a.Length;
            }
        }
    }
}
