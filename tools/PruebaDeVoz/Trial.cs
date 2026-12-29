using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout.VoiceTrial;

/// <summary>Gives the same recordings to every engine and writes what each one got.</summary>
internal static class Trial
{
    const string Today = "Kroko + Cohere", Other = "TinyASR + Cohere", Led = "Cohere con silencio delante", Before = "Kroko sin el arreglo";

    /// <param name="Cut">What Scout would have kept if it had stopped listening at a pause, or null when it waits.</param>
    sealed record Result(Phrase Phrase, Dictionary<string, string> Heard, Dictionary<string, double> Seconds, double Length, string? Cut);

    internal static async Task<string> RunAsync(Recordings recordings, ModelStore store, Action<string, double> tell, CancellationToken token)
    {
        var phrases = recordings.Done.ToArray();
        if (phrases.Length == 0) throw new InvalidOperationException("Todavía no hay ninguna frase grabada.");
        var kroko = new Kroko(store);
        IEngine[] engines = [kroko, new Cohere(store), new Tiny(Path.Combine(AppContext.BaseDirectory, "oido"))];
        var results = phrases.Select(one => new Result(one, [], [], recordings.Load(one.Id).Length / (double)Recordings.Rate, null)).ToArray();
        var failed = new List<string>();
        var places = new Dictionary<string, string>();
        // One at a time: together they would slow each other down.
        for (int e = 0; e < engines.Length; e++)
        {
            await using var engine = engines[e];
            try
            {
                tell($"Abriendo {engine.Name}…", e / 3.0);
                await engine.LoadAsync(token);
                await engine.HearAsync(new float[Recordings.Rate], token); // The first one pays for the preparation.
                for (int i = 0; i < results.Length; i++)
                {
                    tell($"{engine.Name} está oyendo: {i + 1} de {results.Length}", (e + i / (double)results.Length) / 3);
                    float[] samples = recordings.Load(results[i].Phrase.Id);
                    var clock = Stopwatch.StartNew();
                    results[i].Heard[engine.Name] = (await engine.HearAsync(samples, token)).ReplaceLineEndings(" ").Trim();
                    results[i].Seconds[engine.Name] = clock.Elapsed.TotalSeconds;
                    if (ReferenceEquals(engine, kroko))
                    {
                        VoiceLeveler.RemembersBlows = true;
                        try { results[i].Heard[Before] = (await engine.HearAsync(samples, token)).Trim(); }
                        finally { VoiceLeveler.RemembersBlows = false; }
                    }

                    // Whether the first word is missed because the voice begins at once.
                    if (engine is Cohere) results[i].Heard[Led] = (await engine.HearAsync([.. new float[Recordings.Rate / 2], .. samples], token)).ReplaceLineEndings(" ").Trim();
                    // With music there is no silence to measure.
                    if (ReferenceEquals(engine, kroko) && results[i].Phrase.Group != Phrases.Music)
                    {
                        var one = results[i];
                        results[i] = one with { Cut = await Task.Run(() => CutAt(kroko, samples, recordings.LevelsOf(one.Phrase.Id, samples)), token) };
                    }
                }

                places[engine.Name] = engine.Where;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                failed.Add($"{engine.Name}: {error.Message}");
                foreach (var one in results) { one.Heard.Remove(engine.Name); if (engine is Cohere) one.Heard.Remove(Led); if (engine is Kroko) one.Heard.Remove(Before); }
            }
        }

        foreach (var one in results)
        {
            Join(Today, "Kroko");
            Join(Other, "TinyASR");
            void Join(string name, string live)
            {
                if (one.Heard.TryGetValue(live, out string? first) && one.Heard.TryGetValue("Cohere", out string? second))
                    one.Heard[name] = SecondHearing.Choose(Meaning.Fixed(first), Meaning.Fixed(second), Meaning.Understood);
            }
        }

        tell("Listo", 1);
        return Report(results, places, failed) + Beginning.Report([.. phrases.Select(one => (one.Id, recordings.Load(one.Id)))]) + await Task.Run(Beginning.Microphone, token);
    }

    /// <summary>The rule with which Scout stops listening by itself, over the volume it measured. Null when it reaches the end.</summary>
    static string? CutAt(Kroko live, float[] samples, IReadOnlyList<(int At, float Level)> levels)
    {
        float floor = 1f;
        int lastVoice = -1;
        var voices = new List<int>();
        foreach (var (at, level) in levels)
        {
            floor = Math.Min(floor * 1.002f, Math.Max(level, .0005f));
            if (level > Math.Max(.006f, floor * 3f)) voices.Add(at);
        }

        foreach (int at in voices)
        {
            if (lastVoice >= 0 && at - lastVoice > VoiceOrders.WholePause && voices.Count(later => later >= at) > 3)
            {
                string soFar = DictationText.FixOrders(live.SoFar(samples[..Math.Min(samples.Length, (lastVoice + 500) * (Recordings.Rate / 1000))]), Meaning.Applications);
                int pause = Meaning.Pause(soFar);
                if (soFar.Length > 0 && at - lastVoice > pause && lastVoice + pause > (pause == VoiceOrders.SearchPause ? 2500 : 1200)) return soFar;
            }

            lastVoice = at;
        }

        return null;
    }

