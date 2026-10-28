using Microsoft.Data.Sqlite;
namespace Scout.Core;
internal static class MetadataChangeLog
{
    internal const int Capacity=8192;
    internal static void Initialize(SqliteConnection db,bool catalogue)
    {
        string generation=catalogue?"catalog_metadata_generation":"semantic_maintenance_generation",changes=catalogue?"catalog_metadata_changes":"semantic_maintenance_changes";
        using var c=db.CreateCommand();c.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name=$table";c.Parameters.AddWithValue("$table",changes);if(Convert.ToInt64(c.ExecuteScalar())!=0)return;c.Parameters.Clear();
        using var tx=db.BeginTransaction();c.Transaction=tx;c.CommandText=$"CREATE TABLE IF NOT EXISTS {generation}(singleton INTEGER PRIMARY KEY CHECK(singleton=1),identity TEXT NOT NULL,revision INTEGER NOT NULL); INSERT OR IGNORE INTO {generation} VALUES(1,lower(hex(randomblob(16))),0); CREATE TABLE {changes}(slot INTEGER PRIMARY KEY,revision INTEGER NOT NULL,path TEXT NOT NULL,old_path TEXT); UPDATE {generation} SET identity=lower(hex(randomblob(16))),revision=0";c.ExecuteNonQuery();
        foreach(string table in catalogue?new[]{"files"}:new[]{"semantic_documents","semantic_pending","semantic_pending_input"})foreach(string op in new[]{"INSERT","UPDATE","DELETE"})
        {
            string trigger=catalogue?"catalog_metadata_"+op.ToLowerInvariant():"semantic_maintenance_"+table+"_"+op;
            string path=op=="DELETE"?"old.path":"new.path",old=op=="UPDATE"?"old.path":"NULL";
            string guard=catalogue&&op=="UPDATE"?"WHEN old.path IS NOT new.path OR old.name IS NOT new.name OR old.root IS NOT new.root OR old.stamp<>new.stamp OR old.bytes<>new.bytes OR old.body IS NOT new.body OR old.body_version<>new.body_version OR old.content_epoch<>new.content_epoch OR old.body_stamp<>new.body_stamp":"";
            c.CommandText=$"DROP TRIGGER IF EXISTS {trigger}; CREATE TRIGGER {trigger} AFTER {op} ON {table} {guard} BEGIN UPDATE {generation} SET revision=revision+1; INSERT OR REPLACE INTO {changes} SELECT revision % {Capacity},revision,{path},{old} FROM {generation};END";c.ExecuteNonQuery();
        }
        tx.Commit();
    }
    internal static void EnsureCatalogRelations(SqliteConnection db)
    {
        using var c=db.CreateCommand();
        foreach(string op in new[]{"INSERT","UPDATE","DELETE"})
        {
            string path=op=="DELETE"?"''":op=="UPDATE"?"CASE WHEN old.file_id<>new.file_id THEN '' ELSE new.path END":"new.path";
            string old=op=="UPDATE"?"old.path":"NULL";
            string guard=op=="UPDATE"?"WHEN old.path IS NOT new.path OR old.root IS NOT new.root OR old.file_id<>new.file_id OR old.revision_id<>new.revision_id OR old.availability<>new.availability":"";
            c.CommandText=$"CREATE TRIGGER IF NOT EXISTS catalog_metadata_location_{op} AFTER {op} ON catalog_location {guard} BEGIN UPDATE catalog_metadata_generation SET revision=revision+1;INSERT OR REPLACE INTO catalog_metadata_changes SELECT revision % {Capacity},revision,{path},{old} FROM catalog_metadata_generation;END";c.ExecuteNonQuery();
        }
        c.CommandText=$"CREATE TRIGGER IF NOT EXISTS catalog_metadata_instance_update AFTER UPDATE OF provider,native_id,created ON catalog_instance BEGIN UPDATE catalog_metadata_generation SET revision=revision+1;INSERT OR REPLACE INTO catalog_metadata_changes SELECT revision % {Capacity},revision,'',NULL FROM catalog_metadata_generation;END";c.ExecuteNonQuery();
    }
    internal static (string Identity,long Revision) Generation(SqliteConnection db,string table)
    {using var c=db.CreateCommand();c.CommandText=$"SELECT identity,revision FROM {table} WHERE singleton=1";using var r=c.ExecuteReader();r.Read();return(r.GetString(0),r.GetInt64(1));}
    internal static IReadOnlyList<string>? Paths(SqliteConnection db,string generation,string changes,string identity,long from,long to,int limit=512)
    {
        if(to<from||to-from>Capacity)return null;
        using var tx=db.BeginTransaction(deferred:true);using var c=db.CreateCommand();c.Transaction=tx;
        c.CommandText=$"SELECT identity,revision FROM {generation} WHERE singleton=1";using(var row=c.ExecuteReader())if(!row.Read()||row.GetString(0)!=identity||row.GetInt64(1)<to)return null;
        c.CommandText=$"SELECT count(*) FROM {changes} WHERE revision>$from AND revision<=$to";c.Parameters.AddWithValue("$from",from);c.Parameters.AddWithValue("$to",to);if(Convert.ToInt64(c.ExecuteScalar())!=to-from)return null;
        c.CommandText=$"SELECT path FROM {changes} WHERE revision>$from AND revision<=$to UNION SELECT old_path FROM {changes} WHERE revision>$from AND revision<=$to AND old_path IS NOT NULL LIMIT $limit";c.Parameters.AddWithValue("$limit",limit+1);
        var result=new HashSet<string>(StringComparer.OrdinalIgnoreCase);int read=0;using(var rows=c.ExecuteReader())while(rows.Read()){if(++read>limit)return null;if(rows.GetString(0).Length==0)return null;result.Add(rows.GetString(0));}return result.ToArray();
    }
}
