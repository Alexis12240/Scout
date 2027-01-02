using System.Text;

namespace Scout.Core;

/// <summary>What kind of thing is being asked for, in the words of a person.</summary>
public enum AskedKind { File, Setting, Action, Program, Internet }

/// <param name="What">«scout-storage», «volume», «file»: the names of the examples it learned from.</param>
/// <param name="Certainty">From 0 to 1.</param>
public sealed record GuessedIntent(string What, float Certainty)
{
    public AskedKind Kind => What switch
    {
        IntentGuess.File => AskedKind.File,
        "app" or "page" => AskedKind.Program,
        "web" => AskedKind.Internet,
        "wifi" or "bluetooth" or "display" or "sound" => AskedKind.Setting,
        _ when What.StartsWith("scout-", StringComparison.Ordinal) || What.StartsWith("win:", StringComparison.Ordinal) => AskedKind.Setting,
        _ => AskedKind.Action
    };
}

/// <summary>
/// Tells a setting, an action, a program, a question and a file apart when no rule knows the sentence: «me estoy quedando sin espacio»,
/// «calla la compu». It learned from the examples of tools/Scout.Learning/Ejemplos (that project writes intents.bin) and looks at the words
/// and at pieces of them, so an ending or a slip changes little. It is a sum of a few numbers for each piece: it needs no model and never waits.
/// It only guesses. What it says is offered, and what turns off, closes or erases is never done because of it.
/// </summary>
public sealed class IntentGuess
{
    public const string File = "file";
    /// <summary>From here it is offered first.</summary>
    public const float Enough = .55f;
    const uint Mark = 0x31494353; // SCI1
    const int LongestText = 120;

    public IReadOnlyList<string> Names { get; }
    readonly int buckets;
    readonly float[] rarity, scales, bias;
    readonly sbyte[] weights;
    readonly Meaning? meaning;

    /// <summary>The same from the numbers that the model of the search by meaning gives to the sentence.</summary>
    public sealed record Meaning(int Dimension, float[] Scales, float[] Bias, sbyte[] Weights);

    public IntentGuess(IReadOnlyList<string> names, int buckets, float[] rarity, float[] scales, float[] bias, sbyte[] weights, Meaning? meaning = null)
        => (Names, this.buckets, this.rarity, this.scales, this.bias, this.weights, this.meaning) = (names, buckets, rarity, scales, bias, weights, meaning);

    static readonly Lazy<IntentGuess> Shipped = new(() =>
    {
        using var stream = typeof(IntentGuess).Assembly.GetManifestResourceStream("Scout.Core.intents.bin") ?? throw new InvalidDataException("intents.bin");
        return Read(stream);
    });
    public static IntentGuess Default => Shipped.Value;
    /// <summary>Whether it can answer without reading its table first.</summary>
    public static bool Ready => Shipped.IsValueCreated;

    /// <summary>Null when there is nothing to tell.</summary>
    public GuessedIntent? Of(string? text) => Scores(text) is { } scores ? Best(scores) : null;

    /// <param name="vector">What the model of meaning made of the same text, as a search.</param>
    public GuessedIntent? Of(string? text, ReadOnlySpan<float> vector)
    {
        if (Scores(text) is not { } scores) return null;
        if (meaning is not null && vector.Length == meaning.Dimension)
        {
            var other = new float[Names.Count];
            for (int name = 0; name < other.Length; name++)
            {
                float sum = 0;
                for (int at = 0; at < vector.Length; at++) sum += vector[at] * meaning.Weights[name * meaning.Dimension + at];
                other[name] = sum * meaning.Scales[name] + meaning.Bias[name];
            }
            Share(other);
            for (int name = 0; name < scores.Length; name++) scores[name] = (scores[name] + other[name]) / 2;
        }
        return Best(scores);
    }

    GuessedIntent Best(float[] scores)
    {
        int best = 0;
        for (int name = 1; name < scores.Length; name++) if (scores[name] > scores[best]) best = name;
        return new(Names[best], scores[best]);
    }

