using Microsoft.Data.Sqlite;
namespace Scout.Core;

/// <summary>Explicit test/platform boundary. Production uses the opened Windows
/// handle's identity, change time and USN; no timestamp-only fallback is trusted.</summary>
public interface IContentRevisionObserver {string? Observe(FileStream source);}
public sealed record IntegrityRecoveryProgress(bool Active,int Roots,long Checked,long Invalidated,long Preserved,int Pages);
public sealed partial class IndexStore
{
    readonly IContentRevisionObserver? revisionObserver;
    volatile IntegrityRecoveryProgress integrityProgress=new(false,0,0,0,0,0);
    public IntegrityRecoveryProgress IntegrityRecovery=>integrityProgress;
    static void InitializeIntegrityRecovery(SqliteConnection db, SqliteTransaction tx)
    {
        using var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = """
            CREATE TABLE IF NOT EXISTS catalog_source_revision(path TEXT PRIMARY KEY COLLATE NOCASE,stamp INTEGER,bytes INTEGER,epoch INTEGER,token TEXT);
            CREATE TABLE IF NOT EXISTS catalog_integrity_recovery(root TEXT PRIMARY KEY COLLATE NOCASE,journal TEXT NOT NULL,generation INTEGER NOT NULL,last_path TEXT NOT NULL,state TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS catalog_integrity_history(path TEXT COLLATE NOCASE,epoch INTEGER,stamp INTEGER,bytes INTEGER,body TEXT,body_version INTEGER,PRIMARY KEY(path,epoch));
            CREATE INDEX IF NOT EXISTS files_root_path ON files(root,path COLLATE NOCASE);
            """;
        c.ExecuteNonQuery();
    }
    string? ObserveRevision(FileStream source)
    {
        if(revisionObserver is not null)return revisionObserver.Observe(source);
        if(!OperatingSystem.IsWindows())return null;
        var identity=FileIdentity.Read(source.SafeFileHandle);
        return identity is null?null:WindowsHashSource.Revision(source.SafeFileHandle,identity);
    }
    string? ObservePathRevision(string path)
    {
        try
        {
            if(!CanAccessPath(path))return null;
            // Attributes only: the token is identity, change time and USN, never bytes.
            if(revisionObserver is null)return WindowsHashSource.ObserveRevision(path);
            if((File.GetAttributes(path)&(FileAttributes.Offline|FileAttributes.ReparsePoint|(FileAttributes)0x400000|(FileAttributes)0x40000))!=0)return null;
            using var source=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);return ObserveRevision(source);
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException){return null;}
    }
    void SaveObservedRevision(SqliteConnection db, SqliteTransaction tx, IndexedDocument doc, string? observed)
    {
        using var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = "INSERT INTO catalog_source_revision VALUES($p,$s,$b,$e,$t) ON CONFLICT(path) DO UPDATE SET stamp=excluded.stamp,bytes=excluded.bytes,epoch=excluded.epoch,token=excluded.token";
        c.Parameters.AddWithValue("$p", doc.Path);
        c.Parameters.AddWithValue("$s", doc.Stamp);
        c.Parameters.AddWithValue("$b", doc.Bytes);
        c.Parameters.AddWithValue("$e", doc.RevisionEpoch);
        c.Parameters.AddWithValue("$t", (object?)observed ?? DBNull.Value);
        c.ExecuteNonQuery();
    }

    sealed record RecoveryFile(
        string Path,
        long Stamp,
        long Bytes,
        int Epoch,
        long BodyStamp,
        string? Token,
        bool HasStaleRevision,
        long? Created,
        string? NativeId,
        string? VolumeSerial,
        bool HasContentProof);

    bool MatchesLegacyRevision(RecoveryFile file)
    {
        if (file.HasStaleRevision || (file.BodyStamp != file.Stamp && !file.HasContentProof))
        {
            return false;
        }
        try
        {
            if (!CanAccessPath(file.Path))
            {
                return false;
            }
            var identity = FileIdentity.Read(file.Path);
            if (identity is not null)
            {
                return identity.Stamp == file.Stamp
                    && identity.Bytes == file.Bytes
                    && file.NativeId is not null
                    && file.Created is long created
                    && file.VolumeSerial is not null
                    && identity.NativeId == file.NativeId
                    && identity.Created == created
                    && identity.Volume == file.VolumeSerial;
            }
            var info = new FileInfo(file.Path);
            return info.Exists
                && info.LastWriteTimeUtc.Ticks == file.Stamp
                && info.Length == file.Bytes
                && file.NativeId is null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    const string ArchiveAndInvalidateSql = """
        INSERT OR IGNORE INTO catalog_integrity_history
        SELECT path,content_epoch,stamp,bytes,body,body_version
        FROM files WHERE path=$p AND stamp=$s AND bytes=$b AND content_epoch=$e AND length(body)>0;
        DELETE FROM catalog_integrity_history
        WHERE path=$p
          AND (epoch<$e - 1
            OR (epoch<$e AND EXISTS(SELECT 1 FROM catalog_integrity_history WHERE path=$p AND epoch=$e AND length(body)>0)));
        UPDATE files SET content_epoch=content_epoch+1,body='',body_stamp=-1,body_version=0
        WHERE path=$p AND stamp=$s AND bytes=$b AND content_epoch=$e
          AND (length(body)>0
            OR (body_stamp=stamp AND NOT EXISTS(SELECT 1 FROM catalog_extraction e WHERE e.path=$p AND e.coverage='Unsupported'))
            OR EXISTS(SELECT 1 FROM catalog_extraction e WHERE e.path=$p AND e.coverage!='Unsupported'));
        """;

    const string CleanupInvalidatedSql = """
        DELETE FROM catalog_extraction WHERE path=$p;
        DELETE FROM catalog_source_revision WHERE path=$p;
        DELETE FROM catalog_revision_content WHERE revision_id IN (SELECT revision_id FROM catalog_location WHERE path=$p);
        """;

    (RecoveryFile File, bool Preserve) DecideRecovery(RecoveryFile file, bool forcedRoot, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (forcedRoot)
        {
            return (file, false);
        }
        if (file.Token is not null)
        {
            string? observed = ObservePathRevision(file.Path);
            if (observed is not null)
            {
                return (file, file.Token == observed);
            }
            return (file, false);
        }
        return (file, MatchesLegacyRevision(file));
    }

    public async Task PrepareGapRecoveryAsync(ChangeSnapshot changes, IReadOnlyList<string> roots, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var gaps = changes.Gaps.Where(g => g.IntegrityGeneration > 0).ToDictionary(g => g.Root, g => g.IntegrityGeneration, StringComparer.OrdinalIgnoreCase);
        var targetedRoots = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (string root in changes.ContentChangedRoots)
        {
            if (gaps.ContainsKey(root) || changes.Truncated)
            {
                gaps[root] = Math.Max(gaps.GetValueOrDefault(root), changes.Generation);
                continue;
            }
            var specific = changes.Events
                .Where(e => e.ContentChanged && e.Root.Equals(root, StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Path)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (specific.Length > 0)
            {
                targetedRoots[root] = specific;
            }
            else
            {
                gaps[root] = Math.Max(gaps.GetValueOrDefault(root), changes.Generation);
            }
        }
        var force = changes.Gaps.Where(g => g.RevisionDomainChanged).Select(g => g.Root).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selected = roots.Distinct(StringComparer.OrdinalIgnoreCase).Where(gaps.ContainsKey).ToArray();
        var selectedTargeted = roots.Distinct(StringComparer.OrdinalIgnoreCase).Where(r => !gaps.ContainsKey(r) && targetedRoots.ContainsKey(r)).ToArray();
        if (selected.Length == 0 && selectedTargeted.Length == 0)
        {
            return;
        }
        long examined = 0, invalidated = 0, preserved = 0;
        int pages = 0;
        string source = "integrity-recovery/" + Guid.NewGuid().ToString("N");
        integrityProgress = new(true, selected.Length + selectedTargeted.Length, 0, 0, 0, 0);
        try
        {
            foreach (string root in selectedTargeted)
            {
                string[] allTargeted = targetedRoots[root];
                long targetedGen = changes.Generation;
                string targetedAfter = "";
                bool targetedAlreadyDone = false;
                using (var db = Open())
                using (var c = db.CreateCommand())
                {
                    c.CommandText = "SELECT generation,last_path,state FROM catalog_integrity_recovery WHERE root=$r AND journal=$j";
                    c.Parameters.AddWithValue("$r", root);
                    c.Parameters.AddWithValue("$j", changes.JournalIdentity);
                    using var row = c.ExecuteReader();
                    if (row.Read())
                    {
                        long existingGen = row.GetInt64(0);
                        string existingState = row.GetString(2);
                        if (existingGen > targetedGen)
                        {
                            targetedAlreadyDone = true;
                        }
                        else if (existingGen == targetedGen && existingState is "targeted_complete" or "complete")
                        {
                            targetedAlreadyDone = true;
                        }
                        else if (existingGen == targetedGen && existingState == "targeted_running")
                        {
                            targetedAfter = row.GetString(1);
                        }
                    }
                }
                if (targetedAlreadyDone) continue;

                string[] remainingTargeted = string.IsNullOrEmpty(targetedAfter)
                    ? allTargeted
                    : allTargeted.Where(p => string.Compare(p, targetedAfter, StringComparison.OrdinalIgnoreCase) > 0).ToArray();
                if (remainingTargeted.Length == 0) continue;

                var targetedSlices = remainingTargeted.Chunk(128).ToArray();
                for (int sliceIdx = 0; sliceIdx < targetedSlices.Length; sliceIdx++)
                {
                    string[] slice = targetedSlices[sliceIdx];
                    bool isLastSlice = sliceIdx == targetedSlices.Length - 1;
                    string expectedAfter = targetedAfter;
                    using var turn = await DomainWorkTurn.EnterAsync(WorkGraph, WorkDispatchRoute.Maintenance, source, "maintenance.integrity", token, BackendWorkKind.Discovery).ConfigureAwait(false);
                    bool stopRoot = false;
                    await Task.Run(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        var batch = new List<RecoveryFile>(slice.Length);
                        using (var db = Open())
                        using (var c = db.CreateCommand())
                        {
                            c.CommandText = """
                                SELECT f.path,f.stamp,f.bytes,f.content_epoch,f.body_stamp,
                                       CASE WHEN s.stamp=f.stamp AND s.bytes=f.bytes AND s.epoch=f.content_epoch THEN s.token END,
                                       CASE WHEN s.path IS NOT NULL AND s.token IS NOT NULL AND (s.stamp!=f.stamp OR s.bytes!=f.bytes OR s.epoch!=f.content_epoch) THEN 1 ELSE 0 END,
                                       i.created,i.native_id,v.native_serial,
                                       EXISTS(SELECT 1 FROM catalog_revision_content rc JOIN catalog_content cc ON cc.id=rc.content_id WHERE rc.revision_id=l.revision_id AND cc.bytes=f.bytes)
                                FROM files f
                                LEFT JOIN catalog_source_revision s ON s.path=f.path
                                LEFT JOIN catalog_location l ON l.path=f.path AND l.availability='available'
                                LEFT JOIN catalog_instance i ON i.id=l.file_id
                                LEFT JOIN catalog_volume v ON v.id=i.volume_id
                                WHERE f.root=$r AND f.path COLLATE NOCASE IN (SELECT value FROM json_each($paths))
                                """;
                            c.Parameters.AddWithValue("$r", root);
                            c.Parameters.AddWithValue("$paths", System.Text.Json.JsonSerializer.Serialize(slice));
                            using var rows = c.ExecuteReader();
                            while (rows.Read())
                            {
                                batch.Add(new(
                                    rows.GetString(0), rows.GetInt64(1), rows.GetInt64(2), rows.GetInt32(3), rows.GetInt64(4),
                                    rows.IsDBNull(5) ? null : rows.GetString(5), rows.GetInt32(6) != 0,
                                    rows.IsDBNull(7) ? null : rows.GetInt64(7), rows.IsDBNull(8) ? null : rows.GetString(8),
                                    rows.IsDBNull(9) ? null : rows.GetString(9), rows.GetInt32(10) != 0));
                            }
                        }
                        var decisions = batch.Count == 0
                            ? []
                            : batch.Select(file => DecideRecovery(file, forcedRoot: false, token)).ToArray();
                        var toInvalidate = decisions.Where(d => !d.Preserve).Select(d => d.File.Path).ToArray();
                        if (toInvalidate.Length > 0)
                        {
                            string hashes = ContentIdentity.CheckpointDatabase(new SqliteConnectionStringBuilder(connectionString).DataSource);
                            if (File.Exists(hashes)) new ResumableFileHashStore(hashes).InvalidateRevisions(toInvalidate, token);
                        }
                        long batchExamined = 0, batchInvalidated = 0, batchPreserved = 0;
                        writer.Wait(token);
                        try
                        {
                            using var db = Open();
                            using var tx = db.BeginTransaction();
                            using var c = db.CreateCommand();
                            c.Transaction = tx;
                            c.CommandText = "SELECT generation,last_path,state FROM catalog_integrity_recovery WHERE root=$r AND journal=$j";
                            c.Parameters.AddWithValue("$r", root);
                            c.Parameters.AddWithValue("$j", changes.JournalIdentity);
                            using (var receipt = c.ExecuteReader())
                            {
                                if (receipt.Read())
                                {
                                    long existingGen = receipt.GetInt64(0);
                                    string existingState = receipt.GetString(2);
                                    if (existingGen > targetedGen || (existingGen == targetedGen && (existingState is "targeted_complete" or "complete" || (existingState == "targeted_running" && !string.Equals(receipt.GetString(1), expectedAfter, StringComparison.OrdinalIgnoreCase)))))
                                    {
                                        stopRoot = true;
                                        return;
                                    }
                                }
                            }
                            if (decisions.Length > 0)
                            {
                                ApplyRecoveryDecisions(db, tx, decisions, ref batchExamined, ref batchInvalidated, ref batchPreserved, token);
                            }
                            token.ThrowIfCancellationRequested();
                            string nextCursor = slice[^1];
                            c.Parameters.Clear();
                            c.CommandText = "INSERT INTO catalog_integrity_recovery VALUES($r,$j,$g,$p,$s) ON CONFLICT(root) DO UPDATE SET journal=excluded.journal,generation=excluded.generation,last_path=excluded.last_path,state=excluded.state";
                            c.Parameters.AddWithValue("$r", root);
                            c.Parameters.AddWithValue("$j", changes.JournalIdentity);
                            c.Parameters.AddWithValue("$g", targetedGen);
                            c.Parameters.AddWithValue("$p", nextCursor);
                            c.Parameters.AddWithValue("$s", isLastSlice ? "targeted_complete" : "targeted_running");
                            c.ExecuteNonQuery();
                            tx.Commit();
                            targetedAfter = nextCursor;
                        }
                        finally { writer.Release(); }
                        examined += batchExamined; invalidated += batchInvalidated; preserved += batchPreserved; pages++;
                        integrityProgress = new(true, selected.Length + selectedTargeted.Length, examined, invalidated, preserved, pages);
                    }, token).ConfigureAwait(false);
                    if (stopRoot) break;
                }
            }

            foreach (string root in selected)
            {
                bool complete = false;
                bool forcedRoot = force.Contains(root);
                while (!complete)
                {
                    using var turn = await DomainWorkTurn.EnterAsync(WorkGraph, WorkDispatchRoute.Maintenance, source, "maintenance.integrity", token, BackendWorkKind.Discovery).ConfigureAwait(false);
                    await Task.Run(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        string after = "";
                        var batch = new List<RecoveryFile>(128);
                        using (var db = Open())
                        using (var c = db.CreateCommand())
                        {
                            c.CommandText = "SELECT generation,last_path,state FROM catalog_integrity_recovery WHERE root=$r AND journal=$j";
                            c.Parameters.AddWithValue("$r", root);
                            c.Parameters.AddWithValue("$j", changes.JournalIdentity);
                            using (var row = c.ExecuteReader())
                            {
                                if (row.Read())
                                {
                                    if (row.GetInt64(0) > gaps[root])
                                    {
                                        complete = true;
                                        return;
                                    }
                                    if (row.GetInt64(0) == gaps[root] && row.GetString(2) is "running" or "complete")
                                    {
                                        after = row.GetString(1);
                                        if (row.GetString(2) == "complete")
                                        {
                                            complete = true;
                                            return;
                                        }
                                    }
                                }
                            }

                            c.Parameters.Clear();
                            c.CommandText = """
                                SELECT f.path,f.stamp,f.bytes,f.content_epoch,f.body_stamp,
                                       CASE WHEN s.stamp=f.stamp AND s.bytes=f.bytes AND s.epoch=f.content_epoch THEN s.token END,
                                       CASE WHEN s.path IS NOT NULL AND s.token IS NOT NULL AND (s.stamp!=f.stamp OR s.bytes!=f.bytes OR s.epoch!=f.content_epoch) THEN 1 ELSE 0 END,
                                       i.created,i.native_id,v.native_serial,
                                       EXISTS(SELECT 1 FROM catalog_revision_content rc JOIN catalog_content cc ON cc.id=rc.content_id WHERE rc.revision_id=l.revision_id AND cc.bytes=f.bytes)
                                FROM files f
                                LEFT JOIN catalog_source_revision s ON s.path=f.path
                                LEFT JOIN catalog_location l ON l.path=f.path AND l.availability='available'
                                LEFT JOIN catalog_instance i ON i.id=l.file_id
                                LEFT JOIN catalog_volume v ON v.id=i.volume_id
                                WHERE f.root=$r AND f.path COLLATE NOCASE>$after COLLATE NOCASE
                                ORDER BY f.path COLLATE NOCASE LIMIT 128
                                """;
                            c.Parameters.AddWithValue("$r", root);
                            c.Parameters.AddWithValue("$after", after);
                            using var rows = c.ExecuteReader();
                            while (rows.Read())
                            {
                                batch.Add(new(
                                    rows.GetString(0),
                                    rows.GetInt64(1),
                                    rows.GetInt64(2),
                                    rows.GetInt32(3),
                                    rows.GetInt64(4),
                                    rows.IsDBNull(5) ? null : rows.GetString(5),
                                    rows.GetInt32(6) != 0,
                                    rows.IsDBNull(7) ? null : rows.GetInt64(7),
                                    rows.IsDBNull(8) ? null : rows.GetString(8),
                                    rows.IsDBNull(9) ? null : rows.GetString(9),
                                    rows.GetInt32(10) != 0));
                            }
                        }

                        // Metadata only. Never read or hash document bodies here.
                        // When a revision token is absent, only preserve extracted/verified content
                        // if live file identity and metadata still match without invoking observer.
                        var decisions = batch.Select(file => DecideRecovery(file, forcedRoot, token)).ToArray();

                        var toInvalidate = decisions.Where(d => !d.Preserve).Select(d => d.File.Path).ToArray();
                        if (toInvalidate.Length > 0)
                        {
                            string hashes = ContentIdentity.CheckpointDatabase(new SqliteConnectionStringBuilder(connectionString).DataSource);
                            if (File.Exists(hashes))
                            {
                                new ResumableFileHashStore(hashes).InvalidateRevisions(toInvalidate, token);
                            }
                        }

                        long batchExamined = 0, batchInvalidated = 0, batchPreserved = 0;
                        writer.Wait(token);
                        try
                        {
                            using var db = Open();
                            using var tx = db.BeginTransaction();
                            using var c = db.CreateCommand();
                            c.Transaction = tx;
                            // Recheck after metadata IO: another owner may have committed
                            // a newer generation or advanced this cursor while we waited.
                            c.CommandText = "SELECT generation,last_path,state FROM catalog_integrity_recovery WHERE root=$r AND journal=$j";
                            c.Parameters.AddWithValue("$r", root);
                            c.Parameters.AddWithValue("$j", changes.JournalIdentity);
                            using (var receipt = c.ExecuteReader())
                            {
                                if (receipt.Read())
                                {
                                    long generation = receipt.GetInt64(0);
                                    if (generation > gaps[root])
                                    {
                                        complete = true;
                                        return;
                                    }
                                    if (generation == gaps[root] && (receipt.GetString(2) == "complete" || (receipt.GetString(2) == "running" && !string.Equals(receipt.GetString(1), after, StringComparison.OrdinalIgnoreCase))))
                                    {
                                        complete = receipt.GetString(2) == "complete";
                                        return;
                                    }
                                }
                            }

                            ApplyRecoveryDecisions(db, tx, decisions, ref batchExamined, ref batchInvalidated, ref batchPreserved, token);

                            token.ThrowIfCancellationRequested();
                            c.Parameters.Clear();
                            c.CommandText = "INSERT INTO catalog_integrity_recovery VALUES($r,$j,$g,$p,$s) ON CONFLICT(root) DO UPDATE SET journal=excluded.journal,generation=excluded.generation,last_path=excluded.last_path,state=excluded.state";
                            c.Parameters.AddWithValue("$r", root);
                            c.Parameters.AddWithValue("$j", changes.JournalIdentity);
                            c.Parameters.AddWithValue("$g", gaps[root]);
                            c.Parameters.AddWithValue("$p", batch.Count == 0 ? after : batch[^1].Path);
                            c.Parameters.AddWithValue("$s", batch.Count < 128 ? "complete" : "running");
                            c.ExecuteNonQuery();
                            if (batch.Count < 128)
                            {
                                PruneIntegrityHistoryCore(db, tx, DefaultIntegrityHistoryMaxRows, DefaultIntegrityHistoryMaxBodyBytes, 256, token);
                            }
                            tx.Commit();
                            complete = batch.Count < 128;
                            examined += batchExamined;
                            invalidated += batchInvalidated;
                            preserved += batchPreserved;
                            pages++;
                        }
                        finally
                        {
                            writer.Release();
                        }
                        integrityProgress = new(true, selected.Length + selectedTargeted.Length, examined, invalidated, preserved, pages);
                    }, token).ConfigureAwait(false);
                }
            }
        }
        catch (SqliteException) when (token.IsCancellationRequested)
        {
            throw new OperationCanceledException(token);
        }
        finally
        {
            integrityProgress = new(false, selected.Length + selectedTargeted.Length, examined, invalidated, preserved, pages);
        }
    }

    static void ApplyRecoveryDecisions(
        SqliteConnection db,
        SqliteTransaction tx,
        (RecoveryFile File, bool Preserve)[] decisions,
        ref long batchExamined,
        ref long batchInvalidated,
        ref long batchPreserved,
        CancellationToken token)
    {
        using var archiveAndInvalidate = db.CreateCommand();
        archiveAndInvalidate.Transaction = tx;
        archiveAndInvalidate.CommandText = ArchiveAndInvalidateSql;
        var aiPath = archiveAndInvalidate.Parameters.Add("$p", SqliteType.Text);
        var aiStamp = archiveAndInvalidate.Parameters.Add("$s", SqliteType.Integer);
        var aiBytes = archiveAndInvalidate.Parameters.Add("$b", SqliteType.Integer);
        var aiEpoch = archiveAndInvalidate.Parameters.Add("$e", SqliteType.Integer);

        using var changesCommand = db.CreateCommand();
        changesCommand.Transaction = tx;
        changesCommand.CommandText = "SELECT changes()";

        using var cleanupCommand = db.CreateCommand();
        cleanupCommand.Transaction = tx;
        cleanupCommand.CommandText = CleanupInvalidatedSql;
        var cleanPath = cleanupCommand.Parameters.Add("$p", SqliteType.Text);

        foreach (var decision in decisions)
        {
            token.ThrowIfCancellationRequested();
            var file = decision.File;
            batchExamined++;
            if (decision.Preserve)
            {
                batchPreserved++;
                continue;
            }
            aiPath.Value = file.Path;
            aiStamp.Value = file.Stamp;
            aiBytes.Value = file.Bytes;
            aiEpoch.Value = file.Epoch;
            archiveAndInvalidate.ExecuteNonQuery();
            bool changed = Convert.ToInt64(changesCommand.ExecuteScalar()) > 0;
            if (changed)
            {
                batchInvalidated++;
                cleanPath.Value = file.Path;
                cleanupCommand.ExecuteNonQuery();
            }
        }
    }

    internal const int DefaultIntegrityHistoryMaxRows = 4096;
    internal const long DefaultIntegrityHistoryMaxBodyBytes = 32L * 1024 * 1024;

    /// <summary>Boundedly compacts catalog history, expired missing revisions, change-log slots,
    /// and WAL pages while preserving all active, offline, and in-window recovery records.</summary>
    public async Task<DatabaseCompactionResult> CompactCatalogAsync(
        TimeSpan? missingRevisionMaxAge = null,
        int maxBatch = 512,
        int integrityHistoryMaxRows = DefaultIntegrityHistoryMaxRows,
        long integrityHistoryMaxBytes = DefaultIntegrityHistoryMaxBodyBytes,
        int changeLogRetainRevisions = MetadataChangeLog.Capacity,
        long walThresholdBytes = 8L * 1024 * 1024,
        int maxVacuumPages = 512,
        CancellationToken token = default,
        bool truncateWal = true)
    {
        if (readOnly)
        {
            throw new InvalidOperationException("No se puede compactar un índice de solo lectura.");
        }
        var age = missingRevisionMaxAge ?? TimeSpan.FromDays(30);
        if (age < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(missingRevisionMaxAge));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBatch, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(integrityHistoryMaxRows);
        ArgumentOutOfRangeException.ThrowIfNegative(integrityHistoryMaxBytes);
        if (changeLogRetainRevisions is < 0 or > MetadataChangeLog.Capacity)
        {
            throw new ArgumentOutOfRangeException(nameof(changeLogRetainRevisions));
        }
        ArgumentOutOfRangeException.ThrowIfNegative(walThresholdBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(maxVacuumPages);
        token.ThrowIfCancellationRequested();
        string path = DatabasePath;
        long dbBytesBefore = File.Exists(path) ? new FileInfo(path).Length : 0;
        long cutoffTicks = DateTime.UtcNow.Ticks - age.Ticks;
        int pruned = 0;
        using (var db = Open())
        {
            await writer.WaitAsync(token).ConfigureAwait(false);
            try
            {
                // Integrity history is bounded to a few thousand rows: cheap under the writer.
                using var tx = db.BeginTransaction();
                pruned += PruneIntegrityHistoryCore(db, tx, integrityHistoryMaxRows, integrityHistoryMaxBytes, maxBatch, token);
                tx.Commit();
            }
            finally
            {
                writer.Release();
            }
            // Expired revisions are searched without the writer gate or lock (seconds on a
            // large catalog); only each short, re-checked deletion takes them.
            pruned += FileCatalog.PruneMissingRevisions(db, cutoffTicks, maxBatch, token, apply =>
            {
                writer.Wait(token);
                try { apply(); }
                finally { writer.Release(); }
            }).TotalDeleted;
            await writer.WaitAsync(token).ConfigureAwait(false);
            try
            {
                pruned += MetadataChangeLog.Compact(db, catalogue: true, retainRevisions: changeLogRetainRevisions, maxBatch: maxBatch);
            }
            finally
            {
                writer.Release();
            }
        }
        using var walDb = Open();
        var wal = DerivedRetention.CompactWalAndPages(
            walDb,
            path,
            walThresholdBytes,
            maxVacuumPages,
            allowFullVacuum: false,
            forceCheckpoint: pruned > 0,
            token,
            truncate: truncateWal);
        long dbBytesAfter = File.Exists(path) ? new FileInfo(path).Length : 0;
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

    internal static int PruneIntegrityHistoryCore(
        SqliteConnection db,
        SqliteTransaction tx,
        int maxRows,
        long maxBodyBytes,
        int maxBatch,
        CancellationToken token)
    {
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var tableCmd = db.CreateCommand())
        {
            tableCmd.Transaction = tx;
            tableCmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
            using var tableRows = tableCmd.ExecuteReader();
            while (tableRows.Read())
            {
                tables.Add(tableRows.GetString(0));
            }
        }
        int deleted = 0;
        if (tables.Contains("catalog_integrity_history"))
        {
            deleted += PruneIntegrityHistoryTable(db, tx, tables, maxRows, maxBodyBytes, maxBatch, token);
        }
        if (tables.Contains("catalog_body_history"))
        {
            deleted += PruneBodyHistoryTable(db, tx, tables, maxRows, maxBodyBytes, maxBatch, token);
        }
        return deleted;
    }

    static int PruneIntegrityHistoryTable(
        SqliteConnection db,
        SqliteTransaction tx,
        HashSet<string> tables,
        int maxRows,
        long maxBodyBytes,
        int maxBatch,
        CancellationToken token)
    {
        int deleted = 0;
        if (tables.Contains("files"))
        {
            string locationGuard = tables.Contains("catalog_location")
                ? "AND NOT EXISTS(SELECT 1 FROM catalog_location l WHERE l.path = catalog_integrity_history.path AND l.availability IN ('available','offline'))"
                : "";
            using var orphanCmd = db.CreateCommand();
            orphanCmd.Transaction = tx;
            orphanCmd.CommandText = $"""
                DELETE FROM catalog_integrity_history
                WHERE rowid IN (
                    SELECT rowid FROM catalog_integrity_history
                    WHERE NOT EXISTS(SELECT 1 FROM files f WHERE f.path = catalog_integrity_history.path)
                      {locationGuard}
                    LIMIT $limit
                )
                """;
            orphanCmd.Parameters.AddWithValue("$limit", maxBatch);
            deleted += orphanCmd.ExecuteNonQuery();

            using var supersededCmd = db.CreateCommand();
            supersededCmd.Transaction = tx;
            supersededCmd.CommandText = """
                DELETE FROM catalog_integrity_history
                WHERE rowid IN (
                    SELECT h.rowid FROM catalog_integrity_history h
                    WHERE EXISTS(SELECT 1 FROM catalog_integrity_history newer WHERE newer.path = h.path AND newer.epoch > h.epoch)
                       OR EXISTS(SELECT 1 FROM files f WHERE f.path = h.path AND h.epoch < f.content_epoch - 1)
                    LIMIT $limit
                )
                """;
            supersededCmd.Parameters.AddWithValue("$limit", maxBatch);
            deleted += supersededCmd.ExecuteNonQuery();
        }
        long count;
        long totalBytes;
        using (var statsCmd = db.CreateCommand())
        {
            statsCmd.Transaction = tx;
            statsCmd.CommandText = "SELECT count(*), coalesce(sum(length(body)), 0) FROM catalog_integrity_history";
            using var stats = statsCmd.ExecuteReader();
            stats.Read();
            count = stats.GetInt64(0);
            totalBytes = stats.GetInt64(1);
        }
        if (count <= maxRows && totalBytes <= maxBodyBytes)
        {
            return deleted;
        }
        if (tables.Contains("files"))
        {
            deleted += PruneHistoryWithinBudget(
                db,
                tx,
                """
                SELECT h.rowid, length(coalesce(h.body, '')) FROM catalog_integrity_history h
                JOIN files f ON f.path = h.path
                WHERE f.body_stamp = f.stamp AND f.body_stamp >= 0 AND length(f.body) > 0 AND h.epoch < f.content_epoch
                ORDER BY h.epoch ASC, length(h.body) DESC, h.rowid ASC
                LIMIT $limit
                """,
                "DELETE FROM catalog_integrity_history WHERE rowid = $id",
                ref count,
                ref totalBytes,
                maxRows,
                maxBodyBytes,
                maxBatch,
                token);
        }
        if (count > maxRows || totalBytes > maxBodyBytes)
        {
            string activeRecoveryGuard = tables.Contains("files")
                ? "WHERE NOT EXISTS(SELECT 1 FROM files f WHERE f.path = h.path AND f.body_stamp < 0 AND h.epoch = f.content_epoch - 1)"
                : "";
            deleted += PruneHistoryWithinBudget(
                db,
                tx,
                $"""
                SELECT h.rowid, length(coalesce(h.body, '')) FROM catalog_integrity_history h
                {activeRecoveryGuard}
                ORDER BY h.epoch ASC, length(h.body) DESC, h.rowid ASC
                LIMIT $limit
                """,
                "DELETE FROM catalog_integrity_history WHERE rowid = $id",
                ref count,
                ref totalBytes,
                maxRows,
                maxBodyBytes,
                maxBatch,
                token);
        }
        return deleted;
    }

    static int PruneBodyHistoryTable(
        SqliteConnection db,
        SqliteTransaction tx,
        HashSet<string> tables,
        int maxRows,
        long maxBodyBytes,
        int maxBatch,
        CancellationToken token)
    {
        int deleted = 0;
        if (tables.Contains("files"))
        {
            string locationGuard = tables.Contains("catalog_location")
                ? "AND NOT EXISTS(SELECT 1 FROM catalog_location l WHERE l.path = b.path AND l.availability IN ('available','offline'))"
                : "";
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"""
                DELETE FROM catalog_body_history
                WHERE rowid IN (
                    SELECT b.rowid FROM catalog_body_history b
                    WHERE (NOT EXISTS(SELECT 1 FROM files f WHERE f.path = b.path) {locationGuard})
                       OR EXISTS(SELECT 1 FROM files f WHERE f.path = b.path AND b.content_epoch < f.content_epoch - 1)
                    LIMIT $limit
                )
                """;
            cmd.Parameters.AddWithValue("$limit", maxBatch);
            deleted += cmd.ExecuteNonQuery();
        }
        long count;
        long totalBytes;
        using (var statsCmd = db.CreateCommand())
        {
            statsCmd.Transaction = tx;
            statsCmd.CommandText = "SELECT count(*), coalesce(sum(length(body)), 0) FROM catalog_body_history";
            using var stats = statsCmd.ExecuteReader();
            stats.Read();
            count = stats.GetInt64(0);
            totalBytes = stats.GetInt64(1);
        }
        if ((count > maxRows || totalBytes > maxBodyBytes) && tables.Contains("files"))
        {
            deleted += PruneHistoryWithinBudget(
                db,
                tx,
                """
                SELECT b.rowid, length(coalesce(b.body, '')) FROM catalog_body_history b
                JOIN files f ON f.path = b.path
                WHERE f.body_stamp = f.stamp AND f.body_stamp >= 0 AND length(f.body) > 0 AND b.content_epoch < f.content_epoch
                ORDER BY b.archived_at ASC, length(b.body) DESC, b.rowid ASC
                LIMIT $limit
                """,
                "DELETE FROM catalog_body_history WHERE rowid = $id",
                ref count,
                ref totalBytes,
                maxRows,
                maxBodyBytes,
                maxBatch,
                token);
        }
        return deleted;
    }

    static int PruneHistoryWithinBudget(
        SqliteConnection db,
        SqliteTransaction tx,
        string selectSql,
        string deleteSql,
        ref long count,
        ref long totalBytes,
        int maxRows,
        long maxBodyBytes,
        int maxBatch,
        CancellationToken token)
    {
        var victims = new List<(long RowId, long BodyBytes)>();
        using (var selectCmd = db.CreateCommand())
        {
            selectCmd.Transaction = tx;
            selectCmd.CommandText = selectSql;
            selectCmd.Parameters.AddWithValue("$limit", maxBatch);
            using var rows = selectCmd.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                victims.Add((rows.GetInt64(0), rows.GetInt64(1)));
            }
        }
        if (victims.Count == 0)
        {
            return 0;
        }
        int deleted = 0;
        using var deleteCmd = db.CreateCommand();
        deleteCmd.Transaction = tx;
        deleteCmd.CommandText = deleteSql;
        var idParam = deleteCmd.Parameters.Add("$id", SqliteType.Integer);
        deleteCmd.Prepare();
        foreach (var victim in victims)
        {
            if (count <= maxRows && totalBytes <= maxBodyBytes)
            {
                break;
            }
            token.ThrowIfCancellationRequested();
            idParam.Value = victim.RowId;
            int rowsAffected = deleteCmd.ExecuteNonQuery();
            if (rowsAffected > 0)
            {
                deleted += rowsAffected;
                count--;
                totalBytes = Math.Max(0, totalBytes - victim.BodyBytes);
            }
        }
        return deleted;
    }
}
