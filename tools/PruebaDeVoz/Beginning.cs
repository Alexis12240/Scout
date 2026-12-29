using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout.VoiceTrial;

/// <summary>What there is in a recording before the first word, in numbers: when the voice begins, how loud it is and
/// whether a blow, such as a key, is louder. And how long the microphone takes to open.</summary>
internal static class Beginning
{
    const int Block = Recordings.Rate / 50;

    /// <param name="Voice">Milliseconds until the voice, or -1 when nothing lasts long enough.</param>
    /// <param name="Level">The loudest that the voice keeps for 60 ms.</param>
    /// <param name="Blow">The loudest moment before the voice, or in its first instants, against that level.</param>
    internal readonly record struct Start(int Voice, float Level, float Blow);

    internal static Start Of(float[] samples)
    {
        float[] peaks = [.. Enumerable.Range(0, samples.Length / Block).Select(i => samples.AsSpan(i * Block, Block).ToArray().Max(Math.Abs))];
        // A syllable lasts more than a blow.
        float[] kept = [.. Enumerable.Range(0, Math.Max(0, peaks.Length - 5)).Select(i => peaks[i..(i + 6)].Min())];
        if (kept.Length == 0) return new(-1, 0, 0);
        float level = kept.Max();
        int voice = Array.FindIndex(kept, one => one > level * .25f);
        float first = peaks.Take(Math.Max(voice, 0) + 1).Append(0).Max();
        return new(voice * 1000 * Block / Recordings.Rate, level, level == 0 ? 0 : first / level);
    }

    internal static string Report((string Id, float[] Samples)[] all)
    {
        var text = new StringBuilder().AppendLine().AppendLine("CÓMO EMPIEZA CADA GRABACIÓN (cuándo empieza la voz, volumen de la voz, ruido de antes comparado con ella)");
        var starts = all.Select(one => (one.Id, Start: Of(one.Samples))).ToArray();
        foreach (var row in starts.Chunk(4))
            text.AppendLine("   " + string.Join(" | ", row.Select(one => FormattableString.Invariant($"{one.Id} {one.Start.Voice} ms {one.Start.Level:0.000} x{one.Start.Blow:0.0}"))));
        text.AppendLine(CultureInfo.InvariantCulture, $"Con un golpe más fuerte que la voz: {starts.Count(one => one.Start.Blow > 1.5f)} de {starts.Length}. Con la voz en los primeros 60 ms: {starts.Count(one => one.Start.Voice is >= 0 and < 60)}.");
        return text.ToString();
    }

    /// <summary>The result does not wait for a microphone that does not answer.</summary>
    internal static async Task<string> MicrophoneAsync()
    {
        var measuring = Task.Run(Microphone);
        return await Task.WhenAny(measuring, Task.Delay(TimeSpan.FromSeconds(30))) == measuring ? await measuring : "MICRÓFONO: no contestó en 30 s" + Environment.NewLine;
    }

    /// <summary>Opens it five times and closes it at once. Nothing of what it hears is kept.</summary>
    internal static string Microphone()
    {
        try
        {
            using var microphone = new AudioCaptureService { Untreated = true };
            long first = 0;
            using var heard = new ManualResetEventSlim();
            var clock = new Stopwatch();
            microphone.AudioLevelChanged += _ => { if (Interlocked.CompareExchange(ref first, clock.ElapsedMilliseconds, 0) == 0) heard.Set(); };
            var times = new System.Collections.Generic.List<string>();
            for (int i = 0; i < 5; i++)
            {
                heard.Reset(); Interlocked.Exchange(ref first, 0);
                clock.Restart();
                microphone.Start(null, 5);
                long open = clock.ElapsedMilliseconds;
                bool came = heard.Wait(3000);
                int length = microphone.StopAndDrain().Length * 1000 / Recordings.Rate;
                times.Add(came ? $"{open}/{first} ({length} ms de sonido)" : $"{open}/nada");
                Thread.Sleep(300);
            }

            return "MICRÓFONO, cinco veces: ms hasta abrir / hasta el primer sonido: " + string.Join(", ", times) + Environment.NewLine;
        }
        catch (Exception error)
        {
            return "MICRÓFONO: no se pudo medir (" + error.Message + ")" + Environment.NewLine;
        }
    }
}