    float[]? Scores(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > LongestText) return null;
        var pieces = Pieces(text, buckets, rarity);
        if (pieces.Count == 0) return null;
        var scores = new float[Names.Count];
        foreach (var (piece, amount) in pieces)
        {
            var row = weights.AsSpan(piece * scores.Length, scores.Length);
            for (int name = 0; name < scores.Length; name++) scores[name] += amount * row[name];
        }
        for (int name = 0; name < scores.Length; name++) scores[name] = scores[name] * scales[name] + bias[name];
        Share(scores);
        return scores;
    }

    /// <summary>The scores as parts of one.</summary>
    public static void Share(Span<float> scores)
    {
        float top = float.MinValue, sum = 0;
        foreach (float score in scores) top = Math.Max(top, score);
        for (int at = 0; at < scores.Length; at++) sum += scores[at] = MathF.Exp(scores[at] - top);
        for (int at = 0; at < scores.Length; at++) scores[at] /= sum;
    }

    /// <summary>The words and pairs of words in the first half of the table, and the pieces of three to five letters in the second. Each half weighs the same.</summary>
    /// <param name="rarity">Null while learning which ones are rare.</param>
    public static List<(int Piece, float Amount)> Pieces(string text, int buckets, float[]? rarity)
    {
        string plain = Plain(text);
        var counts = new Dictionary<int, int>(96);
        string[] words = plain.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int at = 0; at < words.Length; at++)
        {
            Add(Hash(words[at], 17), 0);
            if (at > 0) Add(Hash(words[at], Hash(words[at - 1], 31)), 0);
            string word = " " + words[at] + " ";
            for (int size = 3; size <= 5; size++)
                for (int from = 0; from + size <= word.Length; from++) Add(Hash(word.AsSpan(from, size), 17), buckets);
        }
        var pieces = new List<(int, float)>(counts.Count);
        double first = 0, second = 0;
        foreach (var (piece, count) in counts)
        {
            double amount = (1 + Math.Log(count)) * (rarity?[piece] ?? 1);
            if (piece < buckets) first += amount * amount; else second += amount * amount;
            pieces.Add((piece, (float)amount));
        }
        float one = (float)(1 / Math.Sqrt(Math.Max(first, 1e-9))), other = (float)(1 / Math.Sqrt(Math.Max(second, 1e-9)));
        for (int at = 0; at < pieces.Count; at++) pieces[at] = (pieces[at].Item1, pieces[at].Item2 * (pieces[at].Item1 < buckets ? one : other));
        return pieces;

        void Add(uint hash, int half)
        {
            int piece = (int)(hash % (uint)buckets) + half;
            counts[piece] = counts.GetValueOrDefault(piece) + 1;
        }
    }

    static string Plain(string text)
    {
        string normalized = Ranking.Normalize(text);
        var plain = new StringBuilder(normalized.Length);
        foreach (char letter in normalized) plain.Append(char.IsLetterOrDigit(letter) ? letter : ' ');
        return plain.ToString();
    }

    static uint Hash(ReadOnlySpan<char> text, uint seed)
    {
        uint hash = 2166136261 ^ seed;
        foreach (char letter in text) hash = (hash ^ letter) * 16777619;
        return hash ^ (hash >> 15);
    }

    public void Write(Stream stream)
    {
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Mark); writer.Write(buckets); writer.Write(Names.Count);
        foreach (string name in Names) writer.Write(name);
        foreach (float value in rarity) writer.Write((Half)value);
        Numbers(scales); Numbers(bias);
        writer.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(weights.AsSpan()));
        writer.Write(meaning?.Dimension ?? 0);
        if (meaning is null) return;
        Numbers(meaning.Scales); Numbers(meaning.Bias);
        writer.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(meaning.Weights.AsSpan()));
        void Numbers(float[] all) { foreach (float value in all) writer.Write(value); }
    }

    public static IntentGuess Read(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != Mark) throw new InvalidDataException("intents.bin");
        int buckets = reader.ReadInt32(), count = reader.ReadInt32();
        if (buckets is < 1 or > 1 << 18 || count is < 2 or > 1000) throw new InvalidDataException("intents.bin");
        var names = new string[count];
        for (int at = 0; at < count; at++) names[at] = reader.ReadString();
        var rarity = new float[buckets * 2];
        for (int at = 0; at < rarity.Length; at++) rarity[at] = (float)reader.ReadHalf();
        float[] scales = Numbers(), bias = Numbers();
        var weights = Bytes(buckets * 2 * count);
        int dimension = reader.ReadInt32();
        if (dimension is < 0 or > 4096) throw new InvalidDataException("intents.bin");
        return new(names, buckets, rarity, scales, bias, weights, dimension == 0 ? null : new(dimension, Numbers(), Numbers(), Bytes(dimension * count)));

        float[] Numbers() { var all = new float[count]; for (int at = 0; at < count; at++) all[at] = reader.ReadSingle(); return all; }
        sbyte[] Bytes(int length) { var all = new sbyte[length]; reader.BaseStream.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(all.AsSpan())); return all; }
    }
}
