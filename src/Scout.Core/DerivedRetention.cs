using Microsoft.Data.Sqlite;

namespace Scout.Core;

public sealed record DatabaseCompactionResult(
    int PrunedRows,
    bool WalCheckpointed,
    bool WalTruncated,
    long WalBytesBefore,
    long WalBytesAfter,
    long ReclaimedPages,
    long DatabaseBytesBefore,
    long DatabaseBytesAfter,
    long ReclaimedBytes = 0,
    long FreeBytesAfter = 0,
    bool VacuumYielded = false);

/// <summary>Safe, bounded retention and SQLite/WAL compaction for derived databases.
/// Preserves active semantic documents/chunks, user indexes, models, and legacy archives.</summary>
public static class DerivedRetention
{
    static readonly TimeSpan DefaultRetentionAge = TimeSpan.FromDays(7);

    static readonly string[] DocumentLinkTables =
    [
        "semantic_pending", "semantic_documents", "semantic_job", "media_units", "media_documents",
        "pdf_progress", "pdf_ocr_pending", "media_timeline", "pdf_page_ocr", "pdf_pages",
        "pdf_sources", "derived_source_proof", "derived_revision"
    ];

    public static int RemoveDocumentLinks(string database, IReadOnlyList<string> paths, CancellationToken token = default)
    {
        if (paths.Count == 0 || !File.Exists(database))
        {
            return 0;
        }
        using var db = OpenReadWrite(database, foreignKeys: true);
        using var transaction = db.BeginTransaction();
        var existingTables = ReadTables(db, transaction);
        int removed = 0;
        foreach (var table in DocumentLinkTables)
        {
            if (!existingTables.Contains(table))
            {
                continue;
            }
            if (table == "semantic_job")
            {
                RemoveJobChildrenForPaths(db, transaction, existingTables, paths, token);
            }
            // Table names above are fixed constants, never input or file content.
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM {table} WHERE path=$path";
            command.Parameters.Add("$path", SqliteType.Text);
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                command.Parameters["$path"].Value = path;
                removed += command.ExecuteNonQuery();
            }
        }
        token.ThrowIfCancellationRequested();
        transaction.Commit();
        return removed;
    }

    /// <summary>Boundedly prunes stale derived artifacts, expired terminal jobs/nodes,
    /// and orphan child rows without touching active semantic tables, user indexes, or models.</summary>
    public static int PruneStaleDerivedArtifacts(
        string database,
        TimeSpan? retentionAge = null,
        int maxBatch = 512,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(database);
        var age = retentionAge ?? DefaultRetentionAge;
        if (age < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(retentionAge));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBatch, 1);
        token.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(database);
        if (!File.Exists(fullPath))
        {
            return 0;
        }
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long cutoffMs = checked(nowMs - (long)Math.Ceiling(age.TotalMilliseconds));
        long cutoffTicks = DateTime.UtcNow.Ticks - age.Ticks;
        using var db = OpenReadWrite(fullPath, foreignKeys: true);
        int pruned = 0;
        HashSet<string> existingTables;
        // Retention is idle upkeep: when a foreground writer (work graph, semantic jobs,
        // extraction) holds the database past the busy timeout, this pass yields and the
        // next idle turn retries. Each step is its own transaction, so nothing is half-done.
        try
        {
            using (var tx = db.BeginTransaction())
            {
                existingTables = ReadTables(db, tx);
                if (existingTables.Contains("catalog_integrity_history") || existingTables.Contains("catalog_body_history"))
                {
                    pruned += IndexStore.PruneIntegrityHistoryCore(
                        db,
                        tx,
                        IndexStore.DefaultIntegrityHistoryMaxRows,
                        IndexStore.DefaultIntegrityHistoryMaxBodyBytes,
                        maxBatch,
                        token);
                }
                if (existingTables.Contains("semantic_pending_input") && existingTables.Contains("semantic_pending"))
                {
                    pruned += DeleteOrphanPendingInputs(db, tx, maxBatch);
                }
                token.ThrowIfCancellationRequested();
                tx.Commit();
            }
            // The graph upkeep runs its own short write transactions after a lock-free
            // search; inside this transaction its search would hold the writer lock.
            if (existingTables.Contains("semantic_job"))
            {
                pruned += SemanticJobStore.PruneTerminalJobsCore(db, cutoffMs, maxBatch, token);
            }
            if (existingTables.Contains("work_node"))
            {
                int workBatch = maxBatch >= 512 && IsDatabaseOrWalBloated(fullPath) ? 4096 : maxBatch;
                pruned += DurableWorkGraph.CompactTerminalWorkCore(db, cutoffMs, workBatch, requireTimestamp: age > TimeSpan.Zero, token).TotalDeleted;
            }
            if (existingTables.Contains("catalog_location") && existingTables.Contains("catalog_revision"))
            {
                pruned += FileCatalog.PruneMissingRevisions(db, cutoffTicks, maxBatch, token).TotalDeleted;
            }
        }
        catch (Exception error) when (DurableWorkGraph.IsTransientBusy(error))
        {
            return 0;
        }
        try
        {
            if (existingTables.Contains("catalog_metadata_changes") && existingTables.Contains("catalog_metadata_generation"))
            {
                pruned += MetadataChangeLog.Compact(db, catalogue: true, retainRevisions: MetadataChangeLog.Capacity, maxBatch: maxBatch);
            }
            if (existingTables.Contains("semantic_maintenance_changes") && existingTables.Contains("semantic_maintenance_generation"))
            {
                pruned += MetadataChangeLog.Compact(db, catalogue: false, retainRevisions: MetadataChangeLog.Capacity, maxBatch: maxBatch);
            }
        }
        catch (Exception error) when (DurableWorkGraph.IsTransientBusy(error))
        {
            // The change-log trim yields the same way; rows already committed above stay pruned.
        }
        return pruned;
    }

    /// <summary>Prunes expired terminal work_node/work_outbox and semantic_job rows (without
    /// altering catalog_revision 30-day retention), then compacts WAL and freelist pages.</summary>
    public static DatabaseCompactionResult PruneWorkAndJobTables(
        string database,
        TimeSpan? retentionAge = null,
        int maxBatch = 512,
        long walThresholdBytes = 8L * 1024 * 1024,
        int maxVacuumPages = 512,
        CancellationToken token = default,
        bool truncateWal = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(database);
        var age = retentionAge ?? DefaultRetentionAge;
        if (age < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(retentionAge));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBatch, 1);
        token.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(database);
        if (!File.Exists(fullPath)) return new(0, false, false, 0, 0, 0, 0, 0);

        long dbBytesBefore = new FileInfo(fullPath).Length;
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long cutoffMs = checked(nowMs - (long)Math.Ceiling(age.TotalMilliseconds));
        int pruned = 0;
        using var db = OpenReadWrite(fullPath, foreignKeys: true);
        try
        {
            var existingTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var tx = db.BeginTransaction(deferred: true))
            {
                existingTables = ReadTables(db, tx);
            }
            if (existingTables.Contains("semantic_job"))
            {
                pruned += SemanticJobStore.PruneTerminalJobsCore(db, cutoffMs, maxBatch, token);
            }
            if (existingTables.Contains("work_node"))
            {
                int workBatch = maxBatch >= 512 && IsDatabaseOrWalBloated(fullPath) ? 4096 : maxBatch;
                pruned += DurableWorkGraph.CompactTerminalWorkCore(db, cutoffMs, workBatch, requireTimestamp: age > TimeSpan.Zero, token).TotalDeleted;
            }
        }
        catch (Exception error) when (DurableWorkGraph.IsTransientBusy(error))
        {
            return new(0, false, false, 0, 0, 0, dbBytesBefore, dbBytesBefore, VacuumYielded: true);
        }
        var wal = CompactWalAndPages(
            db,
            fullPath,
            walThresholdBytes,
            maxVacuumPages,
            allowFullVacuum: false,
            forceCheckpoint: pruned > 0,
            token,
            truncate: truncateWal);
        long dbBytesAfter = File.Exists(fullPath) ? new FileInfo(fullPath).Length : 0;
        return new(
            pruned,
            wal.Checkpointed,
            wal.Truncated,
            wal.WalBytesBefore,
            wal.WalBytesAfter,
            wal.ReclaimedPages,
            dbBytesBefore,
            dbBytesAfter,
            wal.ReclaimedBytes,
            wal.FreeBytesAfter,
            wal.VacuumYielded);
    }

    /// <summary>Explicit bounded size-maintenance pass: prunes stale derived artifacts,
    /// reclaims freelist pages incrementally, and checkpoints/truncates the WAL safely.</summary>
    public static DatabaseCompactionResult CompactDatabase(
        string database,
        TimeSpan? retentionAge = null,
        int maxBatch = 512,
        long walThresholdBytes = 4L * 1024 * 1024,
        int maxVacuumPages = 512,
        bool allowFullVacuum = false,
        CancellationToken token = default,
        bool truncateWal = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(database);
        var age = retentionAge ?? DefaultRetentionAge;
        if (age < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(retentionAge));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBatch, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(walThresholdBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(maxVacuumPages);
        token.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(database);
        if (!File.Exists(fullPath))
        {
            return new(0, false, false, 0, 0, 0, 0, 0);
        }
        long dbBytesBefore = new FileInfo(fullPath).Length;
        int pruned = PruneStaleDerivedArtifacts(fullPath, age, maxBatch, token);
        using var db = OpenReadWrite(fullPath, foreignKeys: true);
        var wal = CompactWalAndPages(
            db,
            fullPath,
            walThresholdBytes,
            maxVacuumPages,
            allowFullVacuum,
            forceCheckpoint: pruned > 0,
            token,
            truncate: truncateWal);
        long dbBytesAfter = File.Exists(fullPath) ? new FileInfo(fullPath).Length : 0;
        return new(
            pruned,
            wal.Checkpointed,
            wal.Truncated,
            wal.WalBytesBefore,
            wal.WalBytesAfter,
            wal.ReclaimedPages,
            dbBytesBefore,
            dbBytesAfter,
            wal.ReclaimedBytes,
            wal.FreeBytesAfter,
            wal.VacuumYielded);
    }

    /// <summary>Compacts each existing database path in bounded fashion and returns per-path reports.</summary>
    public static IReadOnlyDictionary<string, DatabaseCompactionResult> CompactDatabases(
        IEnumerable<string> databases,
        TimeSpan? retentionAge = null,
        int maxBatch = 512,
        long walThresholdBytes = 4L * 1024 * 1024,
        int maxVacuumPages = 512,
        bool allowFullVacuum = false,
        CancellationToken token = default,
        bool truncateWal = true)
    {
        ArgumentNullException.ThrowIfNull(databases);
        var results = new Dictionary<string, DatabaseCompactionResult>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in databases)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }
            string fullPath = Path.GetFullPath(path);
            if (results.ContainsKey(fullPath) || !File.Exists(fullPath))
            {
                continue;
            }
            results[fullPath] = CompactDatabase(
                fullPath,
                retentionAge,
                maxBatch,
                walThresholdBytes,
                maxVacuumPages,
                allowFullVacuum,
                token,
                truncateWal);
        }
        return results;
    }

    /// <summary>Pages returned per incremental_vacuum statement (2 MB at 4 KB pages).</summary>
    internal const int IncrementalVacuumStepPages = 512;

    internal static void EnableIncrementalAutoVacuumOnFreshDatabase(SqliteConnection db)
    {
        using var countCmd = db.CreateCommand();
        countCmd.CommandText = "SELECT count(*) FROM sqlite_master";
        if (Convert.ToInt64(countCmd.ExecuteScalar()) != 0)
        {
            return;
        }
        using var pragma = db.CreateCommand();
        pragma.CommandText = "PRAGMA auto_vacuum=INCREMENTAL;";
        pragma.ExecuteNonQuery();
    }

    internal static (bool Checkpointed, bool Truncated, long WalBytesBefore, long WalBytesAfter, long ReclaimedPages, long ReclaimedBytes, long FreeBytesAfter, bool VacuumYielded) CompactWalAndPages(
        SqliteConnection db,
        string databasePath,
        long walThresholdBytes,
        int maxVacuumPages,
        bool allowFullVacuum,
        bool forceCheckpoint,
        CancellationToken token,
        bool truncate = true)
    {
        token.ThrowIfCancellationRequested();
        string walPath = databasePath + "-wal";
        long walBytesBefore = File.Exists(walPath) ? new FileInfo(walPath).Length : 0;
        long freelistBefore = -1;
        bool vacuumYielded = false;
        try
        {
            if (maxVacuumPages > 0 || allowFullVacuum)
            {
                long autoVacuum = ReadPragmaInt64(db, "PRAGMA auto_vacuum;");
                freelistBefore = ReadPragmaInt64(db, "PRAGMA freelist_count;");
                if (freelistBefore > 0)
                {
                    if (autoVacuum == 2 && maxVacuumPages > 0)
                    {
                        // Short steps: each one is its own write transaction (~0.1 s for 2 MB
                        // on a real 900 MB graph; 8 MB steps took up to 1.3 s), so other
                        // writers interleave between them.
                        long budget = Math.Min(freelistBefore, maxVacuumPages);
                        using var vacuumCmd = db.CreateCommand();
                        for (long done = 0; done < budget;)
                        {
                            token.ThrowIfCancellationRequested();
                            long step = Math.Min(IncrementalVacuumStepPages, budget - done);
                            vacuumCmd.CommandText = $"PRAGMA incremental_vacuum({step});";
                            vacuumCmd.ExecuteNonQuery();
                            done += step;
                        }
                    }
                    else if (allowFullVacuum)
                    {
                        using var vacuumCmd = db.CreateCommand();
                        vacuumCmd.CommandText = "VACUUM;";
                        vacuumCmd.ExecuteNonQuery();
                    }
                }
            }
        }
        catch (Exception error) when (DurableWorkGraph.IsTransientBusy(error))
        {
            // Vacuum yields when readers/writers hold locks. The steps already committed
            // stay reclaimed, and the caller learns this database still has pages to return.
            vacuumYielded = true;
        }
        // What this pass returned and what is still free, so the scheduler and diagnostics
        // can tell a finished database from one that still has a backlog.
        long pageSize = ReadPragmaInt64(db, "PRAGMA page_size;");
        long freePagesAfter = ReadPragmaInt64(db, "PRAGMA freelist_count;");
        long reclaimedPages = freelistBefore > 0 ? Math.Max(0, freelistBefore - freePagesAfter) : 0;

        long walBytesCurrent = File.Exists(walPath) ? new FileInfo(walPath).Length : 0;
        bool checkpointed = false;
        bool truncated = false;
        if (walBytesCurrent > 0 && (walBytesCurrent >= walThresholdBytes || forceCheckpoint || reclaimedPages > 0))
        {
            (checkpointed, truncated) = CheckpointWal(db, truncate);
        }
        long walBytesAfter = File.Exists(walPath) ? new FileInfo(walPath).Length : 0;
        return (checkpointed, truncated, walBytesBefore, walBytesAfter, reclaimedPages, reclaimedPages * pageSize, freePagesAfter * pageSize, vacuumYielded);
    }

    /// <summary>Checkpoints and truncates a database WAL file whenever its size reaches
    /// <paramref name="walThresholdBytes"/>, falling back to PASSIVE without blocking if busy.</summary>
    public static DatabaseCompactionResult CheckpointWalIfNeeded(
        string database,
        long walThresholdBytes = 8L * 1024 * 1024,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(database);
        ArgumentOutOfRangeException.ThrowIfNegative(walThresholdBytes);
        token.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(database);
        if (!File.Exists(fullPath))
        {
            return new(0, false, false, 0, 0, 0, 0, 0);
        }
        string walPath = fullPath + "-wal";
        long walBytes = File.Exists(walPath) ? new FileInfo(walPath).Length : 0;
        long dbBytes = new FileInfo(fullPath).Length;
        if (walBytes == 0 || walBytes < walThresholdBytes)
        {
            return new(0, false, false, walBytes, walBytes, 0, dbBytes, dbBytes);
        }
        try
        {
            using var db = OpenReadWrite(fullPath, foreignKeys: false);
            var wal = CompactWalAndPages(
                db,
                fullPath,
                walThresholdBytes,
                maxVacuumPages: 0,
                allowFullVacuum: false,
                forceCheckpoint: false,
                token,
                truncate: true);
            long dbBytesAfter = File.Exists(fullPath) ? new FileInfo(fullPath).Length : 0;
            return new(
                0,
                wal.Checkpointed,
                wal.Truncated,
                wal.WalBytesBefore,
                wal.WalBytesAfter,
                wal.ReclaimedPages,
                dbBytes,
                dbBytesAfter,
                wal.ReclaimedBytes,
                wal.FreeBytesAfter,
                wal.VacuumYielded);
        }
        catch (Exception error) when (DurableWorkGraph.IsTransientBusy(error))
        {
            long walBytesAfter = File.Exists(walPath) ? new FileInfo(walPath).Length : 0;
            return new(0, false, false, walBytes, walBytesAfter, 0, dbBytes, dbBytes, VacuumYielded: true);
        }
    }

    internal static (bool Checkpointed, bool Truncated) CheckpointWal(SqliteConnection db, bool truncate)
    {
        bool checkpointed = false;
        bool truncated = false;
        if (truncate)
        {
            long previousBusyTimeout = ReadPragmaInt64(db, "PRAGMA busy_timeout;");
            try
            {
                // TRUNCATE must never stall concurrent writers for DefaultTimeout (10 s) while
                // waiting on an open snapshot reader: probe immediately with busy_timeout=0 and
                // fall back to PASSIVE whenever readers or writers are busy.
                ExecutePragma(db, "PRAGMA busy_timeout=0;");
                using var truncateCmd = db.CreateCommand();
                truncateCmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                using var rows = truncateCmd.ExecuteReader();
                if (rows.Read())
                {
                    int busy = rows.GetInt32(0);
                    checkpointed = true;
                    truncated = busy == 0;
                }
            }
            catch (Exception error) when (DurableWorkGraph.IsTransientBusy(error))
            {
                // Concurrent writer/reader contention falls through to PASSIVE below.
            }
            finally
            {
                try
                {
                    ExecutePragma(db, $"PRAGMA busy_timeout={Math.Max(0, previousBusyTimeout)};");
                }
                catch
                {
                }
            }
            if (truncated)
            {
                return (true, true);
            }
        }
        try
        {
            using var checkpointCmd = db.CreateCommand();
            checkpointCmd.CommandText = "PRAGMA wal_checkpoint(PASSIVE);";
            using var rows = checkpointCmd.ExecuteReader();
            if (rows.Read())
            {
                checkpointed = true;
            }
        }
        catch (Exception error) when (DurableWorkGraph.IsTransientBusy(error))
        {
            // Concurrent writer contention leaves WAL intact safely.
        }
        return (checkpointed, truncated);
    }

    static bool IsDatabaseOrWalBloated(string fullPath)
    {
        long dbBytes = File.Exists(fullPath) ? new FileInfo(fullPath).Length : 0;
        string walPath = fullPath + "-wal";
        long walBytes = File.Exists(walPath) ? new FileInfo(walPath).Length : 0;
        return dbBytes >= 32L * 1024 * 1024 || walBytes >= 8L * 1024 * 1024;
    }

    static void ExecutePragma(SqliteConnection db, string pragmaSql)
    {
        using var command = db.CreateCommand();
        command.CommandText = pragmaSql;
        command.ExecuteNonQuery();
    }

    static SqliteConnection OpenReadWrite(string database, bool foreignKeys)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database,
            Mode = SqliteOpenMode.ReadWrite,
            ForeignKeys = foreignKeys,
            DefaultTimeout = 10
        }.ToString());
        db.Open();
        using var pragma = db.CreateCommand();
        pragma.CommandText = "PRAGMA synchronous=NORMAL;";
        pragma.ExecuteNonQuery();
        return db;
    }

    static HashSet<string> ReadTables(SqliteConnection db, SqliteTransaction transaction)
    {
        var existingTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var tables = db.CreateCommand();
        tables.Transaction = transaction;
        tables.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
        using var reader = tables.ExecuteReader();
        while (reader.Read())
        {
            existingTables.Add(reader.GetString(0));
        }
        return existingTables;
    }

    static void RemoveJobChildrenForPaths(
        SqliteConnection db,
        SqliteTransaction transaction,
        HashSet<string> existingTables,
        IReadOnlyList<string> paths,
        CancellationToken token)
    {
        foreach (string childTable in new[] { "semantic_work_stage", "semantic_work_contract", "semantic_input_plan" })
        {
            if (!existingTables.Contains(childTable))
            {
                continue;
            }
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM {childTable} WHERE job_key IN (SELECT key FROM semantic_job WHERE path=$path)";
            var pathParam = command.Parameters.Add("$path", SqliteType.Text);
            command.Prepare();
            foreach (string path in paths)
            {
                token.ThrowIfCancellationRequested();
                pathParam.Value = path;
                command.ExecuteNonQuery();
            }
        }
    }

    static int DeleteOrphanPendingInputs(SqliteConnection db, SqliteTransaction transaction, int maxBatch)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM semantic_pending_input
            WHERE rowid IN (
                SELECT i.rowid FROM semantic_pending_input i
                WHERE NOT EXISTS(
                    SELECT 1 FROM semantic_pending p
                    WHERE p.path = i.path
                      AND p.signature = i.signature
                      AND p.profile = i.profile
                      AND p.ordinal = i.ordinal
                )
                LIMIT $limit
            )
            """;
        command.Parameters.AddWithValue("$limit", maxBatch);
        return command.ExecuteNonQuery();
    }

    static long ReadPragmaInt64(SqliteConnection db, string pragmaSql)
    {
        using var command = db.CreateCommand();
        command.CommandText = pragmaSql;
        return Convert.ToInt64(command.ExecuteScalar() ?? 0L);
    }
}
