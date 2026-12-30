using Microsoft.Data.Sqlite;
namespace Scout.Core;

/// <summary>Exponential backoff (60 s -> 5 min) applied when content extraction finds no
/// actionable files or encounters locked-file I/O errors, preventing CPU spin loops.</summary>
public sealed class ExtractionIdleBackoffPolicy(TimeProvider? timeProvider = null, TimeSpan? minDelay = null, TimeSpan? maxDelay = null)
{
    public static readonly TimeSpan DefaultMinDelay = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan DefaultMaxDelay = TimeSpan.FromMinutes(5);
    readonly object gate = new();
    readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    readonly TimeSpan min = minDelay is { } d && d > TimeSpan.Zero ? d : DefaultMinDelay;
    readonly TimeSpan max = maxDelay is { } m && m > TimeSpan.Zero ? m : DefaultMaxDelay;
    int emptyStreak;
    DateTimeOffset nextAttempt = DateTimeOffset.MinValue;

    public int EmptyStreak { get { lock (gate) return emptyStreak; } }
    public DateTimeOffset NextAttempt { get { lock (gate) return nextAttempt; } }

    public bool ShouldRun()
    {
        lock (gate)
        {
            return clock.GetUtcNow() >= nextAttempt;
        }
    }

    public void RecordAdvanced()
    {
        lock (gate)
        {
            emptyStreak = 0;
            nextAttempt = DateTimeOffset.MinValue;
        }
    }

    public void RecordEmptyOrFailure()
    {
        lock (gate)
        {
            int exponent = Math.Min(emptyStreak, 10);
            double seconds = Math.Min(max.TotalSeconds, min.TotalSeconds * Math.Pow(2, exponent));
            emptyStreak = Math.Min(emptyStreak + 1, 32);
            nextAttempt = clock.GetUtcNow().AddSeconds(seconds);
        }
    }
}

public sealed partial class IndexStore
{
    public ExtractionRevision? CaptureExtractionRevision(string path, int version, bool repair)
    {
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="SELECT f.path,f.name,f.root,f.stamp,f.bytes,f.body_chars,f.body_version,f.content_epoch,f.body_stamp,l.file_id,l.revision_id,i.native_id,i.created,v.native_serial FROM files f JOIN catalog_location l ON l.path=f.path JOIN catalog_instance i ON i.id=l.file_id LEFT JOIN catalog_volume v ON v.id=i.volume_id WHERE f.path=$p AND l.availability='available'";
        c.Parameters.AddWithValue("$p",path);using var r=c.ExecuteReader();if(!r.Read())return null;
        var doc=new IndexedDocument(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt64(3),r.GetInt64(4),r.GetInt32(5),r.GetInt32(6),r.GetInt32(7));
        ExtractionNativeIdentity? native=r.IsDBNull(11)||r.IsDBNull(13)?null:new(r.GetString(13),r.GetString(11),r.GetInt64(12));
        return new(doc,r.GetString(9),r.GetString(10),r.GetInt64(8),version,repair,native);
    }
    bool ExtractionSourceCurrent(SqliteConnection db, ExtractionRevision revision, FileStream? source)
    {
        var d = revision.Document;
        if (Excluded(d.Path, d.Root) || !AccessPolicy(d.Root).Check(d.Path, out var pathIdentity).Allowed)
        {
            return false;
        }
        if (!IsObservedPathCurrent(db, d.Path, pathIdentity))
        {
            return false;
        }
        return HandleIdentityCurrent(revision, source, pathIdentity);
    }

    static bool HandleIdentityCurrent(ExtractionRevision revision, FileStream? source, FileIdentity? pathIdentity = null)
    {
        var d = revision.Document;
        var native = source is not null ? FileIdentity.Read(source.SafeFileHandle) : pathIdentity ?? FileIdentity.Read(d.Path);
        if (native is not null)
        {
            if (native.Bytes != d.Bytes || native.Stamp != d.Stamp)
            {
                return false;
            }
            if (pathIdentity is not null && (native.Volume != pathIdentity.Volume || native.NativeId != pathIdentity.NativeId || native.Created != pathIdentity.Created))
            {
                return false;
            }
            return revision.NativeIdentity is not { } expected
                || (native.Volume == expected.Volume && native.NativeId == expected.NativeId && native.Created == expected.Created);
        }
        var info = new FileInfo(d.Path);
        return info.Exists && info.Length == d.Bytes && info.LastWriteTimeUtc.Ticks == d.Stamp && revision.NativeIdentity is null;
    }

