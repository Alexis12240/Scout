using System.Globalization;
using System.Text.RegularExpressions;
namespace Scout.Core;

/// <summary>Where the excerpt of a result is in its document.</summary>
/// <param name="Piece">The piece with the word to go to.</param>
/// <param name="Start">Where that word starts in its piece.</param>
/// <param name="First">The piece where the passage starts.</param>
/// <param name="Last">The piece where it ends.</param>
/// <param name="Asked">The word is one that was looked for, and not only where the passage starts.</param>
/// <param name="Spans">The parts of that piece that are of the excerpt. What another column has between them is not in it.</param>
/// <param name="Share">How much of the excerpt is there, from 0 to 1.</param>
public sealed record FoundPassage(int Piece, int Start, int Length, int First, int Last, bool Asked, IReadOnlyList<(int Start, int Length)> Spans, double Share);

/// <summary>
/// Finds the excerpt of a result in the pieces of a document (its pages, paragraphs, lines or cells).
/// The index and the preview read the same file in different ways, with other spaces, line breaks and even another order,
/// so the text is hardly ever the same letter by letter: what counts is where most of its pairs of words are together.
/// </summary>
public static partial class PassageLocator
{
    // A longer excerpt is recognized just as well by its beginning.
    const int MostWords = 160;
    const double LeastShare = .34;

    readonly record struct Word(string Text, int Piece, int Start, int Length);

    // What the index writes between the parts of a document is not in the document.
    [GeneratedRegex(@"\[*(?:Página|Page|Diapositiva|Slide|Hoja|Sheet)\]*:?\s*(?:\[*\d+\]+|[^\[\]\r\n]{1,64}\])", RegexOptions.IgnoreCase)]
    private static partial Regex PlaceLabel();

    [GeneratedRegex(@"\[([^\[\]\r\n]{1,64})\]")]
    private static partial Regex Marked();

    public static FoundPassage? Find(IReadOnlyList<string> pieces, string? excerpt, string? query = null, CancellationToken token = default)
    {
        if (pieces.Count == 0 || string.IsNullOrWhiteSpace(excerpt)) return null;
        string clean = PlaceLabel().Replace(excerpt, " ");
        var looked = Marked().Matches(clean).SelectMany(m => Words(m.Groups[1].Value)).ToHashSet(StringComparer.Ordinal);
        var asked = Words(query ?? "").Where(w => w.Length >= 3).ToArray();
        var wanted = Words(clean).Take(MostWords).ToArray();
        if (wanted.Length == 0) return null;

        var text = new List<Word>();
        for (int i = 0; i < pieces.Count; i++)
        {
            if ((i & 63) == 0) token.ThrowIfCancellationRequested();
            Split(pieces[i], i, text);
        }

        if (wanted.Length == 1)
        {
            int only = text.FindIndex(w => w.Text == wanted[0]);
            return only < 0 ? null : new(text[only].Piece, text[only].Start, text[only].Length, text[only].Piece, text[only].Piece, true, [(text[only].Start, text[only].Length)], 1);
        }

        // Each pair counts once in the window, however many times it is repeated in it.
        var pairs = new Dictionary<(string, string), int>();
        for (int i = 1; i < wanted.Length; i++) pairs.TryAdd((wanted[i - 1], wanted[i]), pairs.Count);
        int width = wanted.Length + wanted.Length / 4 + 4, best = 0, bestEnd = -1, now = 0;
        var pairAt = new int[text.Count];
        var inside = new int[pairs.Count];
        for (int i = 0; i < text.Count; i++)
        {
            if ((i & 8191) == 0) token.ThrowIfCancellationRequested();
            pairAt[i] = i > 0 && pairs.TryGetValue((text[i - 1].Text, text[i].Text), out int pair) ? pair : -1;
            if (pairAt[i] >= 0 && inside[pairAt[i]]++ == 0) now++;
            int gone = i - width;
            if (gone >= 0 && pairAt[gone] >= 0 && --inside[pairAt[gone]] == 0) now--;
            if (now > best) (best, bestEnd) = (now, i);
        }
        double share = best / (double)pairs.Count;
        if (best < Math.Min(2, pairs.Count) || share < LeastShare) return null;

        int from = Math.Max(0, bestEnd - width + 1);
        while (pairAt[from] < 0) from++;
        // The first word of the pair is the one before.
        from = Math.Max(0, from - 1);
        int target = Seek(w => looked.Contains(w)), last = bestEnd;
        if (target < 0) target = Seek(w => asked.Any(a => w.StartsWith(a, StringComparison.Ordinal)));
        bool lit = target >= 0;
        if (!lit) target = from;
        int piece = text[target].Piece;
        var spans = new List<(int Start, int Length)>();
        for (int i = from, before = -2; i <= bestEnd; i++)
        {
            if (text[i].Piece != piece || (pairAt[i] < 0 || i == from) && (i == bestEnd || pairAt[i + 1] < 0)) continue;
            if (before == i - 1) spans[^1] = (spans[^1].Start, text[i].Start + text[i].Length - spans[^1].Start);
            else spans.Add((text[i].Start, text[i].Length));
            before = i;
        }
        return new(piece, text[target].Start, text[target].Length, text[from].Piece, text[last].Piece, lit, spans, share);

        int Seek(Predicate<string> wantedWord)
        {
            for (int i = from; i <= bestEnd; i++) if (wantedWord(text[i].Text)) return i;
            return -1;
        }
    }

    static IEnumerable<string> Words(string text)
    {
        var words = new List<Word>();
        Split(text, 0, words);
        return words.Select(w => w.Text);
    }

    static void Split(string text, int piece, List<Word> into)
    {
        for (int i = 0; i < text.Length;)
        {
            if (!char.IsLetterOrDigit(text[i])) { i++; continue; }
            int start = i;
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || CharUnicodeInfo.GetUnicodeCategory(text[i]) == UnicodeCategory.NonSpacingMark)) i++;
            into.Add(new(Ranking.Normalize(text[start..i]), piece, start, i - start));
        }
    }
}
