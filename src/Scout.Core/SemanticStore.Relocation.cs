using Microsoft.Data.Sqlite;

namespace Scout.Core;

public sealed record SemanticRelocationReport(int MovedDocuments,int ReusedChunks,int SkippedDocuments,bool Cached)
{
    public int PendingDocuments {get;init;}
    public int PendingChunks {get;init;}
    public int Pages {get;init;}
    public int ExaminedCandidates {get;init;}
    public int MaxPageSize {get;init;}
    public double Milliseconds {get;init;}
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
    public SemanticRelocationReport? LastRelocation {get;private set;}
    public SemanticRelocationReport RelocateExactMoves(IndexStore index,string profile,int dimension,CancellationToken token=default)
        =>RelocatePagedAsync(index,profile,dimension,null,token,false).GetAwaiter().GetResult();
    public async Task<SemanticRelocationReport> RelocateExactMovesAsync(IndexStore index,string profile,int dimension,DurableWorkGraph? graph=null,CancellationToken token=default)
        =>await RelocatePagedAsync(index,profile,dimension,graph,token,true).ConfigureAwait(false);
    async Task<SemanticRelocationReport> RelocatePagedAsync(IndexStore index,string profile,int dimension,DurableWorkGraph? graph,CancellationToken token,bool admit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dimension);
        await moveGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var watch=System.Diagnostics.Stopwatch.StartNew();var generation=index.MoveGeneration();var access=index.MoveAccessIdentity;var semantic=SearchGeneration();
            var key=(generation.Identity,generation.Revision,semantic.Identity,semantic.Revision,profile,dimension,access);
            if(lastMoveCheck==key)return LastRelocation=new(0,0,0,true){Milliseconds=watch.Elapsed.TotalMilliseconds};
            if(!await Task.Run(()=>index.HasMissingCatalogLocations(),token).ConfigureAwait(false))
            {
                if(index.MoveGeneration()==generation&&index.MoveAccessIdentity==access&&SearchGeneration()==semantic)lastMoveCheck=key;
                return LastRelocation=new(0,0,0,false){Milliseconds=watch.Elapsed.TotalMilliseconds};
            }
            if(admit)graph??=index.WorkGraph;string source="text-relocation/"+Guid.NewGuid().ToString("N"),after="";
            int moved=0,chunks=0,skipped=0,pendingDocuments=0,pendingChunks=0,pages=0,examined=0,maxPage=0;bool retryNeeded=false;
            while(true)
            {
                token.ThrowIfCancellationRequested();
                using var turn=admit?await DomainWorkTurn.EnterAsync(graph!,WorkDispatchRoute.Catalog,source,"text.relocate",token,BackendWorkKind.Discovery).ConfigureAwait(false):null;
                var page=await Task.Run(()=>ReadMovePage(index,profile,after,token),token).ConfigureAwait(false);if(page.Count==0)break;
                pages++;examined+=page.Count;maxPage=Math.Max(maxPage,page.Count);
                await Task.Run(()=>
                {
                    var live=index.CatalogMetadataForPaths(page.Select(p=>p.NewPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),true,token).ToDictionary(d=>d.Path,StringComparer.OrdinalIgnoreCase);
                    foreach(var move in page)
                    {
                        token.ThrowIfCancellationRequested();
                        if(index.CatalogPathExists(move.OldPath)||!live.TryGetValue(move.NewPath,out var doc)){skipped++;retryNeeded=true;continue;}
                        int reused=TryRelocate(index,move,doc,profile,dimension,token,out var retry);retryNeeded|=retry;
                        if(reused==0){reused=TryRelocatePending(index,move,doc,profile,dimension,token,out var pendingRetry);retryNeeded|=pendingRetry;if(reused>0){pendingDocuments++;pendingChunks+=reused;}}
                        if(reused>0){moved++;chunks+=reused;}else skipped++;
                    }
                },token).ConfigureAwait(false);
                after=page[^1].OldPath;
            }
            if(!retryNeeded&&index.MoveGeneration()==generation&&index.MoveAccessIdentity==access&&SearchGeneration()==semantic)lastMoveCheck=key;else lastMoveCheck=null;
            return LastRelocation=new(moved,chunks,skipped,false){PendingDocuments=pendingDocuments,PendingChunks=pendingChunks,Pages=pages,ExaminedCandidates=examined,MaxPageSize=maxPage,Milliseconds=watch.Elapsed.TotalMilliseconds};
        }
        catch(SqliteException)when(token.IsCancellationRequested){throw new OperationCanceledException(token);}
        finally{moveGate.Release();}
    }
    IReadOnlyList<SemanticMove> ReadMovePage(IndexStore index,string profile,string after,CancellationToken token)
    {
        using var db=Open();using var attachment=new CatalogAttachment(db,index.DatabasePath);using var c=db.CreateCommand();
        // Competing histories count only when this profile has derived input there,
        // just as in the original policy. Empty histories from earlier renames must
        // not prevent a subsequent unambiguous move of the surviving source.
        c.CommandText="""
            SELECT old.path,now.path,old.file_id,old.revision_id FROM source_catalog.catalog_location old
            JOIN source_catalog.catalog_instance i ON i.id=old.file_id AND i.provider='win32_file_id'
            JOIN source_catalog.catalog_location now INDEXED BY catalog_location_moves ON now.file_id=old.file_id AND now.revision_id=old.revision_id AND now.availability='available'
            WHERE old.availability='missing' AND old.path COLLATE NOCASE>$after COLLATE NOCASE AND old.path<>now.path COLLATE NOCASE
              AND (EXISTS(SELECT 1 FROM semantic_documents d WHERE d.path=old.path AND d.profile=$profile)
                OR EXISTS(SELECT 1 FROM semantic_pending_input p WHERE p.path=old.path AND p.profile=$profile))
              AND NOT EXISTS(SELECT 1 FROM source_catalog.catalog_location alternate INDEXED BY catalog_location_moves WHERE alternate.file_id=old.file_id AND alternate.revision_id=old.revision_id AND alternate.availability='available' AND alternate.path<>now.path COLLATE NOCASE)
              AND NOT EXISTS(SELECT 1 FROM source_catalog.catalog_location competing INDEXED BY catalog_location_moves WHERE competing.file_id=old.file_id AND competing.revision_id=old.revision_id AND competing.availability='missing' AND competing.path<>old.path COLLATE NOCASE
                AND (EXISTS(SELECT 1 FROM semantic_documents d WHERE d.path=competing.path AND d.profile=$profile)
                  OR EXISTS(SELECT 1 FROM semantic_pending_input p WHERE p.path=competing.path AND p.profile=$profile)))
            ORDER BY old.path COLLATE NOCASE LIMIT 128
            """;
        c.Parameters.AddWithValue("$after",after);c.Parameters.AddWithValue("$profile",profile);using var cancel=token.Register(c.Cancel);using var rows=c.ExecuteReader();var result=new List<SemanticMove>();while(rows.Read()){token.ThrowIfCancellationRequested();result.Add(new(rows.GetString(0),rows.GetString(1),rows.GetString(2),rows.GetString(3)));}return result;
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
        var expected=SemanticDocumentProcessor.SelectChunks(doc.Path,profile,body);if(expected.Count==0)return 0;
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
