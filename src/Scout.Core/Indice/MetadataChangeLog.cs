using Microsoft.Data.Sqlite;
namespace Scout.Core;
internal static class MetadataChangeLog
{
    internal const int Capacity=8192;
    internal static void Initialize(SqliteConnection db,bool catalogue)
    {
        string generation=catalogue?"catalog_metadata_generation":"semantic_maintenance_generation",changes=catalogue?"catalog_metadata_changes":"semantic_maintenance_changes";
        using var c=db.CreateCommand();c.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name=$table";c.Parameters.AddWithValue("$table",changes);bool exists=Convert.ToInt64(c.ExecuteScalar())!=0;c.Parameters.Clear();
        using var tx=db.BeginTransaction();c.Transaction=tx;
        if(!exists)
        {
            c.CommandText=$"CREATE TABLE IF NOT EXISTS {generation}(singleton INTEGER PRIMARY KEY CHECK(singleton=1),identity TEXT NOT NULL,revision INTEGER NOT NULL); INSERT OR IGNORE INTO {generation} VALUES(1,lower(hex(randomblob(16))),0); CREATE TABLE {changes}(slot INTEGER PRIMARY KEY,revision INTEGER NOT NULL,path TEXT NOT NULL,old_path TEXT); UPDATE {generation} SET identity=lower(hex(randomblob(16))),revision=0";c.ExecuteNonQuery();
        }
        c.CommandText=$"CREATE INDEX IF NOT EXISTS {changes}_revision ON {changes}(revision)";c.ExecuteNonQuery();
        foreach(string table in catalogue?new[]{"files"}:new[]{"semantic_documents","semantic_pending","semantic_pending_input"})foreach(string op in new[]{"INSERT","UPDATE","DELETE"})
        {
            string trigger=catalogue?"catalog_metadata_"+op.ToLowerInvariant():"semantic_maintenance_"+table+"_"+op;
            string path=op=="DELETE"?"old.path":"new.path",old=op=="UPDATE"?"old.path":"NULL";
            string guard=catalogue&&op=="UPDATE"?"WHEN old.path IS NOT new.path OR old.name IS NOT new.name OR old.root IS NOT new.root OR old.stamp<>new.stamp OR old.bytes<>new.bytes OR old.body IS NOT new.body OR old.body_version<>new.body_version OR old.content_epoch<>new.content_epoch OR old.body_stamp<>new.body_stamp":"";
            EnsureTrigger(c,trigger,$"CREATE TRIGGER {trigger} AFTER {op} ON {table} {guard} BEGIN {Append(generation,changes,path,old)} END");
        }
        tx.Commit();
    }
    internal static void EnsureCatalogRelations(SqliteConnection db)
    {
        using var tx=db.BeginTransaction();using var c=db.CreateCommand();c.Transaction=tx;
        foreach(string op in new[]{"INSERT","UPDATE","DELETE"})
        {
            string path=op=="DELETE"?"''":op=="UPDATE"?"CASE WHEN old.file_id<>new.file_id THEN '' ELSE new.path END":"new.path";
            string old=op=="UPDATE"?"old.path":"NULL";
            string guard=op=="UPDATE"?"WHEN old.path IS NOT new.path OR old.root IS NOT new.root OR old.file_id<>new.file_id OR old.revision_id<>new.revision_id OR old.availability<>new.availability":"";
            string trigger=$"catalog_metadata_location_{op}";
            EnsureTrigger(c,trigger,$"CREATE TRIGGER {trigger} AFTER {op} ON catalog_location {guard} BEGIN {Append("catalog_metadata_generation","catalog_metadata_changes",path,old)} END");
        }
        EnsureTrigger(c,"catalog_metadata_instance_update",$"CREATE TRIGGER catalog_metadata_instance_update AFTER UPDATE OF provider,native_id,created ON catalog_instance BEGIN {Append("catalog_metadata_generation","catalog_metadata_changes","''","NULL")} END");
        tx.Commit();
    }
    // An outer UPSERT's conflict policy can override INSERT OR REPLACE inside a
    // trigger. Delete the reused ring slot explicitly before inserting, in the
    // same transaction. Existing generations and receipts survive this migration.
    internal const string CatalogSlotReuse="DELETE FROM catalog_metadata_changes WHERE slot=";
    static string Append(string generation,string changes,string path,string old)
        =>$"UPDATE {generation} SET revision=revision+1; DELETE FROM {changes} WHERE slot=(SELECT revision % {Capacity} FROM {generation}); INSERT INTO {changes} SELECT revision % {Capacity},revision,{path},{old} FROM {generation};";
    static void EnsureTrigger(SqliteCommand command,string name,string definition)
    {
        command.Parameters.Clear();command.CommandText="SELECT sql FROM sqlite_master WHERE type='trigger' AND name=$name";command.Parameters.AddWithValue("$name",name);
        string? previous=command.ExecuteScalar() as string;command.Parameters.Clear();
        if(string.Equals(previous,definition,StringComparison.Ordinal))return;
        command.CommandText=$"DROP TRIGGER IF EXISTS {name}; {definition}";command.ExecuteNonQuery();
    }
    internal static (string Identity,long Revision) Generation(SqliteConnection db,string table)
    {using var c=db.CreateCommand();c.CommandText=$"SELECT identity,revision FROM {table} WHERE singleton=1";using var r=c.ExecuteReader();r.Read();return(r.GetString(0),r.GetInt64(1));}
    internal static IReadOnlyList<string>? Paths(SqliteConnection db,string generation,string changes,string identity,long from,long to,int limit=512,bool replacedInPlace=false)
    {
        if(to<from||to-from>Capacity)return null;
        using var tx=db.BeginTransaction(deferred:true);using var c=db.CreateCommand();c.Transaction=tx;
        c.CommandText=$"SELECT identity,revision FROM {generation} WHERE singleton=1";using(var row=c.ExecuteReader())if(!row.Read()||row.GetString(0)!=identity||row.GetInt64(1)<to)return null;
        c.CommandText=$"SELECT count(*) FROM {changes} WHERE revision>$from AND revision<=$to";c.Parameters.AddWithValue("$from",from);c.Parameters.AddWithValue("$to",to);if(Convert.ToInt64(c.ExecuteScalar())!=to-from)return null;
        // A file replaced by another in the same path has no path of its own in the log, only the one of its place.
        string path=replacedInPlace?"CASE WHEN path='' THEN coalesce(old_path,'') ELSE path END":"path";
        c.CommandText=$"SELECT {path} FROM {changes} WHERE revision>$from AND revision<=$to UNION SELECT old_path FROM {changes} WHERE revision>$from AND revision<=$to AND old_path IS NOT NULL LIMIT $limit";c.Parameters.AddWithValue("$limit",limit+1);
        var result=new HashSet<string>(StringComparer.OrdinalIgnoreCase);int read=0;using(var rows=c.ExecuteReader())while(rows.Read()){if(++read>limit)return null;if(rows.GetString(0).Length==0)return null;result.Add(rows.GetString(0));}return result.ToArray();
    }

