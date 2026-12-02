using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Scout.Core;

internal sealed class NameIndexCache
{
    internal readonly record struct NameEntry(
        string Name,
        string NormalizedName,
        string Path,
        string NormalizedDirectory,
        string Root,
        string Extension,
        long Stamp,
        long Bytes);

    internal sealed class Snapshot(
        string identity,
        long revision,
        long localMutation,
        NameEntry[] entries)
    {
        public string Identity { get; } = identity;
        public long Revision { get; } = revision;
        public long LocalMutation { get; } = localMutation;
        public NameEntry[] Entries { get; } = entries;
    }

    internal readonly struct QueryToken
    {
        public readonly string SinglePrefix;
        public readonly string[]? PhraseParts;

        public QueryToken(string singlePrefix)
        {
            SinglePrefix = singlePrefix;
            PhraseParts = null;
        }

        public QueryToken(string[] phraseParts)
        {
            SinglePrefix = phraseParts[^1];
            PhraseParts = phraseParts;
        }

        public bool IsPhrase => PhraseParts is not null;
    }

    readonly object buildGate = new();
    volatile Snapshot? cachedSnapshot;

    public void Clear()
    {
        cachedSnapshot = null;
    }

    public Snapshot EnsureCurrent(
        SqliteConnection db,
        string databasePath,
        bool readOnly,
        long localMutation,
        CancellationToken token)
    {
        var (identity, revision) = ReadGeneration(db, databasePath, readOnly, token);
        var current = cachedSnapshot;
        if (current is not null
            && current.Revision == revision
            && current.LocalMutation == localMutation
            && string.Equals(current.Identity, identity, StringComparison.Ordinal))
        {
            return current;
        }

        lock (buildGate)
        {
            token.ThrowIfCancellationRequested();
            (identity, revision) = ReadGeneration(db, databasePath, readOnly, token);
            current = cachedSnapshot;
            if (current is not null
                && current.Revision == revision
                && current.LocalMutation == localMutation
                && string.Equals(current.Identity, identity, StringComparison.Ordinal))
            {
                return current;
            }

            var rebuilt = LoadSnapshot(db, identity, revision, localMutation, token);
            cachedSnapshot = rebuilt;
            return rebuilt;
        }
    }

    static (string Identity, long Revision) ReadGeneration(
        SqliteConnection db,
        string databasePath,
        bool readOnly,
        CancellationToken token)
    {
        if (readOnly)
        {
            using var check = db.CreateCommand();
            using var cancelCheck = token.Register(check.Cancel);
            check.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='catalog_metadata_generation')";
            if (Convert.ToInt64(check.ExecuteScalar()) == 0)
            {
                return ("pre-revision:" + FileStamp(databasePath) + ":" + FileStamp(databasePath + "-wal"), 0);
            }
        }

