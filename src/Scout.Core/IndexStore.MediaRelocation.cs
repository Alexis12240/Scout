namespace Scout.Core;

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
