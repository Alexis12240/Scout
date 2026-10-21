using Microsoft.Data.Sqlite;

namespace Scout.Core;

public sealed record SemanticRelocationReport(int MovedDocuments,int ReusedChunks,int SkippedDocuments,bool Cached)
{
    public int PendingDocuments {get;init;}
    public int PendingChunks {get;init;}
}

public sealed partial class SemanticStore
{
    readonly SemaphoreSlim moveGate=new(1);
    (string Identity,long CatalogRevision,string SemanticIdentity,long SemanticRevision,string Profile,int Dimension,string Access)? lastMoveCheck;
    (string Identity,long Revision) SearchGeneration()
    {
        using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT s.identity||p.identity,s.revision+p.revision FROM semantic_search_revision s,semantic_pending_revision p WHERE s.singleton=1 AND p.singleton=1";
        using var r=c.ExecuteReader();r.Read();return(r.GetString(0),r.GetInt64(1));
    }
    // Preserve the actual model input title separately from the current display name.
    // Physical identity and exact completed chunk text are required for relocation.
    public SemanticRelocationReport RelocateExactMoves(IndexStore index,string profile,int dimension,CancellationToken token=default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dimension);
        moveGate.Wait(token);
        try
        {
            var generation=index.MoveGeneration();var access=index.MoveAccessIdentity;
            var semantic=SearchGeneration();
            var key=(generation.Identity,generation.Revision,semantic.Identity,semantic.Revision,profile,dimension,access);
            if(lastMoveCheck==key)return new(0,0,0,true);
            var live=index.Documents().ToDictionary(d=>d.Path,StringComparer.OrdinalIgnoreCase);
            int moved=0,chunks=0,skipped=0,pendingDocuments=0,pendingChunks=0;bool retryNeeded=false;
            using var sourceDb=Open();
            using var sourceCommand=sourceDb.CreateCommand();
            sourceCommand.CommandText="SELECT path FROM semantic_documents WHERE profile=$profile UNION SELECT path FROM semantic_pending_input WHERE profile=$profile";
            sourceCommand.Parameters.AddWithValue("$profile",profile);
            var sources=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using(var rows=sourceCommand.ExecuteReader())while(rows.Read())sources.Add(rows.GetString(0));
            var candidates=index.SemanticMoves(token).Where(m=>sources.Contains(m.OldPath)).ToList();
            var unique=candidates.GroupBy(m=>m.NewPath,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()==1).Select(g=>g.Single());
            foreach(var move in unique)
            {
                token.ThrowIfCancellationRequested();
                if(live.ContainsKey(move.OldPath)||!live.TryGetValue(move.NewPath,out var doc)){skipped++;continue;}
                int reused=TryRelocate(index,move,doc,profile,dimension,token,out var retry);
                retryNeeded|=retry;
                if(reused==0)
                {
                    reused=TryRelocatePending(index,move,doc,profile,dimension,token,out var pendingRetry);
                    retryNeeded|=pendingRetry;
                    if(reused>0){pendingDocuments++;pendingChunks+=reused;}
                }
                if(reused>0){moved++;chunks+=reused;}else skipped++;
            }
            // Catalog may advance while checking a move. Retry next time in that case.
            if(!retryNeeded&&index.MoveGeneration()==generation&&index.MoveAccessIdentity==access&&SearchGeneration()==semantic)
                lastMoveCheck=key;
            else lastMoveCheck=null;
            return new(moved,chunks,skipped,false){PendingDocuments=pendingDocuments,PendingChunks=pendingChunks};
        }
        finally{moveGate.Release();}
    }
    int TryRelocate(IndexStore index,SemanticMove move,IndexedDocument doc,string profile,int dimension,CancellationToken token,out bool retry)
    {
        retry=false;
        using var db=Open();using var tx=db.BeginTransaction();
        SqliteCommand Command(string sql)
        {
            var c=db.CreateCommand();c.Transaction=tx;c.CommandText=sql;
            c.Parameters.AddWithValue("$old",move.OldPath);c.Parameters.AddWithValue("$new",doc.Path);
            c.Parameters.AddWithValue("$profile",profile);return c;
        }
        string inputTitle;
        using(var c=Command("SELECT coalesce(i.input_title,d.title) FROM semantic_documents d LEFT JOIN semantic_document_input i ON i.path=d.path WHERE d.path=$old AND d.profile=$profile"))
        {if(c.ExecuteScalar() is not string title)return 0;inputTitle=title;}
        using(var c=Command("SELECT 1 FROM semantic_documents WHERE path=$new"))if(c.ExecuteScalar() is not null)return 0;
        if(doc.Characters>ContentReader.MaxTextChars)return 0;
        if(!index.IsMoveCurrent(move,doc)){retry=true;return 0;}
        var body=index.DocumentBodySnapshot(doc);if(body is null){retry=true;return 0;}
        if(body.Length>ContentReader.MaxTextChars)return 0;
        var expected=SemanticMath.Chunks(body);if(expected.Count==0)return 0;
        int ordinal=0;
        using(var c=Command("SELECT ordinal,text,vector FROM semantic_chunks WHERE path=$old ORDER BY ordinal"))
        using(var r=c.ExecuteReader())
        {
            while(r.Read())
            {
                token.ThrowIfCancellationRequested();
                if(ordinal>=expected.Count||r.GetInt32(0)!=ordinal||!string.Equals(r.GetString(1),expected[ordinal],StringComparison.Ordinal))return 0;
                var bytes=(byte[])r.GetValue(2);if(bytes.Length!=(long)dimension*sizeof(float))return 0;
                var vector=new float[dimension];Buffer.BlockCopy(bytes,0,vector,0,bytes.Length);
                try{_ = SemanticMath.Normalize(vector,dimension);}catch(ArgumentException){return 0;}
                ordinal++;
            }
        }
        if(ordinal!=expected.Count)return 0;
        if(!index.IsMoveCurrent(move,doc)){retry=true;return 0;}
        token.ThrowIfCancellationRequested();
        using(var c=Command("INSERT INTO semantic_documents(path,title,root,signature,profile) VALUES($new,$title,$root,$signature,$profile)"))
        {
            c.Parameters.AddWithValue("$title",doc.Title);c.Parameters.AddWithValue("$root",doc.Root);c.Parameters.AddWithValue("$signature",Signature(doc));c.ExecuteNonQuery();
        }
        using(var c=Command("INSERT INTO semantic_document_input(path,input_title) VALUES($new,$title)"))
        {c.Parameters.AddWithValue("$title",inputTitle);c.ExecuteNonQuery();}
        using(var c=Command("INSERT INTO semantic_chunks(path,ordinal,text,vector) SELECT $new,ordinal,text,vector FROM semantic_chunks WHERE path=$old"))c.ExecuteNonQuery();
        // Blob copy is byte-for-byte; no conversion, renormalization or inference.
        using(var c=Command("DELETE FROM semantic_documents WHERE path=$old"))c.ExecuteNonQuery();
        token.ThrowIfCancellationRequested();
        if(!index.IsMoveCurrent(move,doc)){retry=true;return 0;} // Dispose rolls back both ownership changes.
        tx.Commit();return ordinal;
    }
}
