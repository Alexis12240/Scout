using Microsoft.Data.Sqlite;

namespace Scout.Core;

public enum ContextEdgeKind
{
    CoOpened = 0,
    OpenedWithApp = 1,
    BelongsToFolder = 2
}

public sealed record ContextNeighbor(
    string Path,
    ContextEdgeKind Kind,
    double Score,
    int Hops,
    DateTime LastSeenUtc);

/// <summary>
/// Opt-in, local, erasable context graph (BUSQUEDA.md §8) that tracks bounded
/// co-opening transitions between files, folders, and apps in a dedicated SQLite
/// store. Produces soft tie-breaking boosts only: it never filters out results,
/// never opens items automatically, and callers must still enforce access policies.
/// </summary>
public sealed class LocalContextGraph : IDisposable
{
    public const string DefaultFileName = "context-graph-v1.sqlite";
    public const double DefaultHalfLifeDays = 30.0;
    public const double DefaultMaxSoftBoost = 0.08;
    public const int DefaultMaxEdges = 20_000;

    readonly string dbPath;
    readonly TimeSpan sessionWindow;
    readonly int maxEdges;
    readonly object sync = new();
    readonly List<(string Path, bool IsApp, DateTime Utc)> recentSession = [];
    SqliteConnection? connection;
    bool disposed;

    public bool Enabled { get; set; }

    public LocalContextGraph(
        string dbPath,
        bool enabled = false,
        TimeSpan? sessionWindow = null,
        int maxEdges = DefaultMaxEdges)
    {
        if (string.IsNullOrWhiteSpace(dbPath))
            throw new ArgumentException("Context graph database path is required.", nameof(dbPath));
        this.dbPath = Path.GetFullPath(dbPath);
        Enabled = enabled;
        this.sessionWindow = sessionWindow ?? TimeSpan.FromMinutes(15);
        this.maxEdges = Math.Clamp(maxEdges, 100, 100_000);
    }

    public static LocalContextGraph OpenInDirectory(string dataDirectory, bool enabled = false) =>
        new(Path.Combine(dataDirectory, DefaultFileName), enabled);

