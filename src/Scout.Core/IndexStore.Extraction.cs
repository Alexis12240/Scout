using Microsoft.Data.Sqlite;
namespace Scout.Core;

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
    bool ExtractionSourceCurrent(SqliteConnection db, ExtractionRevision revision, FileStream source)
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

    static bool HandleIdentityCurrent(ExtractionRevision revision, FileStream source, FileIdentity? pathIdentity = null)
    {
        var d = revision.Document;
        var native = FileIdentity.Read(source.SafeFileHandle);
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
            var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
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
            string? observed = ObserveRevision(prepared.Source);

            using var tx = db.BeginTransaction();
            using var c = db.CreateCommand();
            c.Transaction = tx;
            c.CommandText = "SELECT 1 FROM files f JOIN catalog_location l ON l.path=f.path WHERE f.path=$p AND f.stamp=$s AND f.bytes=$b AND f.content_epoch=$e AND f.body_version=$old AND f.body_stamp=$bs AND l.file_id=$file AND l.revision_id=$revision AND l.availability='available'";
            c.Parameters.AddWithValue("$p", d.Path);
            c.Parameters.AddWithValue("$s", d.Stamp);
            c.Parameters.AddWithValue("$b", d.Bytes);
            c.Parameters.AddWithValue("$e", d.RevisionEpoch);
            c.Parameters.AddWithValue("$old", d.ContentVersion);
            c.Parameters.AddWithValue("$bs", revision.BodyStamp);
            c.Parameters.AddWithValue("$file", revision.FileId);
            c.Parameters.AddWithValue("$revision", revision.RevisionId);
            using var cancel = token.Register(c.Cancel);
            if (c.ExecuteScalar() is null)
            {
                return new(ExtractionCommitState.RevisionChanged);
            }
            c.Parameters.AddWithValue("$v", content.BodyVersion);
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
            return new(ExtractionCommitState.Published);
        }
        finally
        {
            writer.Release();
        }
    }

    static bool IsValidEmptyRepair(ContentExtraction content) => content.Coverage switch
    {
        ExtractionCoverage.Empty => string.IsNullOrEmpty(content.Reason)
            || content.Reason is "no_text" or "no_speech_or_no_text" or "no_speech" or "no_audio_stream"
                or "binary" or "office_entry_missing",
        ExtractionCoverage.Skipped => content.Reason is "asr_disabled" or "ocr_disabled"
            or "no_audio_stream" or "no_speech_or_no_text" or "no_speech"
            or "format_unsupported" or "file_limit" or "pixel_limit"
            or "pdf_encrypted" or "office_entry_limit" or "source_malformed",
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
