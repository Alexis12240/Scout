namespace Scout.Core;

/// <summary>Independently bounded lexical sources vote by rank before the final
/// document cap. Full-query phrase proof stays separate from broad token recall.</summary>
public static class ContentCandidateFusion
{
    public static string? PhraseQuery(string text)
    {
        var terms = System.Text.RegularExpressions.Regex.Matches(text, @"[\p{L}\p{N}_]+").Take(17).Select(m => m.Value).ToArray();
        return terms.Length is >= 2 and <= 16 ? "\"" + string.Join(" ", terms) + "\"" : null;
    }

    /// <summary>Builds a bounded FTS5 OR fallback query for long natural queries (&gt;= 3 terms)
    /// when strict AND returned 0 hits, letting BM25 rank documents by term coverage.</summary>
    public static string? BuildRelaxedFtsOrQuery(string strictFtsQuery)
    {
        var tokens = NameIndexCache.ParseQueryTokens(strictFtsQuery);
        if (tokens is null || tokens.Count < 3)
        {
            return null;
        }

        var parts = new List<string>(Math.Min(tokens.Count, 8));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < tokens.Count && parts.Count < 8; i++)
        {
            if (tokens[i].IsPhrase) continue;
            string term = tokens[i].SinglePrefix;
            if (term.Length < 3 || !seen.Add(term)) continue;
            parts.Add($"\"{term.Replace("\"", "\"\"")}\"*");
        }

        return parts.Count >= 3 ? string.Join(" OR ", parts) : null;
    }

    public static List<Hit> Merge(IReadOnlyList<Hit> body, IReadOnlyList<Hit> pages, int limit = HybridSearch.MaximumResults)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        var candidates = new Dictionary<string, (Hit Hit, double Score)>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in new[] { body, pages })
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int rank = 0;
            foreach (var hit in source)
            {
                if (!seen.Add(hit.Path)) continue;
                rank++;
                candidates.TryGetValue(hit.Path, out var previous);
                Hit evidence;
                if (previous.Hit is null)
                {
                    evidence = hit;
                }
                else
                {
                    // The page store and the transcript know where their passage is: their text and their place go
                    // together. Mixing the text of one source with the page of the other led to the wrong page.
                    var primary = hit.Media is not null || previous.Hit.Media is null && hit.PhraseMatch ? hit : previous.Hit;
                    var secondary = ReferenceEquals(primary, hit) ? previous.Hit : hit;
                    evidence = primary with
                    {
                        PhraseMatch = primary.PhraseMatch || secondary.PhraseMatch,
                        Code = primary.Code ?? secondary.Code,
                        StampUtcTicks = primary.StampUtcTicks > 0 ? primary.StampUtcTicks : secondary.StampUtcTicks
                    };
                }
                candidates[hit.Path] = (evidence, previous.Score + 1.0 / (HybridSearch.RankConstant + rank));
            }
        }
        return candidates.Values.OrderByDescending(c => c.Hit.PhraseMatch).ThenByDescending(c => c.Score)
            .ThenBy(c => c.Hit.Path, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Hit.Path, StringComparer.Ordinal)
            .Take(limit).Select(c => c.Hit).ToList();
    }
}
