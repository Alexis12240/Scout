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

    readonly Complex[] work = new Complex[Size], echo = new Complex[Bins], error = new Complex[Bins];
    readonly Complex[][] history = New(), path = New();
    readonly float[][] doubt = [.. Enumerable.Range(0, Parts).Select(_ => new float[Bins])];
    readonly float[] before = new float[Hop], reference = new float[Hop], block = new float[Hop], voice = new float[Bins], total = new float[Bins];
    float powerIn, powerOut;
    int newest, turn;

    public PlaybackCanceller() => Reset();

    static Complex[][] New() => [.. Enumerable.Range(0, Parts).Select(_ => new Complex[Bins])];

    /// <summary>Forgets the sound, and what it had learnt of the room.</summary>
    public void Reset()
    {
        lock (sync)
        {
            foreach (var part in new[] { work, echo, error })
            {
                Array.Clear(part);
            }

            Forget();
            foreach (float[] sound in new[] { played, waiting, before, reference, block, voice, total })
            {
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(sound.AsSpan()));
            }

            playedUntil = soundUntil = long.MinValue / 2;
            waitingCount = arrivals = newest = turn = 0;
            heardCount = taken = 0;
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
                long ends = start!.Value + taken + ((b + 1) * Hop);
                // Long after the last piece nothing is playing any more: there is nothing to wait for.
                if (ends > playedUntil && ends <= playedUntil + Late && waitingCount - (b * Hop) < Late)
                {
                    blocks = b;
                }
            }

            var clean = new float[blocks * Hop];
            for (int b = 0; b < blocks; b++)
            {
                var into = clean.AsSpan(b * Hop, Hop);
                waiting.AsSpan(b * Hop, Hop).CopyTo(into);
                long at = start!.Value + taken;
                taken += Hop;
                if (at > soundUntil + (Parts * Hop))
                {
                    continue; // Nothing is playing, nor still sounding in the room.
                }

                for (int i = 0; i < Hop; i++)
                {
                    reference[i] = at + i < playedUntil && at + i >= playedUntil - Kept ? played[Slot(at + i)] : 0;
                }

                Subtract(into);
            }

            int used = blocks * Hop;
            waiting.AsSpan(used, waitingCount - used).CopyTo(waiting);
            waitingCount -= used;
            waiting.AsSpan(waitingCount, used).Clear();
            return clean;
        }
    }

    static int Slot(long at) => (int)(((at % Kept) + Kept) % Kept);

    /// <summary>When the first sample was heard, by the arrival that was delayed the least.</summary>
    void Place(long arrival)
    {
        earliest = Math.Min(earliest, arrival);
        if (start is null || (arrivals < Arrivals && arrival < start - 80))
        {
            start = arrival;
            Forget();
        }

        if (++arrivals < Arrivals)
        {
            return;
        }

        if (Math.Abs(earliest - start.Value) > 80)
        {
            Forget();
            start = earliest; // The microphone stopped for a while, or its clock is not the one of the computer.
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
        float loudIn = 0, loudOut = 0;
        for (int i = 0; i < Hop; i++)
        {
            block[i] = microphone[i] - (float)work[Hop + i].Real;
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

    static readonly Complex[] Turns = [.. Enumerable.Range(0, Size / 2).Select(k => Complex.FromPolarCoordinates(1, -2 * Math.PI * k / Size))];

    static void Fft(Complex[] a, bool back)
    {
        for (int i = 1, j = 0; i < Size; i++)
        {
            int bit = Size >> 1;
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

        for (int length = 2; length <= Size; length <<= 1)
        {
            int half = length / 2, stride = Size / length;
            for (int i = 0; i < Size; i += length)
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
            for (int i = 0; i < Size; i++)
            {
                a[i] /= Size;
            }
        }
    }
}
