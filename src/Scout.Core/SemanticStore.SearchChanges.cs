using Microsoft.Data.Sqlite;

namespace Scout.Core;

public sealed partial class SemanticStore
{
    // A bounded durable invalidation log, not another vector index. A reader
    // falling behind the ring must rebuild; it may never accept a partial delta.
    const int SearchChangeCapacity=8192;
    const int MaxIncrementalDeltaDocuments=1024;
    public long SearchSnapshotRefreshes {get;private set;}

    static void EnsureSearchChangeLog(SqliteConnection db)
    {
        using var transaction=db.BeginTransaction();
        using var command=db.CreateCommand();command.Transaction=transaction;
        command.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='semantic_search_changes'";
        bool migrated=Convert.ToInt64(command.ExecuteScalar())!=0;
        if(!migrated)
        {
            command.CommandText="""
                CREATE TABLE semantic_search_changes(slot INTEGER PRIMARY KEY,revision INTEGER NOT NULL,path TEXT NOT NULL,old_path TEXT);
                CREATE INDEX IF NOT EXISTS semantic_search_changes_revision ON semantic_search_changes(revision);
                UPDATE semantic_search_revision SET identity=hex(randomblob(16)),revision=0 WHERE singleton=1;
                """;command.ExecuteNonQuery();
            foreach(string table in new[]{"semantic_documents","semantic_chunks"})
            foreach(string operation in new[]{"INSERT","UPDATE","DELETE"})
            {
                string path=operation=="DELETE"?"OLD.path":"NEW.path";
                string oldPath=operation=="UPDATE"?"OLD.path":"NULL";
                command.CommandText=$"""
                    DROP TRIGGER IF EXISTS scout_search_{table}_{operation};
                    CREATE TRIGGER scout_search_{table}_{operation} AFTER {operation} ON {table} BEGIN
                      UPDATE semantic_search_revision SET revision=revision+1 WHERE singleton=1;
                      INSERT OR REPLACE INTO semantic_search_changes(slot,revision,path,old_path)
                        SELECT revision % {SearchChangeCapacity},revision,{path},{oldPath} FROM semantic_search_revision WHERE singleton=1;
                    END;
                    """;command.ExecuteNonQuery();
            }
        }
        else
        {
            command.CommandText="SELECT count(*) FROM sqlite_master WHERE type='index' AND name='semantic_search_changes_revision'";
            if(Convert.ToInt64(command.ExecuteScalar())==0)
            {
                command.CommandText="CREATE INDEX IF NOT EXISTS semantic_search_changes_revision ON semantic_search_changes(revision);";
                command.ExecuteNonQuery();
            }
        }
        transaction.Commit();
    }

