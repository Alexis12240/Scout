using Microsoft.Data.Sqlite;
using System.Text.Json;
namespace Scout.Core;
public sealed partial class IndexStore
{
    public string DatabasePath=>Path.GetFullPath(new SqliteConnectionStringBuilder(connectionString).DataSource);
    internal (string Identity, long Revision) MetadataGeneration()
    {
        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = "SELECT identity,revision FROM catalog_metadata_generation WHERE singleton=1";
        try
        {
            using var row = c.ExecuteReader();
            if (!row.Read())
            {
                return ("", -1);
            }

            return (row.GetString(0), row.GetInt64(1));
        }
        catch (SqliteException error) when (error.SqliteErrorCode == 1 && error.Message.Contains("no such table", StringComparison.OrdinalIgnoreCase))
        {
            // Legacy or unmigrated databases without the generation table report an absent generation.
            return ("", -1);
        }
    }
    internal IReadOnlyList<string>? MetadataChanges(string identity,long from,long to)
    {
        using var db=Open();var paths=MetadataChangeLog.Paths(db,"catalog_metadata_generation","catalog_metadata_changes",identity,from,to);
        if(paths is null||paths.Count==0)return paths;
        var result=paths.ToHashSet(StringComparer.OrdinalIgnoreCase);using var c=db.CreateCommand();
        c.CommandText="SELECT DISTINCT missing.path FROM catalog_location changed JOIN catalog_location missing ON missing.file_id=changed.file_id AND missing.availability='missing' WHERE changed.path IN (SELECT value FROM json_each($paths)) LIMIT 513";
        c.Parameters.AddWithValue("$paths",JsonSerializer.Serialize(paths));using var rows=c.ExecuteReader();int read=0;while(rows.Read()){if(++read>512)return null;result.Add(rows.GetString(0));if(result.Count>512)return null;}return result.ToArray();
    }
    public IReadOnlyList<IndexedDocument> CatalogMetadataForPaths(IReadOnlyList<string> paths,bool textOnly=false,CancellationToken token=default)
    {
        if(paths.Count>128)throw new ArgumentOutOfRangeException(nameof(paths));token.ThrowIfCancellationRequested();
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT path,name,root,stamp,bytes,body_chars,body_version,content_epoch FROM files WHERE path IN (SELECT value FROM json_each($paths)) AND ($text=0 OR body_has_text=1)";
        c.Parameters.AddWithValue("$paths",JsonSerializer.Serialize(paths));c.Parameters.AddWithValue("$text",textOnly?1:0);
        using var cancel=token.Register(c.Cancel);using var rows=c.ExecuteReader();var result=new List<IndexedDocument>();while(rows.Read()){token.ThrowIfCancellationRequested();result.Add(new(rows.GetString(0),rows.GetString(1),rows.GetString(2),rows.GetInt64(3),rows.GetInt64(4),rows.GetInt32(5),rows.GetInt32(6),rows.GetInt32(7)));}return result;
    }
}
