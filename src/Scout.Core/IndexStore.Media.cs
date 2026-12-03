using System.Text.Json;

namespace Scout.Core;

public sealed partial class IndexStore
{
    public IReadOnlyList<IndexedDocument> MediaPlanningPage(string after,bool documentsOnly,int limit=128,CancellationToken token=default)
    {
        if(limit is <1 or >128)throw new ArgumentOutOfRangeException(nameof(limit));
        using var db=Open();RegisterAccess(db);
        db.CreateFunction<string,int>("scout_media",path=>MediaFormats.IsImage(path)||MediaFormats.IsAudioVideo(path)||Path.GetExtension(path).Equals(".pdf",StringComparison.OrdinalIgnoreCase)?1:0);
        using var c=db.CreateCommand();c.CommandText="""
            SELECT path,name,root,stamp,bytes,content_epoch FROM files
            WHERE path COLLATE NOCASE>$after COLLATE NOCASE AND scout_media(path)=1
              AND ($documents=0 OR lower(substr(path,-4))='.pdf') AND scout_access(path,root)=1
            ORDER BY path COLLATE NOCASE LIMIT $limit
            """;
        c.Parameters.AddWithValue("$after",after);c.Parameters.AddWithValue("$documents",documentsOnly?1:0);c.Parameters.AddWithValue("$limit",limit);
        using var cancelled=token.Register(c.Cancel);using var rows=c.ExecuteReader();var result=new List<IndexedDocument>();
        while(rows.Read()){token.ThrowIfCancellationRequested();result.Add(new(rows.GetString(0),rows.GetString(1),rows.GetString(2),rows.GetInt64(3),rows.GetInt64(4),RevisionEpoch:rows.GetInt32(5)));}
        return result;
    }
}

public sealed partial class IndexStore
{
    internal IReadOnlyList<SemanticMove> MediaMovesForCandidates(IReadOnlyList<IndexedDocument> candidates,CancellationToken token)
    {
        if(candidates.Count>128)throw new ArgumentOutOfRangeException(nameof(candidates));
        using var db=Open();using var c=db.CreateCommand();c.CommandText="""
            SELECT old.path,now.path,old.file_id,old.revision_id FROM catalog_location now
            JOIN catalog_instance i ON i.id=now.file_id AND i.provider='win32_file_id'
            JOIN catalog_location old INDEXED BY catalog_location_moves ON old.file_id=now.file_id AND old.revision_id=now.revision_id
            WHERE now.path IN (SELECT value FROM json_each($paths)) AND now.availability='available'
              AND old.availability='missing' AND old.path<>now.path COLLATE NOCASE
              AND NOT EXISTS(SELECT 1 FROM catalog_location alternate INDEXED BY catalog_location_moves WHERE alternate.file_id=now.file_id
                AND alternate.revision_id=now.revision_id AND alternate.availability='available' AND alternate.path<>now.path COLLATE NOCASE)
              AND NOT EXISTS(SELECT 1 FROM catalog_location competing INDEXED BY catalog_location_moves WHERE competing.file_id=old.file_id
                AND competing.revision_id=old.revision_id AND competing.availability='missing' AND competing.path<>old.path COLLATE NOCASE)
            ORDER BY now.path
            """;
        c.Parameters.AddWithValue("$paths",JsonSerializer.Serialize(candidates.Select(d=>d.Path)));using var cancelled=token.Register(c.Cancel);
        var result=new List<SemanticMove>();using var rows=c.ExecuteReader();while(rows.Read()){token.ThrowIfCancellationRequested();result.Add(new(rows.GetString(0),rows.GetString(1),rows.GetString(2),rows.GetString(3)));}return result;
    }
    internal bool CatalogPathExists(string path)
    {using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT 1 FROM files WHERE path=$path";c.Parameters.AddWithValue("$path",path);return c.ExecuteScalar() is not null;}
}

public sealed partial class IndexStore
{
    long mediaRelocationVersion;
    // Process-local notification, never evidence or authority to adopt a source.
    public long MediaRelocationVersion=>Interlocked.Read(ref mediaRelocationVersion);
    internal void NotifyMediaRelocation()=>Interlocked.Increment(ref mediaRelocationVersion);
    // Metadata only. Native identity and ambiguity are checked over the entire
    // catalogue before LIMIT; neither originals nor model stores are read here.
    public IReadOnlyList<IndexedDocument> MediaRelocationPage(string after,int limit=128,CancellationToken token=default)
    {
        if(limit is <1 or >128)throw new ArgumentOutOfRangeException(nameof(limit));
        using var db=Open();RegisterAccess(db);
        db.CreateFunction<string,int>("scout_media",path=>MediaFormats.IsImage(path)||MediaFormats.IsAudioVideo(path)||Path.GetExtension(path).Equals(".pdf",StringComparison.OrdinalIgnoreCase)?1:0);
        using var c = db.CreateCommand();
        c.CommandText = """
            SELECT f.path,f.name,f.root,f.stamp,f.bytes,f.content_epoch FROM files f
            JOIN catalog_location now ON now.path=f.path AND now.availability='available'
            JOIN catalog_instance i ON i.id=now.file_id AND i.provider='win32_file_id'
            JOIN catalog_location old INDEXED BY catalog_location_moves ON old.file_id=now.file_id AND old.revision_id=now.revision_id AND old.availability='missing'
            WHERE f.path COLLATE NOCASE>$after COLLATE NOCASE AND scout_media(f.path)=1 AND scout_access(f.path,f.root)=1
              AND old.path<>now.path COLLATE NOCASE
              AND NOT EXISTS(SELECT 1 FROM catalog_location alternate INDEXED BY catalog_location_moves WHERE alternate.file_id=now.file_id
                AND alternate.revision_id=now.revision_id AND alternate.availability='available' AND alternate.path<>now.path COLLATE NOCASE)
              AND NOT EXISTS(SELECT 1 FROM catalog_location competing INDEXED BY catalog_location_moves WHERE competing.file_id=old.file_id
                AND competing.revision_id=old.revision_id AND competing.availability='missing' AND competing.path<>old.path COLLATE NOCASE)
            ORDER BY f.path COLLATE NOCASE LIMIT $limit
            """;
        c.Parameters.AddWithValue("$after",after);c.Parameters.AddWithValue("$limit",limit);
        using var cancelled=token.Register(c.Cancel);using var rows=c.ExecuteReader();var result=new List<IndexedDocument>();
        while(rows.Read()){token.ThrowIfCancellationRequested();result.Add(new(rows.GetString(0),rows.GetString(1),rows.GetString(2),rows.GetInt64(3),rows.GetInt64(4),RevisionEpoch:rows.GetInt32(5)));}
        return result;
    }
}