    SearchSnapshot? RefreshSearchSnapshot(SqliteConnection db,SqliteTransaction transaction,SearchSnapshot previous,long revision,CancellationToken token)
    {
        long gap=revision-previous.Revision;
        if(gap<=0||gap>SearchChangeCapacity)return null;
        using var command=db.CreateCommand();command.Transaction=transaction;using var cancel=token.Register(command.Cancel);
        command.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='semantic_search_changes'";
        if(Convert.ToInt64(command.ExecuteScalar())==0)return null; // Older read-only database.
        command.CommandText="SELECT revision,path,old_path FROM semantic_search_changes WHERE revision>$from AND revision<=$to";
        command.Parameters.AddWithValue("$from",previous.Revision);command.Parameters.AddWithValue("$to",revision);
        var changed=new HashSet<string>(SnapshotPathComparer.Instance);long observed=0;
        using(var rows=command.ExecuteReader())while(rows.Read())
        {token.ThrowIfCancellationRequested();observed++;changed.Add(rows.GetString(1));if(!rows.IsDBNull(2))changed.Add(rows.GetString(2));}
        if(observed!=gap||changed.Count>MaxIncrementalDeltaDocuments)return null;

        // Resolve canonical document spelling/profile before loading changed
        // payloads. SQLite and the managed map both use ASCII-only NOCASE.
        command.CommandText="SELECT path,root FROM semantic_documents WHERE profile=$profile";
        command.Parameters.AddWithValue("$profile",previous.Profile);
        var documents=new List<SnapshotDocument>();var positions=new Dictionary<string,int>(SnapshotPathComparer.Instance);
        long metadata=0;
        using(var rows=command.ExecuteReader())while(rows.Read())
        {
            token.ThrowIfCancellationRequested();string path=rows.GetString(0),root=rows.GetString(1);
            positions.Add(path,documents.Count);documents.Add(new(path,root));metadata+=512+4L*(path.Length+root.Length);
        }
        string changedJson=System.Text.Json.JsonSerializer.Serialize(changed);
        command.CommandText="SELECT count(*) FROM semantic_chunks c JOIN semantic_documents d ON c.path COLLATE NOCASE=d.path WHERE d.profile=$profile AND d.path IN (SELECT value FROM json_each($paths))";
        command.Parameters.AddWithValue("$paths",changedJson);
        long count=Convert.ToInt64(command.ExecuteScalar());
        // Old payload blocks remain owned until compaction. Charge all appended
        // allocations, including transient metadata, before allocating a delta.
        long deltaBytes=checked(count*(previous.Dimension*4L+8)+4096+((count+BlockRows-1)/BlockRows)*256);
        long peakBytes=checked(previous.Bytes+deltaBytes+metadata+previous.Documents.Length*4L);
        if(count>int.MaxValue||peakBytes>searchCacheBudget)return null;
        long bytes=checked(previous.Bytes+deltaBytes+Math.Max(0,metadata-previous.MetadataBytes));
        var additions=new List<VectorBlock>();
        for(long remaining=count;remaining>0;remaining-=BlockRows)
        {token.ThrowIfCancellationRequested();int length=(int)Math.Min(BlockRows,remaining);additions.Add(new(new float[checked(length*previous.Dimension)],new int[length],new int[length],0));}
        command.CommandText="SELECT d.path,c.ordinal,c.vector FROM semantic_documents d JOIN semantic_chunks c ON c.path COLLATE NOCASE=d.path WHERE d.profile=$profile AND length(c.vector)=$bytes AND d.path IN (SELECT value FROM json_each($paths))";
        command.Parameters.AddWithValue("$bytes",checked(previous.Dimension*4));int loaded=0;
        using(var rows=command.ExecuteReader())
        {
            while(rows.Read())
            {
                token.ThrowIfCancellationRequested();if(loaded>=count)throw new InvalidDataException("Semantic delta exceeds its allocation.");
                var block=additions[loaded/BlockRows];int slot=loaded%BlockRows;var vector=(byte[])rows.GetValue(2);
                Buffer.BlockCopy(vector,0,block.Vectors,checked(slot*vector.Length),vector.Length);
                block.Documents[slot]=positions[rows.GetString(0)];block.Ordinals[slot]=rows.GetInt32(1);loaded++;
            }
        }
        for(int i=0;i<additions.Count;i++)additions[i]=additions[i] with{Count=(int)Math.Clamp(loaded-(long)i*BlockRows,0,additions[i].Documents.Length)};
        var remap=new int[previous.Documents.Length];
        for(int i=0;i<remap.Length;i++)remap[i]=!changed.Contains(previous.Documents[i].Path)&&positions.TryGetValue(previous.Documents[i].Path,out int position)?position:-1;
        // Only one search owns this store's gate. Drop cache ownership before
        // mutating its row map; cancellation can discard, never publish half a delta.
        searchSnapshot=null;
        foreach(var block in previous.Blocks)for(int i=0;i<block.Count;i++)
        {token.ThrowIfCancellationRequested();int old=block.Documents[i];block.Documents[i]=old<0?-1:remap[old];}
        token.ThrowIfCancellationRequested();SearchSnapshotRefreshes++;
        return new(previous.Identity,revision,previous.Profile,previous.Dimension,documents.ToArray(),previous.Blocks.Concat(additions).ToArray(),bytes,metadata);
    }
}
