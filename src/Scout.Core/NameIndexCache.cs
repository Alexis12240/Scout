using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;

[assembly: InternalsVisibleTo("Scout.Retrieval.Checks")]

namespace Scout.Core;

internal sealed class NameIndexCache
{
    const int MaxIncrementalPaths = 512;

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
    Dictionary<string, int>? cachedIndexMap;
    Dictionary<string, string>? cachedRootIntern;
    Dictionary<string, string>? cachedExtIntern;
    Dictionary<string, string>? cachedDirIntern;
    long incrementalPatchCount;
    long fullRebuildCount;

    public long IncrementalPatchCount => Interlocked.Read(ref incrementalPatchCount);
    public long FullRebuildCount => Interlocked.Read(ref fullRebuildCount);

    public void Clear()
    {
        lock (buildGate)
        {
            cachedSnapshot = null;
            cachedIndexMap = null;
            cachedRootIntern = null;
            cachedExtIntern = null;
            cachedDirIntern = null;
        }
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
            && string.Equals(current.Identity, identity, StringComparison.Ordinal)
            && current.Revision == revision
            && (IsRevisionTrackedHit(identity) || current.LocalMutation == localMutation))
        {
            return current;
        }

        lock (buildGate)
        {
            token.ThrowIfCancellationRequested();
            (identity, revision) = ReadGeneration(db, databasePath, readOnly, token);
            current = cachedSnapshot;
            if (current is not null
                && string.Equals(current.Identity, identity, StringComparison.Ordinal))
            {
                if (current.Revision == revision
                    && (IsRevisionTrackedHit(identity) || current.LocalMutation == localMutation))
                {
                    if (current.LocalMutation != localMutation)
                    {
                        var updated = new Snapshot(identity, revision, localMutation, current.Entries);
                        cachedSnapshot = updated;
                        return updated;
                    }
                    return current;
                }

                if (IsRevisionTrackedHit(identity)
                    && revision > current.Revision
                    && revision - current.Revision <= MetadataChangeLog.Capacity)
                {
                    var changedPaths = MetadataChangeLog.Paths(
                        db,
                        "catalog_metadata_generation",
                        "catalog_metadata_changes",
                        identity,
                        current.Revision,
                        revision,
                        limit: MaxIncrementalPaths);
                    if (changedPaths is not null)
                    {
                        var patched = PatchSnapshot(db, current, identity, revision, localMutation, changedPaths, token);
                        cachedSnapshot = patched;
                        Interlocked.Increment(ref incrementalPatchCount);
                        return patched;
                    }
                }
            }

            var rebuilt = LoadSnapshot(db, identity, revision, localMutation, token);
            cachedSnapshot = rebuilt;
            Interlocked.Increment(ref fullRebuildCount);
            return rebuilt;
        }
    }

    internal static bool IsRevisionTrackedHit(string identity) =>
        !identity.StartsWith("pre-revision:", StringComparison.Ordinal);

    internal static (string Identity, long Revision) ReadGeneration(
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

    Snapshot PatchSnapshot(
        SqliteConnection db,
        Snapshot current,
        string identity,
        long revision,
        long localMutation,
        IReadOnlyList<string> changedPaths,
        CancellationToken token)
    {
        if (changedPaths.Count == 0)
        {
            return new Snapshot(identity, revision, localMutation, current.Entries);
        }

        var rootIntern = cachedRootIntern ??= new Dictionary<string, string>(StringComparer.Ordinal);
        var extIntern = cachedExtIntern ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var extLookup = extIntern.GetAlternateLookup<ReadOnlySpan<char>>();
        var dirIntern = cachedDirIntern ??= new Dictionary<string, string>(StringComparer.Ordinal);
        var dirLookup = dirIntern.GetAlternateLookup<ReadOnlySpan<char>>();

        var fetched = new List<NameEntry>(changedPaths.Count);
        var presentPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        const int chunkSize = 128;
        for (int offset = 0; offset < changedPaths.Count; offset += chunkSize)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(chunkSize, changedPaths.Count - offset);
            using var cmd = db.CreateCommand();
            using var cancel = token.Register(cmd.Cancel);
            var placeholders = new string[count];
            for (int i = 0; i < count; i++)
            {
                string paramName = "$p" + i;
                placeholders[i] = paramName;
                cmd.Parameters.AddWithValue(paramName, changedPaths[offset + i]);
            }
            cmd.CommandText = $"SELECT name, path, root, stamp, bytes FROM files WHERE path IN ({string.Join(",", placeholders)})";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                var entry = ReadEntry(reader, rootIntern, extIntern, extLookup, dirIntern, dirLookup);
                fetched.Add(entry);
                presentPaths.Add(entry.Path);
            }
        }

        var indexMap = cachedIndexMap;
        if (indexMap is null)
        {
            indexMap = new Dictionary<string, int>(current.Entries.Length + fetched.Count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < current.Entries.Length; i++)
            {
                indexMap[current.Entries[i].Path] = i;
            }
            cachedIndexMap = indexMap;
        }

        var nextEntries = new List<NameEntry>(current.Entries.Length + fetched.Count);
        nextEntries.AddRange(current.Entries);

        for (int i = 0; i < changedPaths.Count; i++)
        {
            string changedPath = changedPaths[i];
            if (presentPaths.Contains(changedPath))
            {
                continue;
            }
            if (indexMap.Remove(changedPath, out int removeIdx))
            {
                int lastIdx = nextEntries.Count - 1;
                if (removeIdx != lastIdx)
                {
                    var moved = nextEntries[lastIdx];
                    nextEntries[removeIdx] = moved;
                    indexMap[moved.Path] = removeIdx;
                }
                nextEntries.RemoveAt(lastIdx);
            }
        }

        for (int i = 0; i < fetched.Count; i++)
        {
            var entry = fetched[i];
            if (indexMap.TryGetValue(entry.Path, out int existingIdx))
            {
                nextEntries[existingIdx] = entry;
            }
            else
            {
                indexMap[entry.Path] = nextEntries.Count;
                nextEntries.Add(entry);
            }
        }

        return new Snapshot(identity, revision, localMutation, nextEntries.ToArray());
    }

    Snapshot LoadSnapshot(
        SqliteConnection db,
        string identity,
        long revision,
        long localMutation,
        CancellationToken token)
    {
        var entries = new List<NameEntry>(1024);
        var rootIntern = new Dictionary<string, string>(StringComparer.Ordinal);
        var extIntern = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var extLookup = extIntern.GetAlternateLookup<ReadOnlySpan<char>>();
        var dirIntern = new Dictionary<string, string>(StringComparer.Ordinal);
        var dirLookup = dirIntern.GetAlternateLookup<ReadOnlySpan<char>>();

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

            entries.Add(ReadEntry(reader, rootIntern, extIntern, extLookup, dirIntern, dirLookup));
        }

        cachedIndexMap = null;
        cachedRootIntern = rootIntern;
        cachedExtIntern = extIntern;
        cachedDirIntern = dirIntern;

        return new Snapshot(identity, revision, localMutation, entries.ToArray());
    }

    static NameEntry ReadEntry(
        SqliteDataReader reader,
        Dictionary<string, string> rootIntern,
        Dictionary<string, string> extIntern,
        Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> extLookup,
        Dictionary<string, string> dirIntern,
        Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> dirLookup)
    {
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

        var rawExtSpan = Path.GetExtension(name.AsSpan());
        string ext;
        if (rawExtSpan.IsEmpty)
        {
            ext = string.Empty;
        }
        else if (!extLookup.TryGetValue(rawExtSpan, out ext!))
        {
            ext = rawExtSpan.ToString().ToLowerInvariant();
            extIntern[ext] = ext;
        }

        var dirSpan = Path.GetDirectoryName(path.AsSpan());
        string normDir;
        if (dirSpan.IsEmpty)
        {
            normDir = string.Empty;
        }
        else if (!dirLookup.TryGetValue(dirSpan, out normDir!))
        {
            string dirKey = dirSpan.ToString();
            normDir = Ranking.Normalize(dirKey);
            dirIntern[dirKey] = normDir;
        }

        string normName = Ranking.Normalize(name);
        return new NameEntry(name, normName, path, normDir, root, ext, stamp, bytes);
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
