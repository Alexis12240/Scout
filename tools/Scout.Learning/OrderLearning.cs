using System.Net.Http.Json;
using System.Text.Json;
using Scout.Core;

namespace Scout.Learning;

/// <summary>
/// Learns to tell what is asked of Scout from the examples of <c>Ejemplos</c>, and writes src/Scout.Core/Ordenes/intents.bin.
/// The same examples give the same file. The sentences of tests/**/frases-nuevas*.tsv are only for measuring: if one is among the examples, it stops.
/// </summary>
internal static class OrderLearning
{
    const int Buckets = 1 << 13, Rounds = 40, Dimension = 256;
    const float Step = .5f, Shrink = 2e-6f;
    /// <summary>What the model of the search by meaning is told before a search; see EmbeddingBackend.</summary>
    const string SearchPrefix = "task: search result | query: ";
    static readonly string[] Around = ["por favor {0}", "oye {0}", "Scout, {0}", "{0} por favor", "quiero {0}", "puedes {0}", "necesito {0}", "{0} ya", "ahora {0}", "me {0}"];

    sealed record Example(string Text, string Name, float Weight);

    static int Main(string[] args)
    {
        string root = Directory.GetCurrentDirectory();
        while (!File.Exists(Path.Combine(root, "Scout.slnx"))) root = Directory.GetParent(root)?.FullName ?? throw new InvalidOperationException("Ejecútalo dentro del repositorio.");
        string folder = Path.Combine(root, "tools", "Scout.Learning", "Ejemplos"), output = Path.Combine(root, "src", "Scout.Core", "Ordenes", "intents.bin");
        var examples = Read(folder);
        var measured = Directory.EnumerateFiles(Path.Combine(root, "tests"), "frases-nuevas*.tsv", SearchOption.AllDirectories).Where(file => !file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            .SelectMany(File.ReadAllLines).Select(line => Ranking.Normalize(line.Split('\t')[0])).ToHashSet(StringComparer.Ordinal);
        int before = examples.Count;
        examples.RemoveAll(example => measured.Contains(Ranking.Normalize(example.Text)));
        string[] names = examples.Select(example => example.Name).Distinct().Order(StringComparer.Ordinal).ToArray();
        Console.WriteLine($"{examples.Count} ejemplos, {names.Length} clases; {before - examples.Count} quitados por estar en las frases de medir.");

        var index = names.Select((name, at) => (name, at)).ToDictionary(pair => pair.name, pair => pair.at, StringComparer.Ordinal);
        var totals = examples.GroupBy(example => example.Name).ToDictionary(group => group.Key, group => group.Sum(example => example.Weight));
        float[] weights = examples.Select(example => example.Weight * MathF.Sqrt((float)examples.Count / names.Length / totals[example.Name])).ToArray();
        int[] answers = examples.Select(example => index[example.Name]).ToArray();

        var seen = new int[Buckets * 2];
        foreach (var example in examples) foreach (var (piece, _) in IntentGuess.Pieces(example.Text, Buckets, null)) seen[piece]++;
        float[] rarity = seen.Select(times => (float)(Half)(MathF.Log((1f + examples.Count) / (1 + times)) + 1)).ToArray();
        var rows = examples.Select(example => IntentGuess.Pieces(example.Text, Buckets, rarity).ToArray()).ToArray();
        var (scales, bias, learned) = Learn(rows, answers, weights, Buckets * 2, names.Length);

        IntentGuess.Meaning? meaning = null;
        if (Array.IndexOf(args, "--meaning") is >= 0 and var flag)
        {
            // llama-server --embedding --pooling mean, with the model that Scout carries.
            float[][] vectors = Vectors(args[flag + 1], examples.Select(example => example.Text).ToArray(), Path.Combine(Path.GetTempPath(), "scout-order-vectors.json"));
            var (otherScales, otherBias, other) = Learn(vectors.Select(vector => vector.Select((value, at) => (at, value * 3)).ToArray()).ToArray(), answers, weights, Dimension, names.Length);
            var byName = new sbyte[other.Length];
            for (int at = 0; at < Dimension; at++) for (int name = 0; name < names.Length; name++) byName[name * Dimension + at] = other[at * names.Length + name];
            meaning = new(Dimension, otherScales.Select(scale => scale * 3).ToArray(), otherBias, byName);
        }
        using (var stream = File.Create(output)) new IntentGuess(names, Buckets, rarity, scales, bias, learned, meaning).Write(stream);
        Console.WriteLine($"Generado {output} ({new FileInfo(output).Length / 1024} KB)" + (meaning is null ? "; sin la parte del significado, que necesita --meaning <dirección de llama-server>." : "."));
        return 0;
    }

    static List<Example> Read(string folder)
    {
        var lists = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var phrases = new List<(string Name, List<string> Said)>();
        foreach (string raw in File.ReadAllLines(Path.Combine(folder, "ordenes.txt")))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (line[0] == '@') { int space = line.IndexOf(' '); lists[line[1..space]] = line[(space + 1)..].Split('|'); }
            else if (line[0] == '[') phrases.Add((line.Trim('[', ']'), []));
            else phrases[^1].Said.Add(line);
        }
        var random = new Random(7);
        var examples = new List<Example>();
        foreach (var (name, said) in phrases)
        {
            if (said.Any(phrase => phrase.Contains('{')))
            {
                // As many as it takes for each way of saying it to have been with several names.
                var made = new HashSet<string>(StringComparer.Ordinal);
                for (int turn = 0; turn < 22; turn++) foreach (string phrase in said) made.Add(Fill(phrase));
                examples.AddRange(made.Select(phrase => new Example(phrase, name, 1)));
                continue;
            }
            foreach (string phrase in said)
            {
                examples.Add(new(phrase, name, 4));
                foreach (string around in random.GetItems(Around, 3)) examples.Add(new(string.Format(around, phrase), name, 1));
            }
        }
        foreach (string line in File.ReadAllLines(Path.Combine(folder, "de-personas.tsv")))
            if (line.Split('\t') is [var name, var phrase] && line[0] != '#') examples.Add(new(phrase, name, 1));
        return examples;

        string Fill(string phrase)
        {
            while (phrase.IndexOf('{') is >= 0 and var at)
            {
                int end = phrase.IndexOf('}', at);
                string[] list = lists[phrase[(at + 1)..end]];
                phrase = phrase[..at] + list[random.Next(list.Length)] + phrase[(end + 1)..];
            }
            return phrase;
        }
    }

