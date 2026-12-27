using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;

namespace Scout.Core;

public enum CodeQueryIntent { None, Ambiguous, Explicit }

// Name relevance must not depend on FTS document length (which includes body).
public static partial class DocumentNameRanking
{
    [GeneratedRegex(
        @"[._ -]+(?:v(?:ersion|ersi[oó]n)?|rev(?:ision|isi[oó]n)?)[._ -]?(?<number>\d+(?:[._ -]\d+)*)(?=$|[._ -])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();

    [GeneratedRegex(@"\d+", RegexOptions.CultureInvariant)]
    private static partial Regex DigitsRegex();

    static int LiteralScore(string title, string query)
        // Launcher-only auxiliary tools penalties do not apply to document names.
        => Ranking.ScoreCore(title, query, 0, "", applyAuxiliaryPenalty: false);

    public static int Score(string title, string query) =>
        Math.Max(LiteralScore(title, query), LiteralScore(Path.GetFileNameWithoutExtension(title), query));

    public static string Family(string title)
    {
        ReadOnlySpan<char> stem = Path.GetFileNameWithoutExtension(title.AsSpan());
        if (stem.Length == 0)
        {
            return title.ToUpperInvariant();
        }

        // A presentation series, not a content identity. Keep every version/path;
        // only avoid filling a broad query with formats and v1/v2 of one basename.
        char[]? rented = stem.Length <= 256 ? null : ArrayPool<char>.Shared.Rent(stem.Length);
        Span<char> buffer = rented is null ? stackalloc char[stem.Length] : rented.AsSpan(0, stem.Length);
        try
        {
            int written = 0;
            int cursor = 0;
            bool pendingSeparator = false;

            static void AppendSegment(ReadOnlySpan<char> segment, ref int outLen, ref bool sep, Span<char> dest)
            {
                for (int i = 0; i < segment.Length; i++)
                {
                    char c = segment[i];
                    if (c is '.' or '_' or ' ' or '-')
                    {
                        if (outLen > 0)
                        {
                            sep = true;
                        }
                    }
                    else
                    {
                        if (sep)
                        {
                            dest[outLen++] = '_';
                            sep = false;
                        }
                        dest[outLen++] = char.ToUpperInvariant(c);
                    }
                }
            }

            foreach (var match in VersionRegex().EnumerateMatches(stem))
            {
                if (match.Index > cursor)
                {
                    AppendSegment(stem.Slice(cursor, match.Index - cursor), ref written, ref pendingSeparator, buffer);
                }
                cursor = match.Index + match.Length;
            }

            if (cursor < stem.Length)
            {
                AppendSegment(stem.Slice(cursor), ref written, ref pendingSeparator, buffer);
            }

            return written > 0 ? new string(buffer[..written]) : title.ToUpperInvariant();
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    // Explicit labels only, never dates/mtime or an inferred ordering of releases.
    public static string? Version(string title)
    {
        var match = VersionRegex().Match(Path.GetFileNameWithoutExtension(title));
        if (!match.Success)
        {
            return null;
        }

        var numberSpan = match.Groups["number"].ValueSpan;
        var builder = new StringBuilder(numberSpan.Length);
        foreach (var digitMatch in DigitsRegex().EnumerateMatches(numberSpan))
        {
            if (builder.Length > 0)
            {
                builder.Append('.');
            }
            var trimmed = numberSpan.Slice(digitMatch.Index, digitMatch.Length).TrimStart('0');
            builder.Append(trimmed.IsEmpty ? "0" : trimmed);
        }
        return builder.ToString();
    }

    static readonly HashSet<string> ObscureExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".msg", ".mui", ".dat", ".bin", ".tmp", ".temp", ".bak", ".old", ".log", ".etl",
        ".dmp", ".mdmp", ".idx", ".pack", ".lock", ".cache", ".cat", ".inf", ".sys", ".drv",
        ".nls", ".tlb", ".ocx", ".cpl", ".msc", ".pri", ".winmd", ".pdb", ".ilk", ".obj",
        ".pch", ".ipch", ".tlog", ".suo", ".meta", ".pyc", ".pyo", ".class", ".map", ".lnk",
        ".ini", ".cfg", ".reg", ".manifest", ".mum", ".man", ".rll", ".efi", ".rom"
    };

    static readonly HashSet<string> GeneratedLockFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "package-lock.json", "yarn.lock", "pnpm-lock.yaml", "cargo.lock",
        "composer.lock", "poetry.lock", "pipfile.lock", "packages.lock.json"
    };

    static readonly string[] GeneratedSuffixes =
    [
        ".g.cs", ".g.i.cs", ".designer.cs", ".generated.cs",
        ".min.js", ".min.css", ".js.map", ".css.map"
    ];

    static readonly string[] GeneratedPathSegments =
    [
        "\\obj\\", "\\bin\\", "\\node_modules\\", "\\.git\\",
        "\\target\\", "\\__pycache__\\", "\\.evaluation\\"
    ];

    static readonly HashSet<string> SourceCodeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".fs", ".vb", ".py", ".rs", ".ts", ".tsx", ".js", ".jsx",
        ".cpp", ".cc", ".cxx", ".c", ".h", ".hpp", ".ino",
        ".java", ".go", ".kt", ".swift", ".rb", ".php",
        ".sql", ".sh", ".ps1", ".bat", ".cmd",
        ".xaml", ".csproj", ".fsproj", ".vbproj", ".sln", ".slnx",
        ".cmake", ".yaml", ".yml", ".toml", ".json"
    };

    static readonly HashSet<string> UnambiguousCodeTerms = new(StringComparer.OrdinalIgnoreCase)
    {
        "code", "codigo", "código", "python", "rust", "csharp", "arduino",
        "shader", "hlsl", "glsl", "sql", "regex", "commit", "github",
        "xaml", "json", "xml", "yaml", "toml", "docker", "cmake", "makefile",
        "compiler", "compilador", "simd", "avx2", "csproj"
    };

    static readonly HashSet<string> AmbiguousCodeTerms = new(StringComparer.OrdinalIgnoreCase)
    {
        "clase", "class", "funcion", "función", "function", "metodo", "método", "method",
        "script", "bug", "error", "kernel", "api", "interface", "struct", "git",
        "stacktrace", "exception", "dll", "exe"
    };

    /// <summary>Returns true when the file is a generated artifact, lockfile, minified bundle,
    /// or sits inside a build/vendored directory that should not outrank real user documents
    /// unless explicitly requested.</summary>
    public static bool IsGeneratedNoise(string title, string path)
    {
        if (!string.IsNullOrWhiteSpace(title))
        {
            if (GeneratedLockFiles.Contains(title)) return true;
            foreach (string suffix in GeneratedSuffixes)
                if (title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    return true;
        }
        if (!string.IsNullOrWhiteSpace(path))
        {
            string norm = path.Replace('/', '\\');
            foreach (string seg in GeneratedPathSegments)
                if (norm.Contains(seg, StringComparison.OrdinalIgnoreCase))
                    return true;
        }
        return false;
    }

    /// <summary>Returns true when the filename uses a source-code or build-configuration extension.</summary>
    public static bool IsCodeFile(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        string ext = Path.GetExtension(title);
        return ext.Length > 1 && SourceCodeExtensions.Contains(ext);
    }

    /// <summary>Classifies whether the query explicitly targets source code (Explicit: boost code),
    /// contains ambiguous academic/brand/identifier cues (Ambiguous: neutral, neither boost nor demote),
    /// or has no code signal at all (None: prefer personal documents over source code).</summary>
    public static CodeQueryIntent ClassifyCodeIntent(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return CodeQueryIntent.None;
        if (QueryMentionsExtension(query)) return CodeQueryIntent.Explicit;
        if (query.Contains("code:", StringComparison.OrdinalIgnoreCase)
            || query.Contains("c#", StringComparison.OrdinalIgnoreCase)
            || query.Contains("c++", StringComparison.OrdinalIgnoreCase)
            || query.Contains('_', StringComparison.Ordinal))
        {
            return CodeQueryIntent.Explicit;
        }

        bool sawAmbiguous = false;
        foreach (string rawToken in query.Split([' ', '\t', ',', ';', ':', '(', ')', '[', ']', '"', '\''], StringSplitOptions.RemoveEmptyEntries))
        {
            if (rawToken.Length >= 3)
            {
                for (int i = 1; i < rawToken.Length; i++)
                {
                    if (char.IsLower(rawToken[i - 1]) && char.IsUpper(rawToken[i]))
                    {
                        sawAmbiguous = true;
                        break;
                    }
                }
            }
        }

        foreach (string token in Ranking.Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (UnambiguousCodeTerms.Contains(token)) return CodeQueryIntent.Explicit;
            if (AmbiguousCodeTerms.Contains(token)) sawAmbiguous = true;
        }

        return sawAmbiguous ? CodeQueryIntent.Ambiguous : CodeQueryIntent.None;
    }

    public static bool QueryTargetsCode(string query) => ClassifyCodeIntent(query) == CodeQueryIntent.Explicit;

    /// <summary>Returns true when the filename uses an internal, system, or artifact
    /// extension that users rarely intend to open unless they type the extension explicitly.</summary>
    public static bool IsObscureExtension(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        string ext = Path.GetExtension(title);
        return ext.Length > 1 && ObscureExtensions.Contains(ext);
    }

    /// <summary>Returns true when the query explicitly names a file extension (e.g. "hi.msg", ".msg", "ext:msg").</summary>
    public static bool QueryMentionsExtension(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return false;
        return query.Contains('.', StringComparison.Ordinal)
            || query.Contains("ext:", StringComparison.OrdinalIgnoreCase)
            || query.Contains("tipo:", StringComparison.OrdinalIgnoreCase)
            || query.Contains("type:", StringComparison.OrdinalIgnoreCase);
    }

    public static bool Exact(string title, string query)
    {
        var normalizedQuery = Ranking.Normalize(query.Trim());
        var stem = Ranking.Normalize(Path.GetFileNameWithoutExtension(title));
        return Ranking.Normalize(title) == normalizedQuery
            || stem == normalizedQuery;
    }

    /// <summary><see cref="Exact"/>, or the name as people type it: "cv 2026" for cv_2026.docx.</summary>
    public static bool ExactAsTyped(string title, string query)
    {
        if (Exact(title, query)) return true;
        string typed = Spaced(Ranking.Normalize(query));
        return typed.Length > 0 && Spaced(Ranking.Normalize(Path.GetFileNameWithoutExtension(title))) == typed;
    }

    static string Spaced(string name) => string.Join(' ', name.Split(['_', '-', ' '], StringSplitOptions.RemoveEmptyEntries));
}
