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
