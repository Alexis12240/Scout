using System.Text.RegularExpressions;

namespace Scout.Core;

// Name relevance must not depend on FTS document length (which includes body).
public static class DocumentNameRanking
{
    static readonly Regex VersionRegex = new(
        @"[._ -]+(?:v(?:ersion|ersi[oó]n)?|rev(?:ision|isi[oó]n)?)[._ -]?(?<number>\d+(?:[._ -]\d+)*)(?=$|[._ -])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
    static readonly Regex SeparatorRegex = new(@"[._ -]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    static readonly Regex DigitsRegex = new(@"\d+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    static int LiteralScore(string title, string query)
    {
        var score = Ranking.Score(title, query);
        // Launcher-only auxiliary tools penalties do not apply to document names.
        return score == int.MinValue ? score : score + Ranking.AuxiliaryPenalty(Ranking.Normalize(title));
    }

    public static int Score(string title, string query) =>
        Math.Max(LiteralScore(title, query), LiteralScore(Path.GetFileNameWithoutExtension(title), query));

    public static string Family(string title)
    {
        var stem = Path.GetFileNameWithoutExtension(title);
        // A presentation series, not a content identity. Keep every version/path;
        // only avoid filling a broad query with formats and v1/v2 of one basename.
        stem = VersionRegex.Replace(stem, "");
        stem = SeparatorRegex.Replace(stem, "_").Trim('_');
        return (stem.Length > 0 ? stem : title).ToUpperInvariant();
    }

    // Explicit labels only, never dates/mtime or an inferred ordering of releases.
    public static string? Version(string title)
    {
        var match = VersionRegex.Match(Path.GetFileNameWithoutExtension(title));
        if (!match.Success)
        {
            return null;
        }

        var parts = new List<string>();
        foreach (Match digitMatch in DigitsRegex.Matches(match.Groups["number"].Value))
        {
            var number = digitMatch.Value.TrimStart('0');
            parts.Add(number.Length == 0 ? "0" : number);
        }
        return string.Join(".", parts);
    }

    public static bool Exact(string title, string query)
    {
        var normalizedQuery = Ranking.Normalize(query.Trim());
        return Ranking.Normalize(title) == normalizedQuery
            || Ranking.Normalize(Path.GetFileNameWithoutExtension(title)) == normalizedQuery;
    }
}
