namespace Scout.Core;

public enum PrefixCompletionSource
{
    RecentQuery = 0,
    Application = 1,
    Document = 2,
    Command = 3
}

public sealed record PrefixCompletion(
    string DisplayText,
    string GhostSuffix,
    PrefixCompletionSource Source,
    double Score);

/// <summary>
/// Deterministic, zero-LLM prefix autocomplete engine (Lab E10 / BUSQUEDA §6) designed to
/// serve instant (&lt; 5 ms) ghost-text suggestions from the first character across recent queries,
/// installed applications, commands, and indexed document names.
/// </summary>
public static class PrefixAutocomplete
{
    public const int DefaultMaxResults = 6;

    public static IReadOnlyList<PrefixCompletion> Suggest(
        string prefix,
        IEnumerable<string>? recentQueries = null,
        IEnumerable<string>? applications = null,
        IEnumerable<string>? commands = null,
        IEnumerable<string>? documentNames = null,
        int maxResults = DefaultMaxResults)
    {
        if (string.IsNullOrWhiteSpace(prefix) || maxResults <= 0)
            return [];

        string rawPrefix = prefix.TrimStart();
        string normPrefix = Ranking.Normalize(rawPrefix);
        if (normPrefix.Length == 0)
            return [];

        var bestByNormalized = new Dictionary<string, PrefixCompletion>(StringComparer.OrdinalIgnoreCase);

        void Consider(IEnumerable<string>? items, PrefixCompletionSource source, double sourcePrior)
        {
            if (items is null) return;
            int rankIndex = 0;
            foreach (string candidate in items)
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                string trimmed = candidate.Trim();
                if (trimmed.Length <= rawPrefix.Length && trimmed.Equals(rawPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                double matchScore = ScoreCandidate(rawPrefix, normPrefix, trimmed, out string ghostSuffix);
                if (matchScore <= 0.0)
                {
                    rankIndex++;
                    continue;
                }

                // Slight decay by input order so more recent / higher-priority items win ties.
                double recencyBonus = 1.0 / (1.0 + rankIndex * 0.05);
                double totalScore = sourcePrior + matchScore + recencyBonus * 0.08;

                string dedupKey = Ranking.Normalize(trimmed);
                if (dedupKey.Length == 0)
                {
                    rankIndex++;
                    continue;
                }

                if (!bestByNormalized.TryGetValue(dedupKey, out var existing) || totalScore > existing.Score)
                {
                    bestByNormalized[dedupKey] = new PrefixCompletion(trimmed, ghostSuffix, source, totalScore);
                }
                rankIndex++;
            }
        }

        // Source priors: recent queries & apps feel most immediate for ghost text.
        Consider(applications, PrefixCompletionSource.Application, 0.34);
        Consider(recentQueries, PrefixCompletionSource.RecentQuery, 0.32);
        Consider(commands, PrefixCompletionSource.Command, 0.28);
        Consider(documentNames, PrefixCompletionSource.Document, 0.22);

        if (bestByNormalized.Count == 0)
            return [];

        return bestByNormalized.Values
            .OrderByDescending(c => c.Score)
            .ThenBy(c => c.DisplayText.Length)
            .ThenBy(c => c.DisplayText, StringComparer.OrdinalIgnoreCase)
            .Take(maxResults)
            .ToArray();
    }

    static double ScoreCandidate(string rawPrefix, string normPrefix, string candidate, out string ghostSuffix)
    {
        ghostSuffix = "";

        // 1. Direct case-insensitive prefix match (enables clean inline ghost-text suffix).
        if (candidate.StartsWith(rawPrefix, StringComparison.OrdinalIgnoreCase))
        {
            ghostSuffix = candidate[rawPrefix.Length..];
            double tightness = (double)rawPrefix.Length / Math.Max(rawPrefix.Length, candidate.Length);
            return 1.0 + tightness * 0.20;
        }

        // 2. Diacritic-folded normalized prefix match.
        string normCandidate = Ranking.Normalize(candidate);
        if (normCandidate.StartsWith(normPrefix, StringComparison.Ordinal))
        {
            ghostSuffix = candidate.Length > rawPrefix.Length ? candidate[rawPrefix.Length..] : "";
            double tightness = (double)normPrefix.Length / Math.Max(normPrefix.Length, normCandidate.Length);
            return 0.92 + tightness * 0.16;
        }

        // 3. Word-boundary / camelCase acronym match (e.g., "sc" -> "SearchCoordinator", "vs" -> "Visual Studio").
        if (normPrefix.Length >= 2 && MatchesInitials(candidate, normPrefix))
        {
            return 0.68;
        }

        // 4. Word-start token match (e.g., "music" -> "Apple Music").
        if (normPrefix.Length >= 2)
        {
            int idx = normCandidate.IndexOf(" " + normPrefix, StringComparison.Ordinal);
            if (idx >= 0)
                return 0.62;
        }

        // 5. Single-edit typo tolerance on prefixes >= 4 chars (e.g., "spotiyf" -> "Spotify").
        if (normPrefix.Length >= 4 && normCandidate.Length >= normPrefix.Length)
        {
            ReadOnlySpan<char> candHead = normCandidate.AsSpan(0, normPrefix.Length);
            if (IsWithinOneEdit(normPrefix.AsSpan(), candHead))
                return 0.45;
        }

        return 0.0;
    }

    static bool MatchesInitials(string candidate, string normPrefix)
    {
        int p = 0;
        bool prevSep = true;
        bool prevLower = false;
        for (int i = 0; i < candidate.Length && p < normPrefix.Length; i++)
        {
            char c = candidate[i];
            if (!char.IsLetterOrDigit(c))
            {
                prevSep = true;
                prevLower = false;
                continue;
            }
            bool isBoundary = prevSep || (prevLower && char.IsUpper(c));
            if (isBoundary && char.ToLowerInvariant(c) == normPrefix[p])
            {
                p++;
            }
            prevSep = false;
            prevLower = char.IsLower(c);
        }
        return p == normPrefix.Length;
    }

    static bool IsWithinOneEdit(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        if (a.Length != b.Length) return false;
        int diffs = 0;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] == b[i]) continue;
            // Adjacent transposition (e.g. "spotiyf" vs "spotify") counts as 1 edit.
            if (i + 1 < a.Length && a[i] == b[i + 1] && a[i + 1] == b[i])
            {
                diffs++;
                i++;
                if (diffs > 1) return false;
                continue;
            }
            diffs++;
            if (diffs > 1) return false;
        }
        return diffs == 1;
    }
}