    /// <summary>
    /// Records an interactive open event when opt-in is enabled. Automatically links
    /// the item with other items opened within the current session window and its
    /// parent folder. No-op when <see cref="Enabled"/> is false.
    /// </summary>
    public void RecordOpen(string path, bool isApp = false, DateTime? utcNow = null)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(path)) return;
        string normalized = NormalizePath(path);
        if (normalized.Length == 0) return;
        DateTime now = (utcNow ?? DateTime.UtcNow).ToUniversalTime();

        lock (sync)
        {
            if (disposed) return;
            var conn = EnsureOpenLocked();

            // Prune stale session entries outside the co-opening window.
            DateTime cutoff = now - sessionWindow;
            recentSession.RemoveAll(e => e.Utc < cutoff);

            using var tx = conn.BeginTransaction();

            // Link to recent items in the same session window.
            foreach (var prev in recentSession)
            {
                if (string.Equals(prev.Path, normalized, StringComparison.OrdinalIgnoreCase))
                    continue;

                ContextEdgeKind kind = (prev.IsApp || isApp)
                    ? ContextEdgeKind.OpenedWithApp
                    : ContextEdgeKind.CoOpened;

                UpsertEdgeLocked(conn, tx, prev.Path, normalized, kind, 1.0, now);
                UpsertEdgeLocked(conn, tx, normalized, prev.Path, kind, 1.0, now);
            }

            // Link file to its parent folder as soft context.
            if (!isApp)
            {
                string? parent = Path.GetDirectoryName(normalized);
                if (!string.IsNullOrWhiteSpace(parent) && !string.Equals(parent, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    UpsertEdgeLocked(conn, tx, normalized, parent, ContextEdgeKind.BelongsToFolder, 0.5, now);
                    UpsertEdgeLocked(conn, tx, parent, normalized, ContextEdgeKind.BelongsToFolder, 0.5, now);
                }
            }

            PruneIfOversizedLocked(conn, tx);
            tx.Commit();

            // Update rolling session buffer (keep bounded at 12 recent opens).
            recentSession.RemoveAll(e => string.Equals(e.Path, normalized, StringComparison.OrdinalIgnoreCase));
            recentSession.Add((normalized, isApp, now));
            if (recentSession.Count > 12) recentSession.RemoveAt(0);
        }
    }

    /// <summary>
    /// Computes bounded 1-hop (and optional 2-hop) soft evidence boosts for candidate paths
    /// relative to seed paths (e.g. recently opened items or top query matches).
    /// Returns an empty dictionary when disabled or when no edges exist.
    /// </summary>
    public IReadOnlyDictionary<string, double> QuerySoftBoosts(
        IEnumerable<string> seedPaths,
        int maxHops = 2,
        int maxNeighborsPerHop = 32,
        double maxSoftBoost = DefaultMaxSoftBoost,
        DateTime? utcNow = null)
    {
        var empty = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (!Enabled || seedPaths is null) return empty;

        var seeds = seedPaths
            .Select(NormalizePath)
            .Where(p => p.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToArray();
        if (seeds.Length == 0) return empty;

        int hops = Math.Clamp(maxHops, 1, 2);
        int perHop = Math.Clamp(maxNeighborsPerHop, 1, 128);
        double cap = Math.Clamp(maxSoftBoost, 0.0, 0.25);
        DateTime now = (utcNow ?? DateTime.UtcNow).ToUniversalTime();

        var rawScores = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var seedSet = new HashSet<string>(seeds, StringComparer.OrdinalIgnoreCase);

        lock (sync)
        {
            if (disposed || !File.Exists(dbPath)) return empty;
            var conn = EnsureOpenLocked();

            // Hop 1
            var hop1Frontier = new List<(string Path, double Weight)>();
            foreach (string seed in seeds)
            {
                foreach (var n in ReadTopNeighborsLocked(conn, seed, perHop, now))
                {
                    if (seedSet.Contains(n.Path)) continue;
                    rawScores[n.Path] = rawScores.GetValueOrDefault(n.Path) + n.Score;
                    hop1Frontier.Add((n.Path, n.Score));
                }
            }

            // Hop 2 (damped by 0.35, bounded to top 8 hop-1 neighbors)
            if (hops >= 2 && hop1Frontier.Count > 0)
            {
                foreach (var (midPath, midWeight) in hop1Frontier
                    .OrderByDescending(x => x.Weight)
                    .Take(8))
                {
                    foreach (var n in ReadTopNeighborsLocked(conn, midPath, Math.Min(perHop, 16), now))
                    {
                        if (seedSet.Contains(n.Path) || string.Equals(n.Path, midPath, StringComparison.OrdinalIgnoreCase))
                            continue;
                        double damped = 0.35 * Math.Min(1.0, midWeight) * n.Score;
                        rawScores[n.Path] = rawScores.GetValueOrDefault(n.Path) + damped;
                    }
                }
            }
        }

        if (rawScores.Count == 0) return empty;

        // Smooth saturation: cap * (1 - exp(-raw / 2.0)) keeps boost strictly in (0, cap].
        var result = new Dictionary<string, double>(rawScores.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (path, score) in rawScores)
        {
            if (score <= 0) continue;
            double boost = cap * (1.0 - Math.Exp(-score / 2.0));
            if (boost > 1e-6) result[path] = boost;
        }
        return result;
    }

    public int EdgeCount()
    {
        lock (sync)
        {
            if (disposed || !File.Exists(dbPath)) return 0;
            var conn = EnsureOpenLocked();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM context_edges;";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public void ForgetPath(string path)
    {
        string normalized = NormalizePath(path);
        if (normalized.Length == 0) return;

        lock (sync)
        {
            recentSession.RemoveAll(e => string.Equals(e.Path, normalized, StringComparison.OrdinalIgnoreCase));
            if (disposed || !File.Exists(dbPath)) return;
            var conn = EnsureOpenLocked();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM context_edges WHERE src = $p OR dst = $p;";
            cmd.Parameters.AddWithValue("$p", normalized);
            cmd.ExecuteNonQuery();
        }
    }

    public void Clear()
    {
        lock (sync)
        {
            recentSession.Clear();
            if (disposed || !File.Exists(dbPath)) return;
            var conn = EnsureOpenLocked();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM context_edges;";
            cmd.ExecuteNonQuery();
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            connection?.Dispose();
            connection = null;
        }
    }

    SqliteConnection EnsureOpenLocked()
    {
        if (connection is not null) return connection;

        string? dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadWriteCreate;Cache=Shared");
        conn.Open();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;
                CREATE TABLE IF NOT EXISTS context_edges (
                    src TEXT NOT NULL,
                    dst TEXT NOT NULL,
                    kind INTEGER NOT NULL,
                    weight REAL NOT NULL,
                    last_seen_utc INTEGER NOT NULL,
                    PRIMARY KEY (src, dst, kind)
                );
                CREATE INDEX IF NOT EXISTS idx_context_edges_src_weight ON context_edges(src, weight DESC);
                CREATE INDEX IF NOT EXISTS idx_context_edges_dst ON context_edges(dst);
                """;
            cmd.ExecuteNonQuery();
        }

        connection = conn;
        return conn;
    }

    static void UpsertEdgeLocked(
        SqliteConnection conn,
        SqliteTransaction tx,
        string src,
        string dst,
        ContextEdgeKind kind,
        double deltaWeight,
        DateTime nowUtc)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO context_edges (src, dst, kind, weight, last_seen_utc)
            VALUES ($src, $dst, $kind, $w, $ts)
            ON CONFLICT(src, dst, kind) DO UPDATE SET
                weight = MIN(100.0, context_edges.weight + excluded.weight),
                last_seen_utc = MAX(context_edges.last_seen_utc, excluded.last_seen_utc);
            """;
        cmd.Parameters.AddWithValue("$src", src);
        cmd.Parameters.AddWithValue("$dst", dst);
        cmd.Parameters.AddWithValue("$kind", (int)kind);
        cmd.Parameters.AddWithValue("$w", deltaWeight);
        cmd.Parameters.AddWithValue("$ts", nowUtc.Ticks);
        cmd.ExecuteNonQuery();
    }

    void PruneIfOversizedLocked(SqliteConnection conn, SqliteTransaction tx)
    {
        using var countCmd = conn.CreateCommand();
        countCmd.Transaction = tx;
        countCmd.CommandText = "SELECT COUNT(*) FROM context_edges;";
        long count = Convert.ToInt64(countCmd.ExecuteScalar());
        if (count <= maxEdges) return;

        long toDelete = count - (int)(maxEdges * 0.85);
        using var delCmd = conn.CreateCommand();
        delCmd.Transaction = tx;
        delCmd.CommandText = """
            DELETE FROM context_edges
            WHERE rowid IN (
                SELECT rowid FROM context_edges
                ORDER BY last_seen_utc ASC, weight ASC
                LIMIT $n
            );
            """;
        delCmd.Parameters.AddWithValue("$n", toDelete);
        delCmd.ExecuteNonQuery();
    }

    static List<ContextNeighbor> ReadTopNeighborsLocked(
        SqliteConnection conn,
        string src,
        int limit,
        DateTime nowUtc)
    {
        var list = new List<ContextNeighbor>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT dst, kind, weight, last_seen_utc
            FROM context_edges
            WHERE src = $src
            ORDER BY weight DESC, last_seen_utc DESC
            LIMIT $lim;
            """;
        cmd.Parameters.AddWithValue("$src", src);
        cmd.Parameters.AddWithValue("$lim", limit);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            string dst = reader.GetString(0);
            var kind = (ContextEdgeKind)reader.GetInt32(1);
            double weight = reader.GetDouble(2);
            var seen = new DateTime(reader.GetInt64(3), DateTimeKind.Utc);
            double ageDays = Math.Max(0.0, (nowUtc - seen).TotalDays);
            double decayed = weight * Math.Pow(0.5, ageDays / DefaultHalfLifeDays);
            if (decayed > 1e-4)
            {
                list.Add(new ContextNeighbor(dst, kind, decayed, 1, seen));
            }
        }
        return list;
    }

    static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        string trimmed = path.Trim();
        try { return Path.GetFullPath(trimmed).ToLowerInvariant(); }
        catch { return trimmed.ToLowerInvariant(); }
    }
}