        using var cmd = db.CreateCommand();
        using var cancel = token.Register(cmd.Cancel);
        cmd.CommandText = "SELECT identity, revision FROM catalog_metadata_generation WHERE singleton=1";
        using var row = cmd.ExecuteReader();
        if (row.Read())
        {
            return (row.GetString(0), row.GetInt64(1));
        }
        return ("pre-revision:" + FileStamp(databasePath) + ":" + FileStamp(databasePath + "-wal"), 0);
    }

    static string FileStamp(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? file.Length + "-" + file.LastWriteTimeUtc.Ticks : "none";
    }

    static Snapshot LoadSnapshot(
        SqliteConnection db,
        string identity,
        long revision,
        long localMutation,
        CancellationToken token)
    {
        var entries = new List<NameEntry>(1024);
        var rootIntern = new Dictionary<string, string>(StringComparer.Ordinal);
        var extIntern = new Dictionary<string, string>(StringComparer.Ordinal);
        var dirIntern = new Dictionary<string, string>(StringComparer.Ordinal);

        using var cmd = db.CreateCommand();
        using var cancel = token.Register(cmd.Cancel);
        cmd.CommandText = "SELECT name, path, root, stamp, bytes FROM files";
        using var reader = cmd.ExecuteReader();
        int rowIdx = 0;
        while (reader.Read())
        {
            if ((rowIdx++ & 255) == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            string name = reader.GetString(0);
            string path = reader.GetString(1);
            string rawRoot = reader.GetString(2);
            long stamp = reader.GetInt64(3);
            long bytes = reader.GetInt64(4);

            if (!rootIntern.TryGetValue(rawRoot, out var root))
            {
                root = rawRoot;
                rootIntern[rawRoot] = root;
            }

            string rawExt = Path.GetExtension(name);
            string extLower = rawExt.Length == 0 ? string.Empty : rawExt.ToLowerInvariant();
            if (!extIntern.TryGetValue(extLower, out var ext))
            {
                ext = extLower;
                extIntern[extLower] = ext;
            }

            string dir = Path.GetDirectoryName(path) ?? string.Empty;
            if (!dirIntern.TryGetValue(dir, out var normDir))
            {
                normDir = dir.Length == 0 ? string.Empty : Ranking.Normalize(dir);
                dirIntern[dir] = normDir;
            }

            string normName = Ranking.Normalize(name);
            entries.Add(new NameEntry(name, normName, path, normDir, root, ext, stamp, bytes));
        }

        return new Snapshot(identity, revision, localMutation, entries.ToArray());
    }

    public static List<QueryToken>? ParseQueryTokens(string ftsQuery)
    {
        // Queries.ToFts formats tokens as "\"word\"*" joined by " AND ".
        var result = new List<QueryToken>(8);
        int i = 0;
        while (i < ftsQuery.Length)
        {
            int openQuote = ftsQuery.IndexOf('"', i);
            if (openQuote < 0) break;
            int closeQuote = ftsQuery.IndexOf('"', openQuote + 1);
            if (closeQuote < 0) break;
            string raw = ftsQuery.Substring(openQuote + 1, closeQuote - openQuote - 1);
            i = closeQuote + 1;

            string normalized = Ranking.Normalize(raw);
            if (normalized.Length == 0)
            {
                return null;
            }

            if (normalized.IndexOf('_') < 0)
            {
                result.Add(new QueryToken(normalized));
            }
            else
            {
                var parts = normalized.Split('_', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0)
                {
                    return null;
                }
                if (parts.Length == 1)
                {
                    result.Add(new QueryToken(parts[0]));
                }
                else
                {
                    result.Add(new QueryToken(parts));
                }
            }
        }

        return result.Count > 0 ? result : null;
    }

    public static bool MatchesAllTokens(string normalizedText, List<QueryToken> tokens)
    {
        for (int i = 0; i < tokens.Count; i++)
        {
            if (!MatchesToken(normalizedText, tokens[i]))
            {
                return false;
            }
        }
        return true;
    }

    public static bool MatchesNameOrDirectory(string normalizedName, string normalizedDirectory, List<QueryToken> tokens)
    {
        for (int i = 0; i < tokens.Count; i++)
        {
            var tok = tokens[i];
            if (MatchesToken(normalizedName, tok) || MatchesToken(normalizedDirectory, tok))
            {
                continue;
            }
            if (tok.IsPhrase && normalizedDirectory.Length > 0)
            {
                string combined = normalizedDirectory + "/" + normalizedName;
                if (MatchesToken(combined, tok))
                {
                    continue;
                }
            }
            return false;
        }
        return true;
    }

    static bool MatchesToken(string text, in QueryToken token)
    {
        if (!token.IsPhrase)
        {
            return HasWordWithPrefix(text.AsSpan(), token.SinglePrefix.AsSpan());
        }

        return MatchesAdjacentPhrase(text.AsSpan(), token.PhraseParts!);
    }

    static bool HasWordWithPrefix(ReadOnlySpan<char> text, ReadOnlySpan<char> prefix)
    {
        if (prefix.Length == 0)
        {
            return true;
        }
        int searchFrom = 0;
        while (searchFrom <= text.Length - prefix.Length)
        {
            int idx = text.Slice(searchFrom).IndexOf(prefix, StringComparison.Ordinal);
            if (idx < 0)
            {
                return false;
            }
            int abs = searchFrom + idx;
            if (abs == 0 || !char.IsLetterOrDigit(text[abs - 1]))
            {
                return true;
            }
            searchFrom = abs + 1;
        }
        return false;
    }

    static bool MatchesAdjacentPhrase(ReadOnlySpan<char> text, string[] parts)
    {
        string first = parts[0];
        if (text.IndexOf(first.AsSpan(), StringComparison.Ordinal) < 0)
        {
            return false;
        }

        int cursor = 0;
        int matched = 0;
        while (cursor < text.Length)
        {
            while (cursor < text.Length && !char.IsLetterOrDigit(text[cursor]))
            {
                cursor++;
            }
            if (cursor >= text.Length)
            {
                break;
            }

            int start = cursor;
            while (cursor < text.Length && char.IsLetterOrDigit(text[cursor]))
            {
                cursor++;
            }

            var word = text.Slice(start, cursor - start);
            if (matched == 0)
            {
                if (word.Equals(first.AsSpan(), StringComparison.Ordinal))
                {
                    matched = 1;
                }
            }
            else if (matched < parts.Length - 1)
            {
                if (word.Equals(parts[matched].AsSpan(), StringComparison.Ordinal))
                {
                    matched++;
                }
                else
                {
                    matched = word.Equals(first.AsSpan(), StringComparison.Ordinal) ? 1 : 0;
                }
            }
            else
            {
                if (word.StartsWith(parts[matched].AsSpan(), StringComparison.Ordinal))
                {
                    return true;
                }
                matched = word.Equals(first.AsSpan(), StringComparison.Ordinal) ? 1 : 0;
            }
        }
        return false;
    }

    public static int CompareAsciiNoCase(string a, string b)
    {
        int minLen = Math.Min(a.Length, b.Length);
        for (int i = 0; i < minLen; i++)
        {
            char ca = a[i];
            char cb = b[i];
            if (ca is >= 'A' and <= 'Z') ca = (char)(ca + 32);
            if (cb is >= 'A' and <= 'Z') cb = (char)(cb + 32);
            if (ca != cb)
            {
                return ca.CompareTo(cb);
            }
        }
        return a.Length.CompareTo(b.Length);
    }
}
