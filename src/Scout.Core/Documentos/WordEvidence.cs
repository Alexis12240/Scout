using System.Text.RegularExpressions;

namespace Scout.Core;

/// <summary>Where in a document the words that were looked for really are. Articles and prepositions are everywhere, and
/// a longer word that only begins the same is a weaker sign: neither may choose the page or the moment to show.</summary>
public static partial class WordEvidence
{
    const int Whole = 8, Inflected = 7, Beginning = 1;
    const int MinimumPrefix = 4, InflectionLetters = 2;

    [GeneratedRegex(@"[\p{L}\p{N}_]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordRegex();

    /// <summary>The words of a query that say something, normalized; all of them when none does.</summary>
    public static string[] Terms(string query)
    {
        var words = WordRegex().Matches(Ranking.Normalize(query)).Select(m => m.Value).Distinct(StringComparer.Ordinal).Take(16).ToArray();
        var useful = words.Where(w => !Queries.IsDocumentStopword(w)).ToArray();
        return useful.Length > 0 ? useful : words;
    }

    /// <summary>Whether <paramref name="word"/> is <paramref name="term"/> with an ending: "rentas" for "renta", not "rentabilidad".</summary>
    public static bool IsInflection(ReadOnlySpan<char> word, ReadOnlySpan<char> term)
        => term.Length >= MinimumPrefix && word.Length <= term.Length + InflectionLetters && word.StartsWith(term, StringComparison.Ordinal);

    /// <summary>How well a passage answers: zero when it has none of the words.</summary>
    public static int Score(string text, IReadOnlyList<string> terms)
    {
        if (terms.Count == 0 || text.Length == 0) return 0;
        string normalized = Ranking.Normalize(text);
        Span<int> best = stackalloc int[Math.Min(terms.Count, 16)];
        best.Clear();
        foreach (var match in WordRegex().EnumerateMatches(normalized))
        {
            var word = normalized.AsSpan(match.Index, match.Length);
            for (int i = 0; i < best.Length; i++)
            {
                if (best[i] == Whole) continue;
                string term = terms[i];
                int found = word.SequenceEqual(term) ? Whole
                    : IsInflection(word, term) ? Inflected
                    : term.Length >= MinimumPrefix && word.StartsWith(term, StringComparison.Ordinal) ? Beginning : 0;
                if (found > best[i]) best[i] = found;
            }
        }
        int total = 0;
        foreach (int score in best) total += score;
        return total;
    }

    /// <summary>A passage around the words, marked as the full-text index marks its own: [word].</summary>
    public static string Excerpt(string text, IReadOnlyList<string> terms, int length = 240)
    {
        var found = new List<(int At, int Length, int Term, int Strength)>();
        foreach (var match in WordRegex().EnumerateMatches(text))
        {
            string word = Ranking.Normalize(text.Substring(match.Index, match.Length));
            for (int i = 0; i < terms.Count; i++)
            {
                int strength = word == terms[i] ? Whole : IsInflection(word, terms[i]) ? Inflected
                    : terms[i].Length >= MinimumPrefix && word.StartsWith(terms[i], StringComparison.Ordinal) ? Beginning : 0;
                if (strength > 0) { found.Add((match.Index, match.Length, i, strength)); break; }
            }
            if (found.Count == 512) break;
        }
        if (found.Count == 0) return "";
        int start = 0, best = -1;
        for (int i = 0; i < found.Count; i++)
        {
            int score = 0;
            var had = new HashSet<int>();
            for (int k = i; k < found.Count && found[k].At + found[k].Length <= found[i].At + length; k++)
                if (had.Add(found[k].Term)) score += found[k].Strength;
            if (score > best) { best = score; start = i; }
        }
        int from = Math.Max(0, found[start].At - length / 4);
        while (from > 0 && from < found[start].At && !char.IsWhiteSpace(text[from - 1])) from++;
        int to = Math.Min(text.Length, Math.Max(from + length, found[start].At + found[start].Length));
        while (to < text.Length && to > found[start].At + found[start].Length && !char.IsWhiteSpace(text[to])) to--;
        var excerpt = new System.Text.StringBuilder(to - from + 32);
        if (from > 0) excerpt.Append(" … ");
        int copied = from;
        foreach (var item in found)
        {
            if (item.At < from || item.At + item.Length > to) continue;
            excerpt.Append(text, copied, item.At - copied).Append('[').Append(text, item.At, item.Length).Append(']');
            copied = item.At + item.Length;
        }
        excerpt.Append(text, copied, to - copied);
        if (to < text.Length) excerpt.Append(" … ");
        return excerpt.ToString();
    }

    /// <summary>The highest score a passage can have for these words.</summary>
    public static int Perfect(IReadOnlyList<string> terms) => Whole * Math.Min(terms.Count, 16);
}
