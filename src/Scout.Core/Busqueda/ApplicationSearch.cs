using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace Scout.Core;

/// <summary>Local app names and common aliases. No model, disk or COM work while typing.</summary>
public static partial class ApplicationSearch
{
    readonly record struct KnownApp(string Canonical, string CanonicalPrefix, string[] Aliases);
    readonly record struct PreparedApp(string[] Words, string[] TitleWords, string[] Aliases, string JoinedAliases, int AuxiliaryPenalty);

    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordRegex();

    static readonly string[] LaunchPrefixes =
    [
        "por favor abre ",
        "por favor abrir ",
        "quiero abrir ",
        "quisiera abrir ",
        "necesito abrir ",
        "puedes abrir ",
        "abre ",
        "abrir ",
        "inicia ",
        "iniciar ",
        "ejecuta ",
        "ejecutar ",
        "open ",
        "launch "
    ];

    static readonly KnownApp[] Known = BuildKnown(
    [
        ("visual studio code", ["vs code", "vscode", "code"]),
        ("visual studio", ["vs", "visualstudio"]),
        ("powershell", ["pwsh", "power shell"]),
        ("windows terminal", ["wt", "terminal"]),
        ("command prompt", ["cmd", "simbolo del sistema"]),
        ("símbolo del sistema", ["cmd", "command prompt"]),
        ("google chrome", ["chrome", "navegador", "browser"]),
        ("microsoft edge", ["edge", "navegador", "browser"]),
        ("firefox", ["navegador", "browser"]),
        ("mozilla firefox", ["navegador", "browser"]),
        ("brave", ["navegador", "browser"]),
        ("opera", ["navegador", "browser"]),
        ("powerpoint", ["ppt"]),
        ("adobe photoshop", ["fotoshop"]),
        ("explorador de archivos", ["file explorer", "windows explorer", "explorer"]),
        ("file explorer", ["explorador de archivos", "explorador"]),
        ("bloc de notas", ["notepad"])
    ]);

    const int MaxPrepared = 8192;
    static readonly ConcurrentDictionary<string, PreparedApp> prepared = new(StringComparer.Ordinal);

    static KnownApp[] BuildKnown((string Name, string[] Aliases)[] entries)
    {
        var result = new KnownApp[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            string canonical = Words(entries[i].Name);
            if (canonical.StartsWith("microsoft ", StringComparison.Ordinal))
            {
                canonical = canonical[10..];
            }
            var normalizedAliases = new string[entries[i].Aliases.Length];
            for (int j = 0; j < normalizedAliases.Length; j++)
            {
                normalizedAliases[j] = Ranking.Normalize(entries[i].Aliases[j]);
            }
            result[i] = new(canonical, canonical + " ", normalizedAliases);
        }
        return result;
    }

    static PreparedApp Prepare(string title)
    {
        string normalizedTitle = Ranking.Normalize(title);
        string fullName = WordsFromNormalized(normalizedTitle);
        string[] titleWords = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string name = fullName.StartsWith("microsoft ", StringComparison.Ordinal) ? fullName[10..] : fullName;

        var aliases = new List<string>();
        foreach (var entry in Known)
        {
            // VS Code is its own product: never inherit the IDE's "vs" alias alone.
            if (entry.Canonical == "visual studio" && name.Contains("visual studio code", StringComparison.Ordinal))
            {
                continue;
            }
            if (name == entry.Canonical || name.StartsWith(entry.CanonicalPrefix, StringComparison.Ordinal))
            {
                aliases.Add(entry.Canonical);
                aliases.AddRange(entry.Aliases);
            }
        }

        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var initials = new StringBuilder(words.Length);
        foreach (var word in words)
        {
            if (char.IsLetter(word[0]))
            {
                initials.Append(word[0]);
            }
        }
        if (initials.Length >= 2)
        {
            aliases.Add(initials.ToString());
        }

        var aliasArray = aliases.ToArray();
        string joinedAliases = aliasArray.Length == 0 ? string.Empty : Ranking.Normalize(string.Join(' ', aliasArray));
        return new(words, titleWords, aliasArray, joinedAliases, Ranking.AuxiliaryPenalty(normalizedTitle));
    }

    internal static string NormalizeQuery(string query) => LaunchSubject(Words(query));

    public static int Score(string title, string query, int uses = 0) =>
        ScorePrepared(title, NormalizeQuery(query), uses);

