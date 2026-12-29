using Microsoft.Data.Sqlite;
namespace Scout.Core;

public enum DocumentInspectionState { Available, NotIndexed, Restricted, Missing, Offline, UnsupportedPath }
public enum DocumentTextState { NotChecked, Pending, Complete, Partial, Empty, Unsupported, Skipped, Stale, Unverified }
public enum DocumentSemanticInspectionState { NotInspected }
public sealed record DocumentInspection(DocumentInspectionState State,DocumentTextState TextState,string Reason)
{
    // Only an accessible current source may expose the stored metadata below.
    public string? Path {get;init;}
    public string? Name {get;init;}
    public string? Root {get;init;}
    public string? IdentityProvider {get;init;}
    public string? CatalogAvailability {get;init;}
    public long? StampUtcTicks {get;init;}
    public long? Bytes {get;init;}
    public int? BodyVersion {get;init;}
    public int? RevisionEpoch {get;init;}
    public int? TextCharacters {get;init;}
    public string? ExtractorProfile {get;init;}
    public ExtractionCoverage? StoredCoverage {get;init;}
    public bool CurrentExtraction {get;init;}
    public DocumentSemanticInspectionState SemanticState=>DocumentSemanticInspectionState.NotInspected;
}

public sealed partial class IndexStore
{
    /// <summary>Read existing catalogue metadata after ordinary access checks.
    /// Never parses/hashes a source or opens/migrates semantic/media sidecars.
    /// Complete refers only to the current bounded text-extraction contract.</summary>
    public DocumentInspection InspectDocument(string path,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(path);token.ThrowIfCancellationRequested();
        string full;
        try{full=System.IO.Path.GetFullPath(path);}
        catch(Exception error)when(error is ArgumentException or NotSupportedException or PathTooLongException)
        {return new(DocumentInspectionState.UnsupportedPath,DocumentTextState.NotChecked,"invalid_path");}
        var roots=accessRoots?.ToArray()??[];
        string? root=roots.Where(r=>ContentAccessPolicy.IsWithin(full,r)).OrderByDescending(r=>r.Length).FirstOrDefault();
        if(root is null)return new(DocumentInspectionState.Restricted,DocumentTextState.NotChecked,"outside_roots");
        if(Excluded(full,root))return new(DocumentInspectionState.Restricted,DocumentTextState.NotChecked,"excluded");
        var access = AccessPolicy(root).Check(full, out _);
        if (!access.Allowed)
        {
            return UnavailableInspection(full, root, access.Reason);
        }
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        using var c = db.CreateCommand();
        c.CommandText = """
            SELECT f.path,f.name,f.root,f.stamp,f.bytes,f.body_version,f.content_epoch,f.body_chars,f.body_has_text,f.body_stamp,
                   substr(i.provider,1,128),substr(l.availability,1,64),
                   e.stamp,e.bytes,e.body_version,substr(e.profile,1,512),substr(e.coverage,1,64),substr(e.reason,1,512),
                   s.stamp,s.bytes,s.epoch,
                   i.native_id,i.created,v.native_serial
            FROM files f
            LEFT JOIN catalog_location l ON l.path=f.path
            LEFT JOIN catalog_instance i ON i.id=l.file_id
            LEFT JOIN catalog_volume v ON v.id=i.volume_id
            LEFT JOIN catalog_extraction e ON e.path=f.path
            LEFT JOIN catalog_source_revision s ON s.path=f.path
            WHERE f.path=$path
            """;
        c.Parameters.AddWithValue("$path", full);
        using var cancelled = token.Register(c.Cancel);
        DocumentInspection result;
        long snapshotStamp;
        long snapshotBytes;
        string? nativeId;
        long? nativeCreated;
        string? volumeSerial;
        using (var row = c.ExecuteReader())
        {
            if (!row.Read())
            {
                return new(DocumentInspectionState.NotIndexed, DocumentTextState.NotChecked, "not_in_catalog");
            }
            snapshotStamp = row.GetInt64(3);
            snapshotBytes = row.GetInt64(4);
            int version = row.GetInt32(5), epoch = row.GetInt32(6);
            bool hasText = row.GetInt32(8) != 0;
            string? profile = row.IsDBNull(15) ? null : row.GetString(15);
            string? reason = row.IsDBNull(17) ? null : row.GetString(17);
            nativeId = row.IsDBNull(21) ? null : row.GetString(21);
            nativeCreated = row.IsDBNull(22) ? null : row.GetInt64(22);
            volumeSerial = row.IsDBNull(23) ? null : row.GetString(23);
            ExtractionCoverage? coverage = !row.IsDBNull(16) && Enum.TryParse<ExtractionCoverage>(row.GetString(16), true, out var parsed) && Enum.IsDefined(parsed) ? parsed : null;
            var state = DocumentTextState.Pending;
            string code = "pending_extraction";
            bool current = false;
            if (!row.IsDBNull(11) && row.GetString(11) != "available")
            {
                state = DocumentTextState.Stale;
                code = "catalog_location_unavailable";
            }
            else if (row.IsDBNull(12))
            {
                if (hasText)
                {
                    state = DocumentTextState.Unverified;
                    code = "coverage_unrecorded";
                }
            }
            else if (row.GetInt64(12) != snapshotStamp || row.GetInt64(13) != snapshotBytes || row.GetInt32(14) != version || row.GetInt64(9) != snapshotStamp)
            {
                state = DocumentTextState.Stale;
                code = "extraction_revision_mismatch";
            }
            else if (row.IsDBNull(18) || row.GetInt64(18) != snapshotStamp || row.GetInt64(19) != snapshotBytes || row.GetInt32(20) != epoch)
            {
                state = DocumentTextState.Unverified;
                code = "extraction_epoch_unverified";
            }
            else if (version != ContentReader.CurrentVersion(full))
            {
                state = DocumentTextState.Stale;
                code = "extractor_version_changed";
            }
            else if (coverage is null)
            {
                state = DocumentTextState.Unverified;
                code = "coverage_unknown";
            }
            else
            {
                current = true;
                code = string.IsNullOrWhiteSpace(reason) ? "current_text_contract" : reason;
                state = coverage switch
                {
                    ExtractionCoverage.Complete => DocumentTextState.Complete,
                    ExtractionCoverage.Partial => DocumentTextState.Partial,
                    ExtractionCoverage.Empty => DocumentTextState.Empty,
                    ExtractionCoverage.Unsupported => DocumentTextState.Unsupported,
                    ExtractionCoverage.Skipped => DocumentTextState.Skipped,
                    _ => DocumentTextState.Unverified
                };
            }
            result = new(DocumentInspectionState.Available, state, code)
            {
                Path = row.GetString(0),
                Name = row.GetString(1),
                Root = row.GetString(2),
                StampUtcTicks = snapshotStamp,
                Bytes = snapshotBytes,
                BodyVersion = version,
                RevisionEpoch = epoch,
                TextCharacters = row.GetInt32(7),
                IdentityProvider = row.IsDBNull(10) ? null : row.GetString(10),
                CatalogAvailability = row.IsDBNull(11) ? null : row.GetString(11),
                ExtractorProfile = profile,
                StoredCoverage = coverage,
                CurrentExtraction = current
            };
        }
        token.ThrowIfCancellationRequested();
        // Recheck live scope/access and observed identity without reopening SQLite.
        var liveRoots = accessRoots?.ToArray() ?? [];
        string? liveRoot = liveRoots.Where(r => ContentAccessPolicy.IsWithin(full, r)).OrderByDescending(r => r.Length).FirstOrDefault();
        if (liveRoot is null || Excluded(full, liveRoot) || !AccessPolicy(liveRoot).Check(full, out var liveIdentity).Allowed)
        {
            return new(DocumentInspectionState.Restricted, DocumentTextState.NotChecked, "access_changed");
        }
        bool observedCurrent;
        if (liveIdentity is not null)
        {
            observedCurrent = liveIdentity.Stamp == snapshotStamp
                && liveIdentity.Bytes == snapshotBytes
                && (nativeId is null || (liveIdentity.NativeId == nativeId && liveIdentity.Created == nativeCreated && liveIdentity.Volume == volumeSerial));
        }
        else
        {
            var info = new FileInfo(full);
            observedCurrent = info.Exists
                && info.LastWriteTimeUtc.Ticks == snapshotStamp
                && info.Length == snapshotBytes
                && nativeId is null;
        }
        if (!observedCurrent)
        {
            return result with { TextState = DocumentTextState.Stale, Reason = "source_changed", CurrentExtraction = false };
        }
        return result;
    }
    static DocumentInspection UnavailableInspection(string path,string root,string reason)
    {
        DocumentInspectionState state=reason switch
        {"not_hydrated"=>DocumentInspectionState.Offline,"not_file"=>DocumentInspectionState.UnsupportedPath,_=>DocumentInspectionState.Restricted};
        if(reason=="denied_or_unavailable")
        {
            try{_ = File.GetAttributes(path);}
            catch(FileNotFoundException){state=DocumentInspectionState.Missing;reason="source_missing";}
            catch(DirectoryNotFoundException)
            {
                try{_ = File.GetAttributes(root);state=DocumentInspectionState.Missing;reason="source_missing";}
                catch(Exception error)when(error is FileNotFoundException or DirectoryNotFoundException){state=DocumentInspectionState.Offline;reason="root_unavailable";}
                catch(UnauthorizedAccessException){reason="access_denied";}
                catch(IOException){reason="source_unavailable";}
            }
            catch(UnauthorizedAccessException){reason="access_denied";}
            catch(IOException){reason="source_unavailable";}
        }
        return new(state,DocumentTextState.NotChecked,reason);
    }
}
