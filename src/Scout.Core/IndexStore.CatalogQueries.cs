using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Scout.Core;

public sealed partial class IndexStore
{
    /// <summary>Register once on the query connection. Apply
    /// scout_filter(path,stamp,bytes)=1 before ORDER/LIMIT, never after top-k.
    /// Snapshot the filter list so callbacks cannot change an active SQL query.</summary>
    public static void RegisterStructuredFilter(SqliteConnection database,SearchQuery? query)
    {
        ArgumentNullException.ThrowIfNull(database);
        var captured=query is null?null:query with{Filters=Array.AsReadOnly(query.Filters.ToArray())};
        database.CreateFunction<string,long,long,int>("scout_filter",(path,stamp,bytes)=>captured?.Matches(path,stamp,bytes)!=false?1:0,isDeterministic:true);
    }
}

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

public sealed partial class IndexStore
{
    /// <summary>The subset of <paramref name="paths"/> the catalog still holds, compared
    /// exactly as derived plans record them (the catalog's own spelling).</summary>
    internal IReadOnlySet<string> CatalogedPaths(IReadOnlyCollection<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var present = new HashSet<string>(StringComparer.Ordinal);
        if (paths.Count == 0) return present;
        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = "SELECT path FROM files WHERE path IN (SELECT value FROM json_each($paths))";
        c.Parameters.AddWithValue("$paths", JsonSerializer.Serialize(paths));
        using var rows = c.ExecuteReader();
        while (rows.Read()) present.Add(rows.GetString(0));
        return present;
    }
}

public sealed partial class IndexStore
{
    public string DatabasePath=>Path.GetFullPath(new SqliteConnectionStringBuilder(connectionString).DataSource);
    internal bool HasMissingCatalogLocations()
    {
        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = "SELECT 1 FROM catalog_location WHERE availability='missing' LIMIT 1";
        return c.ExecuteScalar() is not null;
    }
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