    internal static int ScorePrepared(string title, string launchQuery, int uses = 0)
    {
        // Titles change (windows, renamed programs) and Scout stays open for weeks.
        if (!prepared.TryGetValue(title, out var app))
        {
            if (prepared.Count >= MaxPrepared) prepared.Clear();
            app = prepared.GetOrAdd(title, Prepare);
        }
        var score = Ranking.Score(title, launchQuery, uses, app.JoinedAliases);
        if (launchQuery.Length > 0 && HasExactAlias(app.Aliases, launchQuery))
        {
            score = Math.Max(score, 1700 + Math.Min(uses, 20) * 8 - Math.Min(title.Length, 100) - app.AuxiliaryPenalty);
        }
        // One insertion, omission, substitution or adjacent transposition in a word.
        // Keep this app-only so short commands and destructive actions stay precise.
        if (score == int.MinValue && launchQuery.Length >= 4)
        {
            if (!launchQuery.Contains(' '))
            {
                foreach (var word in app.Words)
                {
                    if (OneTypo(word, launchQuery))
                    {
                        score = 250 - Math.Min(title.Length, 100);
                        break;
                    }
                }
            }
            // «Power point» and «photo shop» are one word in the name.
            else if (launchQuery.Replace(" ", "") is { Length: >= 6 } joined && app.TitleWords.Contains(joined))
            {
                score = Math.Max(1, 1000 - Math.Min(title.Length, 100) - app.AuxiliaryPenalty);
            }
            else if (MatchesMultiWordTypo(app.TitleWords, launchQuery))
            {
                score = Math.Max(1, 250 - Math.Min(title.Length, 100) - app.AuxiliaryPenalty);
            }
        }
        return score;
    }

    static bool MatchesMultiWordTypo(string[] titleWords, string launchQuery)
    {
        var tokens = launchQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length is < 2 or > 8)
        {
            return false;
        }
        int typos = 0;
        foreach (var token in tokens)
        {
            bool prefixMatch = false;
            foreach (var word in titleWords)
            {
                if (word.StartsWith(token, StringComparison.Ordinal))
                {
                    prefixMatch = true;
                    break;
                }
            }
            if (prefixMatch)
            {
                continue;
            }
            if (token.Length < 4)
            {
                return false;
            }
            bool typoMatch = false;
            foreach (var word in titleWords)
            {
                if (OneTypo(word, token))
                {
                    typoMatch = true;
                    break;
                }
            }
            if (!typoMatch || ++typos > 2)
            {
                return false;
            }
        }
        return typos > 0;
    }

    static bool HasExactAlias(string[] aliases, string value)
    {
        for (int i = 0; i < aliases.Length; i++)
        {
            if (string.Equals(aliases[i], value, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    static string LaunchSubject(string query)
    {
        // Only explicit leading launch requests. Questions, negation and other
        // subjects remain intact; "no abras Edge" must not become "Edge".
        foreach (var prefix in LaunchPrefixes)
        {
            if (query.StartsWith(prefix, StringComparison.Ordinal) && query.Length > prefix.Length)
            {
                return query[prefix.Length..];
            }
        }
        return query;
    }

    static string Words(string value) => WordsFromNormalized(Ranking.Normalize(value));

    static string WordsFromNormalized(string normalized)
    {
        StringBuilder? builder = null;
        string? first = null;
        foreach (var match in WordRegex().EnumerateMatches(normalized.AsSpan()))
        {
            if (first is null)
            {
                if (match.Index == 0 && match.Length == normalized.Length)
                {
                    return normalized;
                }
                first = normalized.Substring(match.Index, match.Length);
            }
            else
            {
                if (builder is null)
                {
                    builder = new StringBuilder(normalized.Length);
                    builder.Append(first);
                }
                builder.Append(' ').Append(normalized.AsSpan(match.Index, match.Length));
            }
        }
        return builder is not null ? builder.ToString() : first ?? string.Empty;
    }

    static bool OneTypo(string word, string query)
    {
        if (Math.Abs(word.Length - query.Length) > 1)
        {
            return false;
        }
        if (word.Length == query.Length)
        {
            int firstDiff = -1;
            int secondDiff = -1;
            for (int k = 0; k < word.Length; k++)
            {
                if (word[k] == query[k])
                {
                    continue;
                }
                if (firstDiff < 0)
                {
                    firstDiff = k;
                }
                else if (secondDiff < 0)
                {
                    secondDiff = k;
                }
                else
                {
                    return false;
                }
            }
            return firstDiff >= 0 && (secondDiff < 0
                || (secondDiff == firstDiff + 1 && word[firstDiff] == query[secondDiff] && word[secondDiff] == query[firstDiff]));
        }

        var longer = word.Length > query.Length ? word : query;
        var shorter = word.Length > query.Length ? query : word;
        int i = 0, j = 0;
        while (i < longer.Length && j < shorter.Length)
        {
            if (longer[i] == shorter[j])
            {
                i++;
                j++;
            }
            else if (i == j)
            {
                i++;
            }
            else
            {
                return false;
            }
        }
        return true;
    }
}
