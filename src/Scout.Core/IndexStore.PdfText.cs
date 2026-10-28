using Microsoft.Data.Sqlite;
namespace Scout.Core;

public sealed partial class IndexStore
{
    public IReadOnlyList<IndexedDocument> PdfTextCandidates(string after,int limit=128,CancellationToken token=default)
    {
        if(limit is <1 or >128)throw new ArgumentOutOfRangeException(nameof(limit));
        using var db=Open();RegisterAccess(db);using var c=db.CreateCommand();
        c.CommandText="""
            SELECT path,name,root,stamp,bytes,body_chars,body_version,content_epoch FROM files
            WHERE bytes>0 AND bytes<=2147483648 AND lower(substr(path,-4))='.pdf'
              AND path COLLATE NOCASE>$after COLLATE NOCASE AND scout_access(path,root)=1
            ORDER BY path COLLATE NOCASE LIMIT $limit
            """;
        c.Parameters.AddWithValue("$after",after);c.Parameters.AddWithValue("$limit",limit);using var cancelled=token.Register(c.Cancel);
        var result=new List<IndexedDocument>();using var rows=c.ExecuteReader();
        while(rows.Read()){token.ThrowIfCancellationRequested();result.Add(new(rows.GetString(0),rows.GetString(1),rows.GetString(2),rows.GetInt64(3),rows.GetInt64(4),rows.GetInt32(5),rows.GetInt32(6),rows.GetInt32(7)));}
        return result;
    }
}