    const FileAttributes RecallOnOpenAttribute = (FileAttributes)0x40000;
    const FileAttributes RecallOnDataAccessAttribute = (FileAttributes)0x400000;
    const FileAttributes NonLocalFileAttributes = FileAttributes.Offline | FileAttributes.ReparsePoint | RecallOnOpenAttribute | RecallOnDataAccessAttribute;

    internal bool VerifyUnsupportedExtractionSourceCurrent(ExtractionRevision revision, out bool denied)
    {
        string path = revision.Document.Path;
        string root = revision.Document.Root;
        if (Excluded(path, root))
        {
            denied = true;
            return false;
        }
        var access = AccessPolicy(root).Check(path, out var pathIdentity);
        if (!access.Allowed)
        {
            denied = true;
            return false;
        }
        denied = false;
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & NonLocalFileAttributes) != 0)
            {
                denied = true;
                return false;
            }
            using var db = Open();
            return IsObservedPathCurrent(db, path, pathIdentity) && HandleIdentityCurrent(revision, null, pathIdentity);
        }
        catch (UnauthorizedAccessException)
        {
            denied = true;
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    internal FileStream? OpenExtractionSource(ExtractionRevision revision, out bool denied)
        => OpenExtractionSource(revision, out denied, out _);

    internal FileStream? OpenExtractionSource(ExtractionRevision revision, out bool denied, out string denyReason)
    {
        string path = revision.Document.Path;
        string root = revision.Document.Root;
        if (Excluded(path, root))
        {
            denied = true;
            denyReason = "excluded";
            return null;
        }
        var access = AccessPolicy(root).Check(path);
        if (!access.Allowed)
        {
            denied = true;
            denyReason = access.Reason;
            return null;
        }
        denied = false;
        denyReason = "";
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & NonLocalFileAttributes) != 0)
            {
                denied = true;
                denyReason = (attrs & FileAttributes.ReparsePoint) != 0 ? "reparse_point" : "not_hydrated";
                return null;
            }
            // Held for as long as the file is read, minutes for a recording: whoever uses the computer can still
            // delete it, move it or save another over it. Only writing inside it waits, so that what is read is one version.
            var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            try
            {
                using var db = Open();
                if (ExtractionSourceCurrent(db, revision, source))
                {
                    return source;
                }
                source.Dispose();
                return null;
            }
            catch
            {
                source.Dispose();
                throw;
            }
        }
        catch (UnauthorizedAccessException)
        {
            denied = true;
            denyReason = "denied_or_unavailable";
            return null;
        }
        catch (IOException)
        {
            if (!File.Exists(path))
            {
                denied = false;
                denyReason = "missing";
                return null;
            }
            RecordIoExtractionBackoff(revision);
            throw;
        }
    }

    /// <summary>A read that failed because the file left or another took its place meanwhile: a change, not a fault.</summary>
    internal bool ExtractionSourceLeft(ExtractionRevision revision, FileStream? source)
    {
        try
        {
            using var db = Open();
            return !File.Exists(revision.Document.Path) || !ExtractionSourceCurrent(db, revision, source);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return !File.Exists(revision.Document.Path);
        }
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Stamp, long Bytes, int Epoch, int Version, int Attempts)> ioExtractionAttempts = new(StringComparer.OrdinalIgnoreCase);

    public static TimeSpan ComputeIoRetryBackoff(int attempts)
    {
        int exponent = Math.Clamp(attempts - 1, 0, 10);
        return TimeSpan.FromMinutes(Math.Min(240.0, 5.0 * Math.Pow(2, exponent)));
    }

    long RecordIoExtractionBackoff(ExtractionRevision revision)
    {
        var d = revision.Document;
        if (ioExtractionAttempts.Count >= MaxRecordedSkipsPerScan)
        {
            ioExtractionAttempts.Clear();
        }
        int prior = ioExtractionAttempts.TryGetValue(d.Path, out var existing)
            && existing.Stamp == d.Stamp
            && existing.Bytes == d.Bytes
            && existing.Epoch == d.RevisionEpoch
            && existing.Version == revision.RequestedVersion
            ? existing.Attempts
            : 0;
        int dbAttempts = ReadWorkGraphExtractAttempts(revision);
        int attempt = Math.Max(prior + 1, dbAttempts);
        ioExtractionAttempts[d.Path] = (d.Stamp, d.Bytes, d.RevisionEpoch, revision.RequestedVersion, attempt);
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long retryUntilMs = checked(nowMs + (long)ComputeIoRetryBackoff(attempt).TotalMilliseconds);
        RecordTerminalSkip(
            d.Path,
            "io_locked",
            "io_exception",
            d.Stamp,
            d.Bytes,
            d.RevisionEpoch,
            revision.RequestedVersion,
            writeScanIssue: false,
            retryUntilMs: retryUntilMs);
        return retryUntilMs;
    }

    int ReadWorkGraphExtractAttempts(ExtractionRevision revision)
    {
        if (!File.Exists(WorkGraphPath))
        {
            return 0;
        }
        try
        {
            string nodeId = DurableWorkGraph.Source(revision.Document, "extraction.body") + "/extract";
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = WorkGraphPath, Mode = SqliteOpenMode.ReadOnly, DefaultTimeout = 1 }.ToString());
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT attempts FROM work_node WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", nodeId);
            object? result = cmd.ExecuteScalar();
            return result is null or DBNull ? 0 : Convert.ToInt32(result);
        }
        catch
        {
            return 0;
        }
    }

    public bool HasUnblockedExtractionPriority()
    {
        var reader = ContentReader.Capture();
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var db = Open();
        using var checkTable = db.CreateCommand();
        checkTable.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='extraction_priority'";
        if (checkTable.ExecuteScalar() is null)
        {
            return false;
        }
        RegisterExpectedVersionFunction(db, reader);
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"SELECT f.path,f.root,f.stamp,f.bytes,f.content_epoch,{ExpectedVersionSql} FROM extraction_priority p JOIN files f ON f.path=p.path LEFT JOIN catalog_extraction e ON e.path=f.path WHERE {StaleExtractionSql} LIMIT {ExtractionPageSize}";
        using var rows = cmd.ExecuteReader();
        while (rows.Read())
        {
            string path = rows.GetString(0);
            string root = rows.GetString(1);
            long stamp = rows.GetInt64(2);
            long bytes = rows.GetInt64(3);
            int epoch = rows.GetInt32(4);
            int expectedVersion = rows.GetInt32(5);
            if (!IsBlockedSkipActive(path, stamp, bytes, epoch, expectedVersion, nowMs, out _) && CanAccessPath(path, root))
            {
                return true;
            }
        }
        return false;
    }

    internal async Task<ExtractionCommitResult> PublishExtractionAsync(PreparedExtraction prepared, CancellationToken token)
    {
        var revision = prepared.Revision;
        var d = revision.Document;
        var content = prepared.Content;
        token.ThrowIfCancellationRequested();
        using (var preDb = Open())
        {
            if (!ExtractionSourceCurrent(preDb, revision, prepared.Source))
            {
                return new(ExtractionCommitState.RevisionChanged);
            }
        }
        await writer.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            using var db = Open();
            // Verify live source and capture the OS revision token before opening the write transaction.
            if (!ExtractionSourceCurrent(db, revision, prepared.Source))
            {
                return new(ExtractionCommitState.RevisionChanged);
            }
            string? observed = prepared.Source is not null ? ObserveRevision(prepared.Source) : ObservePathRevision(d.Path);

            using var tx = db.BeginTransaction();
            using var c = db.CreateCommand();
            c.Transaction = tx;
            using var cancel = token.Register(c.Cancel);
            bool wasRebased = false;
            if (prepared.VerifiedContent is { } fusedVerified
                && !TryApplyVerifiedContentInTransaction(c, prepared.SecurityScope, fusedVerified, ref revision, ref d, out wasRebased))
            {
                return new(ExtractionCommitState.RevisionChanged);
            }
            c.Parameters.Clear();
            c.CommandText = "SELECT 1 FROM files f JOIN catalog_location l ON l.path=f.path WHERE f.path=$p AND f.stamp=$s AND f.bytes=$b AND f.content_epoch=$e AND f.body_version=$old AND f.body_stamp=$bs AND l.file_id=$file AND l.revision_id=$revision AND l.availability='available'";
            c.Parameters.AddWithValue("$p", d.Path);
            c.Parameters.AddWithValue("$s", d.Stamp);
            c.Parameters.AddWithValue("$b", d.Bytes);
            c.Parameters.AddWithValue("$e", d.RevisionEpoch);
            c.Parameters.AddWithValue("$old", d.ContentVersion);
            c.Parameters.AddWithValue("$bs", revision.BodyStamp);
            c.Parameters.AddWithValue("$file", revision.FileId);
            c.Parameters.AddWithValue("$revision", revision.RevisionId);
            if (c.ExecuteScalar() is null)
            {
                return new(ExtractionCommitState.RevisionChanged);
            }
            c.Parameters.AddWithValue("$v", content.BodyVersion);
            if (IsTransientWorkerFailure(content))
            {
                return new(ExtractionCommitState.RepairFailed, content.Reason);
            }
            if (revision.Repair && string.IsNullOrWhiteSpace(content.Text))
            {
                if (!IsValidEmptyRepair(content))
                {
                    return new(ExtractionCommitState.RepairFailed, content.Reason);
                }
                string reason = string.IsNullOrWhiteSpace(content.Reason) ? "no_text" : content.Reason;
                c.CommandText = "INSERT INTO catalog_repair_attempt(path,stamp,bytes,epoch,version,reason) VALUES($p,$s,$b,$e,$v,$reason) ON CONFLICT(path) DO UPDATE SET stamp=excluded.stamp,bytes=excluded.bytes,epoch=excluded.epoch,version=excluded.version,reason=excluded.reason";
                c.Parameters.AddWithValue("$reason", reason);
                c.ExecuteNonQuery();
                token.ThrowIfCancellationRequested();
                tx.Commit();
                return new(ExtractionCommitState.RetainedRepair, reason);
            }
            c.CommandText = "UPDATE files SET body=$body,body_stamp=stamp,body_version=$v WHERE path=$p AND stamp=$s AND bytes=$b AND content_epoch=$e";
            c.Parameters.AddWithValue("$body", content.Text);
            c.ExecuteNonQuery();
            c.CommandText = "INSERT INTO catalog_extraction(path,stamp,bytes,body_version,profile,coverage,reason,units_json,media_json) VALUES($p,$s,$b,$v,$profile,$coverage,$reason,$units,$media) ON CONFLICT(path) DO UPDATE SET stamp=excluded.stamp,bytes=excluded.bytes,body_version=excluded.body_version,profile=excluded.profile,coverage=excluded.coverage,reason=excluded.reason,units_json=excluded.units_json,media_json=excluded.media_json";
            c.Parameters.AddWithValue("$profile", content.ExtractorProfile);
            c.Parameters.AddWithValue("$coverage", content.Coverage.ToString());
            c.Parameters.AddWithValue("$reason", content.Reason);
            c.Parameters.AddWithValue("$units", prepared.UnitsJson);
            c.Parameters.AddWithValue("$media", prepared.MediaJson);
            c.ExecuteNonQuery();
            token.ThrowIfCancellationRequested();
            if (!HandleIdentityCurrent(revision, prepared.Source))
            {
                return new(ExtractionCommitState.RevisionChanged);
            }
            SaveObservedRevision(db, tx, d, observed);
            token.ThrowIfCancellationRequested();
            tx.Commit();
            return new(ExtractionCommitState.Published, RebasedRevision: wasRebased ? revision : null);
        }
        finally
        {
            writer.Release();
        }
    }

    internal async Task<ExtractionCommitResult[]> PublishExtractionBatchAsync(IReadOnlyList<PreparedExtraction> batch, CancellationToken token)
    {
        if (batch.Count == 0) return [];
        if (batch.Count == 1) return [await PublishExtractionAsync(batch[0], token).ConfigureAwait(false)];

        var results = new ExtractionCommitResult[batch.Count];
        await writer.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            using var db = Open();
            var observedTokens = new string?[batch.Count];
            var eligible = new bool[batch.Count];
            for (int i = 0; i < batch.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var prepared = batch[i];
                if (!ExtractionSourceCurrent(db, prepared.Revision, prepared.Source))
                {
                    results[i] = new(ExtractionCommitState.RevisionChanged);
                    continue;
                }
                observedTokens[i] = prepared.Source is not null
                    ? ObserveRevision(prepared.Source)
                    : ObservePathRevision(prepared.Revision.Document.Path);
                eligible[i] = true;
            }

            bool anyWrite = false;
            using var tx = db.BeginTransaction();
            using var c = db.CreateCommand();
            c.Transaction = tx;
            using var cancel = token.Register(c.Cancel);

            for (int i = 0; i < batch.Count; i++)
            {
                if (!eligible[i]) continue;
                token.ThrowIfCancellationRequested();
                var prepared = batch[i];
                var revision = prepared.Revision;
                var d = revision.Document;
                var content = prepared.Content;

                bool wasRebased = false;
                if (prepared.VerifiedContent is { } fusedVerified
                    && !TryApplyVerifiedContentInTransaction(c, prepared.SecurityScope, fusedVerified, ref revision, ref d, out wasRebased))
                {
                    results[i] = new(ExtractionCommitState.RevisionChanged);
                    continue;
                }

                c.Parameters.Clear();
                c.CommandText = "SELECT 1 FROM files f JOIN catalog_location l ON l.path=f.path WHERE f.path=$p AND f.stamp=$s AND f.bytes=$b AND f.content_epoch=$e AND f.body_version=$old AND f.body_stamp=$bs AND l.file_id=$file AND l.revision_id=$revision AND l.availability='available'";
                c.Parameters.AddWithValue("$p", d.Path);
                c.Parameters.AddWithValue("$s", d.Stamp);
                c.Parameters.AddWithValue("$b", d.Bytes);
                c.Parameters.AddWithValue("$e", d.RevisionEpoch);
                c.Parameters.AddWithValue("$old", d.ContentVersion);
                c.Parameters.AddWithValue("$bs", revision.BodyStamp);
                c.Parameters.AddWithValue("$file", revision.FileId);
                c.Parameters.AddWithValue("$revision", revision.RevisionId);
                if (c.ExecuteScalar() is null)
                {
                    results[i] = new(ExtractionCommitState.RevisionChanged);
                    continue;
                }
                c.Parameters.AddWithValue("$v", content.BodyVersion);
                if (IsTransientWorkerFailure(content))
                {
                    results[i] = new(ExtractionCommitState.RepairFailed, content.Reason);
                    continue;
                }
                if (revision.Repair && string.IsNullOrWhiteSpace(content.Text))
                {
                    if (!IsValidEmptyRepair(content))
                    {
                        results[i] = new(ExtractionCommitState.RepairFailed, content.Reason);
                        continue;
                    }
                    string reason = string.IsNullOrWhiteSpace(content.Reason) ? "no_text" : content.Reason;
                    c.CommandText = "INSERT INTO catalog_repair_attempt(path,stamp,bytes,epoch,version,reason) VALUES($p,$s,$b,$e,$v,$reason) ON CONFLICT(path) DO UPDATE SET stamp=excluded.stamp,bytes=excluded.bytes,epoch=excluded.epoch,version=excluded.version,reason=excluded.reason";
                    c.Parameters.AddWithValue("$reason", reason);
                    c.ExecuteNonQuery();
                    anyWrite = true;
                    results[i] = new(ExtractionCommitState.RetainedRepair, reason);
                    continue;
                }
                if (!HandleIdentityCurrent(revision, prepared.Source))
                {
                    results[i] = new(ExtractionCommitState.RevisionChanged);
                    continue;
                }
                c.CommandText = "UPDATE files SET body=$body,body_stamp=stamp,body_version=$v WHERE path=$p AND stamp=$s AND bytes=$b AND content_epoch=$e";
                c.Parameters.AddWithValue("$body", content.Text);
                c.ExecuteNonQuery();
                c.CommandText = "INSERT INTO catalog_extraction(path,stamp,bytes,body_version,profile,coverage,reason,units_json,media_json) VALUES($p,$s,$b,$v,$profile,$coverage,$reason,$units,$media) ON CONFLICT(path) DO UPDATE SET stamp=excluded.stamp,bytes=excluded.bytes,body_version=excluded.body_version,profile=excluded.profile,coverage=excluded.coverage,reason=excluded.reason,units_json=excluded.units_json,media_json=excluded.media_json";
                c.Parameters.AddWithValue("$profile", content.ExtractorProfile);
                c.Parameters.AddWithValue("$coverage", content.Coverage.ToString());
                c.Parameters.AddWithValue("$reason", content.Reason);
                c.Parameters.AddWithValue("$units", prepared.UnitsJson);
                c.Parameters.AddWithValue("$media", prepared.MediaJson);
                c.ExecuteNonQuery();
                SaveObservedRevision(db, tx, d, observedTokens[i]);
                anyWrite = true;
                results[i] = new(ExtractionCommitState.Published, RebasedRevision: wasRebased ? revision : null);
            }

            token.ThrowIfCancellationRequested();
            if (anyWrite) tx.Commit();
            return results;
        }
        finally
        {
            writer.Release();
        }
    }

    static bool TryApplyVerifiedContentInTransaction(
        SqliteCommand c,
        string securityScope,
        ContentIdentity.Verified verified,
        ref ExtractionRevision revision,
        ref IndexedDocument doc,
        out bool rebased)
    {
        rebased = false;
        c.Parameters.Clear();
        c.CommandText = "SELECT l.revision_id FROM catalog_location l JOIN catalog_instance i ON i.id=l.file_id JOIN catalog_volume v ON v.id=i.volume_id JOIN catalog_revision r ON r.id=l.revision_id WHERE l.path=$p AND l.availability='available' AND v.native_serial=$serial AND i.native_id=$native AND i.created=$created AND r.stamp=$stamp AND r.bytes=$bytes AND EXISTS(SELECT 1 FROM files f WHERE f.path=l.path AND f.content_epoch=$epoch)";
        c.Parameters.AddWithValue("$p", doc.Path);
        c.Parameters.AddWithValue("$serial", verified.Identity.Volume);
        c.Parameters.AddWithValue("$native", verified.Identity.NativeId);
        c.Parameters.AddWithValue("$created", verified.Identity.Created);
        c.Parameters.AddWithValue("$stamp", verified.Identity.Stamp);
        c.Parameters.AddWithValue("$bytes", verified.Bytes);
        c.Parameters.AddWithValue("$epoch", doc.RevisionEpoch);
        if (c.ExecuteScalar() is not string currentRev)
        {
            return false;
        }

        c.Parameters.Clear();
        c.CommandText = "SELECT c.id FROM catalog_revision_content rc JOIN catalog_content c ON c.id=rc.content_id WHERE rc.revision_id=$r AND c.security_scope=$scope AND c.id!=$id LIMIT 1";
        c.Parameters.AddWithValue("$r", currentRev);
        c.Parameters.AddWithValue("$scope", securityScope);
        c.Parameters.AddWithValue("$id", verified.Key);
        if (c.ExecuteScalar() is not null)
        {
            string replacement = Guid.NewGuid().ToString("N");
            c.Parameters.Clear();
            c.CommandText = """
                INSERT OR IGNORE INTO catalog_body_history SELECT $r,f.path,f.body,f.body_version,f.content_epoch,$now FROM files f JOIN catalog_location l ON l.path=f.path WHERE l.revision_id=$r;
                INSERT INTO catalog_revision SELECT $new,file_id,stamp,bytes,$now,'verified_changed' FROM catalog_revision WHERE id=$r;
                UPDATE files SET body='',body_stamp=-1,content_epoch=content_epoch+1 WHERE path IN (SELECT path FROM catalog_location WHERE revision_id=$r);
                DELETE FROM catalog_extraction WHERE path IN (SELECT path FROM catalog_location WHERE revision_id=$r);
                UPDATE catalog_location SET revision_id=$new WHERE revision_id=$r;
                SELECT content_epoch FROM files WHERE path=$p;
                """;
            c.Parameters.AddWithValue("$r", currentRev);
            c.Parameters.AddWithValue("$new", replacement);
            c.Parameters.AddWithValue("$now", DateTime.UtcNow.Ticks);
            c.Parameters.AddWithValue("$p", doc.Path);
            int updatedEpoch = Convert.ToInt32(c.ExecuteScalar());
            currentRev = replacement;
            doc = doc with { RevisionEpoch = updatedEpoch };
            revision = revision with { Document = doc, RevisionId = replacement, BodyStamp = -1 };
            rebased = true;
        }

        c.Parameters.Clear();
        c.CommandText = "INSERT OR IGNORE INTO catalog_content VALUES($id,$scope,'SHA-256',$hash,$bytes); INSERT OR IGNORE INTO catalog_revision_content VALUES($revision,$id)";
        c.Parameters.AddWithValue("$id", verified.Key);
        c.Parameters.AddWithValue("$scope", securityScope);
        c.Parameters.AddWithValue("$hash", verified.Hash);
        c.Parameters.AddWithValue("$bytes", verified.Bytes);
        c.Parameters.AddWithValue("$revision", currentRev);
        c.ExecuteNonQuery();
        return true;
    }

    static bool IsTransientWorkerFailure(ContentExtraction content) =>
        string.IsNullOrWhiteSpace(content.Text)
        && content.Coverage == ExtractionCoverage.Skipped
        && content.Reason is "ocr_worker_unavailable_or_invalid"
            or "ocr_worker_failed"
            or "ocr_worker_invalid_response"
            or "ocr_worker_protocol_size"
            or "media_timeout";

    static bool IsValidEmptyRepair(ContentExtraction content) => content.Coverage switch
    {
        ExtractionCoverage.Empty => string.IsNullOrEmpty(content.Reason)
            || content.Reason is "no_text" or "no_speech_or_no_text" or "no_speech" or "no_audio_stream"
                or "binary" or "office_entry_missing",
        ExtractionCoverage.Skipped => content.Reason is "asr_disabled" or "ocr_disabled"
            or "no_audio_stream" or "no_speech_or_no_text" or "no_speech"
            or "format_unsupported" or "file_limit" or "pixel_limit"
            or "pdf_encrypted" or "document_encrypted" or "office_entry_limit" or "source_malformed",
        ExtractionCoverage.Unsupported => true,
        ExtractionCoverage.Partial => content.Reason == "timeline_managed",
        _ => false
    };
}