    /// <summary>Boundedly prunes change-log slots older than the retained cursor window
    /// without resetting generation identity/revision or altering EnsureCatalogRelations triggers.</summary>
    internal static int Compact(SqliteConnection db, bool catalogue, int retainRevisions = Capacity, int maxBatch = 4096)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (retainRevisions is < 0 or > Capacity)
        {
            throw new ArgumentOutOfRangeException(nameof(retainRevisions));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBatch, 1);
        string generation = catalogue ? "catalog_metadata_generation" : "semantic_maintenance_generation";
        string changes = catalogue ? "catalog_metadata_changes" : "semantic_maintenance_changes";
        using var check = db.CreateCommand();
        check.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN ($g,$c)";
        check.Parameters.AddWithValue("$g", generation);
        check.Parameters.AddWithValue("$c", changes);
        if (Convert.ToInt64(check.ExecuteScalar()) != 2)
        {
            return 0;
        }
        using var tx = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = $"SELECT revision FROM {generation} WHERE singleton=1";
        if (command.ExecuteScalar() is not long currentRevision)
        {
            tx.Commit();
            return 0;
        }
        long cutoffRevision = Math.Max(0, currentRevision - retainRevisions);
        command.CommandText = $"""
            DELETE FROM {changes}
            WHERE slot IN (
                SELECT slot FROM {changes}
                WHERE revision <= $cutoff OR slot < 0 OR slot >= $capacity
                ORDER BY revision ASC
                LIMIT $limit
            )
            """;
        command.Parameters.AddWithValue("$cutoff", cutoffRevision);
        command.Parameters.AddWithValue("$capacity", Capacity);
        command.Parameters.AddWithValue("$limit", maxBatch);
        int removed = command.ExecuteNonQuery();
        tx.Commit();
        return removed;
    }
}
