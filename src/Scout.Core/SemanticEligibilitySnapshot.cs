namespace Scout.Core;

// A single query's catalog view. This is never an ACL cache: every candidate
// still opens a fresh permission handle and checks all current ancestors.
public sealed class SemanticEligibilitySnapshot
{
    internal sealed record Entry(IndexedDocument Document,string? NativeId,long Created,string? Volume);
    readonly Dictionary<string,Entry> entries;
    readonly ContentAccessPolicy policy;
    readonly Func<string,string,bool> excluded;
    public IReadOnlyList<IndexedDocument> Documents { get; }
    internal SemanticEligibilitySnapshot(IEnumerable<Entry> entries,ContentAccessPolicy policy,Func<string,string,bool> excluded)
    {
        this.entries=entries.ToDictionary(e=>e.Document.Path,StringComparer.OrdinalIgnoreCase);
        Documents=this.entries.Values.Select(e=>e.Document).ToArray();this.policy=policy;this.excluded=excluded;
    }
    // Call before a candidate is admitted to the bounded result set; the caller
    // revalidates final hits with IndexStore.IsCurrent to detect catalog writes
    // occurring since this snapshot (body version/epoch included).
    public bool CanAdmit(string path)
    {
        if(!entries.TryGetValue(path,out var entry))return false;
        var d=entry.Document;
        if(excluded(path,d.Root)||!policy.Check(path,out var actual).Allowed)return false;
        try
        {
            if(actual is not null)
                return actual.Stamp==d.Stamp&&actual.Bytes==d.Bytes&&(entry.NativeId is null||
                    actual.NativeId==entry.NativeId&&actual.Created==entry.Created&&actual.Volume==entry.Volume);
            var info=new FileInfo(path);
            return entry.NativeId is null&&info.Exists&&info.LastWriteTimeUtc.Ticks==d.Stamp&&info.Length==d.Bytes;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return false;}
    }
}

public sealed partial class IndexStore
{
    public SemanticEligibilitySnapshot CreateSemanticEligibility(CancellationToken token=default)
    {
        using var db=Open();using var c=db.CreateCommand();
        c.CommandText="""
            SELECT f.path,f.name,f.root,f.stamp,f.bytes,f.body_chars,f.body_version,f.content_epoch,
                   i.native_id,i.created,v.native_serial
            FROM files f
            LEFT JOIN catalog_location l ON l.path=f.path
            LEFT JOIN catalog_instance i ON i.id=l.file_id
            LEFT JOIN catalog_volume v ON v.id=i.volume_id
            WHERE f.body_has_text=1 AND f.body_stamp=f.stamp
            """;
        using var cancel=token.Register(c.Cancel);var entries=new List<SemanticEligibilitySnapshot.Entry>();
        using var r=c.ExecuteReader();
        while(r.Read())
        {
            token.ThrowIfCancellationRequested();
            var document=new IndexedDocument(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt64(3),r.GetInt64(4),r.GetInt32(5),r.GetInt32(6),r.GetInt32(7));
            entries.Add(new(document,r.IsDBNull(8)?null:r.GetString(8),r.IsDBNull(9)?0:r.GetInt64(9),r.IsDBNull(10)?null:r.GetString(10)));
        }
        var roots=accessRoots??entries.Select(e=>e.Document.Root).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new(entries,new ContentAccessPolicy(roots,ExcludedFolders),Excluded);
    }
}