    static string Report(Result[] results, Dictionary<string, string> places, List<string> failed)
    {
        string[] names = [.. new[] { Before, "Kroko", "Cohere", Led, "TinyASR", Today, Other }.Where(name => results.All(one => one.Heard.ContainsKey(name)))];
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"PRUEBA DE VOZ DE SCOUT · {results.Length} frases");
        foreach (var one in places) text.AppendLine($"{one.Key}: {one.Value}");
        foreach (string one in failed) text.AppendLine("NO SE PUDO PROBAR " + one);
        // Whatever Scout does not carry out with the exact words is not the fault of who hears.
        var possible = results.Where(one => one.Phrase.Wanted is not null && Done(one.Phrase, one.Phrase.Say.Replace("…", " "))).ToArray();
        var orders = results.Where(one => one.Phrase.Wanted is not null).ToArray();
        var not = results.Where(one => one.Phrase.Wanted is null).ToArray();
        text.AppendLine().AppendLine("EN TOTAL");
        foreach (string name in names)
        {
            text.Append(CultureInfo.InvariantCulture, $"{name}: palabras mal {WordsWrong(results, name)} · nombres y números bien {KeysRight(results, name)} · órdenes cumplidas {possible.Count(one => Done(one.Phrase, one.Heard[name]))} de {possible.Length}");
            if (not.Length > 0) text.Append(CultureInfo.InvariantCulture, $" · no hizo de más en {not.Count(one => Done(one.Phrase, one.Heard[name]))} de {not.Length}");
            if (results.All(one => one.Seconds.ContainsKey(name))) text.Append(CultureInfo.InvariantCulture, $" · {Middle(results.Select(one => one.Seconds[name])):0.00} s por frase");
            text.AppendLine();
        }

        text.AppendLine().AppendLine("POR PARTES (palabras mal · nombres y números bien)");
        foreach (var part in results.GroupBy(one => one.Phrase.Group))
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"{part.Key} ({part.Count()})");
            foreach (string name in names) text.AppendLine($"   {name}: {WordsWrong([.. part], name)} · {KeysRight([.. part], name)}");
        }

        var cut = results.Where(one => one.Cut is not null).ToArray();
        text.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"SCOUT HABRÍA DEJADO DE OÍR ANTES DE TIEMPO: {cut.Length} (calculado)");
        foreach (var one in cut) text.AppendLine($"   {one.Phrase.Id} «{one.Phrase.Say}» se quedaba en «{one.Cut}»");
        var beyond = orders.Except(possible).ToArray();
        text.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"SCOUT NO LAS ENTIENDE AUNQUE LAS OIGA BIEN: {beyond.Length} ({string.Join(' ', beyond.Select(one => one.Phrase.Id))})");
        text.AppendLine().AppendLine("LO QUE OYÓ CADA UNO DONDE ALGUNO FALLÓ");
        foreach (var one in results)
        {
            string[] said = Score.Words(one.Phrase.Say);
            string[] alone = [.. names.Where(name => name is not (Today or Other))];
            if (alone.All(name => Score.Wrong(said, Score.Words(one.Heard[name])) == 0)) continue;
            text.AppendLine($"{one.Phrase.Id} «{one.Phrase.Say}»");
            foreach (string name in alone)
            {
                bool same = Score.Wrong(said, Score.Words(one.Heard[name])) == 0;
                text.AppendLine($"   {name}: {(same ? "igual" : "«" + one.Heard[name] + "»")}");
            }
        }

        return text.ToString();
    }

    static bool Done(Phrase phrase, string heard) => phrase.Wanted is null ? Meaning.Of(heard).StartsWith(Meaning.Search, StringComparison.Ordinal) : Meaning.Of(heard) == Meaning.Of(phrase.Wanted);

    static string WordsWrong(Result[] results, string name) =>
        (100.0 * results.Sum(one => Score.Wrong(Score.Words(one.Phrase.Say), Score.Words(one.Heard[name]))) / results.Sum(one => Score.Words(one.Phrase.Say).Length)).ToString("0.0", CultureInfo.GetCultureInfo("es-MX")) + " %";

    static string KeysRight(Result[] results, string name) =>
        results.Sum(one => one.Phrase.Keys.Count(key => Score.Has(Score.Words(one.Heard[name]), key))) + " de " + results.Sum(one => one.Phrase.Keys.Length);

    static double Middle(IEnumerable<double> values) { double[] all = [.. values.Order()]; return all[all.Length / 2]; }
}