public sealed partial class IndexStore
{
    internal bool ExtractionMaterialized(ExtractionRevision revision)
    {
        var d = revision.Document;
        if (Excluded(d.Path, d.Root) || !AccessPolicy(d.Root).Check(d.Path, out var pathIdentity).Allowed)
        {
            return false;
        }
        using var db = Open();
        if (!IsObservedPathCurrent(db, d.Path, pathIdentity))
        {
            return false;
        }
        using var c = db.CreateCommand();
        c.CommandText = "SELECT 1 FROM files f JOIN catalog_extraction e ON e.path=f.path JOIN catalog_location l ON l.path=f.path WHERE f.path=$p AND f.stamp=$s AND f.bytes=$b AND f.content_epoch=$epoch AND f.body_stamp=f.stamp AND (f.body_version=$v OR lower(substr(f.path,-4))='.pdf' AND f.body_version=1 AND (f.body_has_text=1 AND e.coverage!='Empty' OR e.coverage='Skipped') AND e.profile LIKE 'pdf-geometric%') AND e.stamp=f.stamp AND e.bytes=f.bytes AND e.body_version=f.body_version AND l.file_id=$file AND l.revision_id=$revision";
        c.Parameters.AddWithValue("$p", d.Path);
        c.Parameters.AddWithValue("$s", d.Stamp);
        c.Parameters.AddWithValue("$b", d.Bytes);
        c.Parameters.AddWithValue("$epoch", d.RevisionEpoch);
        c.Parameters.AddWithValue("$v", revision.RequestedVersion);
        c.Parameters.AddWithValue("$file", revision.FileId);
        c.Parameters.AddWithValue("$revision", revision.RevisionId);
        return c.ExecuteScalar() is not null;
    }
}
