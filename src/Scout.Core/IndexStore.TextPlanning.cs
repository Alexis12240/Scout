namespace Scout.Core;

public static class SemanticScopePolicy
{
    static readonly HashSet<string> documents=new([".pdf",".docx",".odt",".txt",".md",".rst",".tex"],StringComparer.OrdinalIgnoreCase);
    public static bool Contains(string path,bool documentsOnly)=>!documentsOnly||documents.Contains(Path.GetExtension(path));
    public static int EstimateChunks(int characters)=>characters<=0?0:characters<=3000?1:1+(int)Math.Ceiling((characters-3000)/2650.0);
}
public sealed partial class IndexStore
{
    public IReadOnlyList<IndexedDocument> TextPlanningPage(string after,bool documentsOnly,int limit=128,CancellationToken token=default)
    {
        if(limit is <1 or >128)throw new ArgumentOutOfRangeException(nameof(limit));
        using var db=Open();RegisterAccess(db);db.CreateFunction<string,int>("scout_text_scope",path=>SemanticScopePolicy.Contains(path,documentsOnly)?1:0);
        using var c=db.CreateCommand();c.CommandText="""
            SELECT path,name,root,stamp,bytes,body_chars,body_version,content_epoch FROM files
            WHERE body_has_text=1 AND path COLLATE NOCASE>$after COLLATE NOCASE
              AND scout_access(path,root)=1 AND scout_text_scope(path)=1
            ORDER BY path COLLATE NOCASE LIMIT $limit;
            """;
        c.Parameters.AddWithValue("$after",after);c.Parameters.AddWithValue("$limit",limit);using var cancelled=token.Register(c.Cancel);
        using var rows=c.ExecuteReader();var result=new List<IndexedDocument>();while(rows.Read()){token.ThrowIfCancellationRequested();result.Add(new(rows.GetString(0),rows.GetString(1),rows.GetString(2),rows.GetInt64(3),rows.GetInt64(4),rows.GetInt32(5),rows.GetInt32(6),rows.GetInt32(7)));}return result;
    }
}