    /// <summary>One line for each class, moved a little with each example, each time less for what has already moved a lot.</summary>
    static (float[] Scales, float[] Bias, sbyte[] Weights) Learn((int Piece, float Amount)[][] rows, int[] answers, float[] weights, int pieces, int names)
    {
        var random = new Random(11);
        var numbers = new float[pieces * names]; var moved = new float[pieces * names];
        var bias = new float[names]; var biasMoved = new float[names];
        int[] order = Enumerable.Range(0, rows.Length).ToArray();
        var scores = new float[names];
        for (int round = 0; round < Rounds; round++)
        {
            random.Shuffle(order);
            foreach (int at in order)
            {
                bias.CopyTo(scores, 0);
                foreach (var (piece, amount) in rows[at]) for (int name = 0; name < names; name++) scores[name] += amount * numbers[piece * names + name];
                IntentGuess.Share(scores);
                scores[answers[at]] -= 1;
                for (int name = 0; name < names; name++)
                {
                    float wrong = scores[name] * weights[at];
                    biasMoved[name] += wrong * wrong; bias[name] -= Step * wrong / MathF.Sqrt(biasMoved[name] + 1e-6f);
                    foreach (var (piece, amount) in rows[at])
                    {
                        int one = piece * names + name;
                        float change = wrong * amount + Shrink * numbers[one];
                        moved[one] += change * change; numbers[one] -= Step * change / MathF.Sqrt(moved[one] + 1e-6f);
                    }
                }
            }
        }
        var scales = new float[names]; var small = new sbyte[numbers.Length];
        for (int name = 0; name < names; name++)
        {
            float most = 1e-6f;
            for (int piece = 0; piece < pieces; piece++) most = Math.Max(most, Math.Abs(numbers[piece * names + name]));
            scales[name] = most / 127;
            for (int piece = 0; piece < pieces; piece++) small[piece * names + name] = (sbyte)MathF.Round(numbers[piece * names + name] / scales[name]);
        }
        return (scales, bias, small);
    }

    static float[][] Vectors(string server, string[] texts, string saved)
    {
        var known = File.Exists(saved) ? JsonSerializer.Deserialize<Dictionary<string, float[]>>(File.ReadAllText(saved))! : [];
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        foreach (string[] some in texts.Where(text => !known.ContainsKey(text)).Distinct().Chunk(32))
        {
            using var answer = client.PostAsJsonAsync(server.TrimEnd('/') + "/v1/embeddings", new { input = some.Select(text => SearchPrefix + text) }).Result.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(answer.Content.ReadAsStringAsync().Result);
            foreach (var one in document.RootElement.GetProperty("data").EnumerateArray())
            {
                float[] vector = one.GetProperty("embedding").EnumerateArray().Take(Dimension).Select(value => value.GetSingle()).ToArray();
                float length = MathF.Sqrt(vector.Sum(value => value * value));
                known[some[one.GetProperty("index").GetInt32()]] = vector.Select(value => value / length).ToArray();
            }
        }
        File.WriteAllText(saved, JsonSerializer.Serialize(known));
        return texts.Select(text => known[text]).ToArray();
    }
}
