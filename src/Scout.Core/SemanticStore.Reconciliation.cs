using Microsoft.Data.Sqlite;
using System.Text.Json;
namespace Scout.Core;

public sealed record SemanticReconciliationReport(long Examined,int PublishedRemoved,int PendingRevisionsRemoved,int RetainedMoves,int Pages,int MaxPageSize,bool Cached,double Milliseconds)
{public bool Incremental {get;init;} public int DeferredPages {get;init;}}
public sealed record SemanticReconciliationPage(bool Pending,int Candidates);
public sealed partial class SemanticStore
{
    readonly SemaphoreSlim reconcileGate=new(1);
    (string Catalog,string Identity,long Revision,string SemanticIdentity,long SemanticRevision)? lastReconcileCheck;
    public SemanticReconciliationReport? LastReconciliation {get;private set;}
    sealed record ReconcileRow(string Path,string Signature,string? Profile);
    const string PotentialMove="""
        EXISTS(SELECT 1 FROM source_catalog.catalog_location old
          JOIN source_catalog.catalog_instance i ON i.id=old.file_id AND i.provider='win32_file_id'
          JOIN source_catalog.catalog_location now INDEXED BY catalog_location_moves ON now.file_id=old.file_id AND now.revision_id=old.revision_id AND now.availability='available'
          JOIN source_catalog.files target ON target.path=now.path
          WHERE old.path=$p AND old.availability='missing' AND old.path<>now.path COLLATE NOCASE)
        """;
    sealed class CatalogAttachment:IDisposable
    {
        readonly SqliteConnection db;
        internal CatalogAttachment(SqliteConnection db,string path)
        {
            this.db=db;using var c=db.CreateCommand();c.CommandText="PRAGMA database_list";bool attached=false;
            using(var r=c.ExecuteReader())while(r.Read())attached|=r.GetString(1)=="source_catalog";
            if(attached){c.CommandText="DETACH DATABASE source_catalog";c.ExecuteNonQuery();}
            c.CommandText="ATTACH DATABASE $source AS source_catalog";c.Parameters.AddWithValue("$source",path);c.ExecuteNonQuery();
        }
        public void Dispose()
        {try{using var c=db.CreateCommand();c.CommandText="DETACH DATABASE source_catalog";c.ExecuteNonQuery();}catch{SqliteConnection.ClearPool(db);throw;}}
    }
    (string Identity,long Revision) MaintenanceGeneration()
    {using var db=Open();return MetadataChangeLog.Generation(db,"semantic_maintenance_generation");}
    (string Catalog,string Identity,long Revision,string SemanticIdentity,long SemanticRevision)? LoadPersistedReconcileCheckpoint()
    {
        try
        {
            using var db=Open();using var c=db.CreateCommand();
            c.CommandText="SELECT catalog_path,catalog_identity,catalog_revision,semantic_identity,semantic_revision FROM semantic_reconcile_checkpoint WHERE singleton=1";
            using var r=c.ExecuteReader();
            if(r.Read())return (r.GetString(0),r.GetString(1),r.GetInt64(2),r.GetString(3),r.GetInt64(4));
        }
        catch(SqliteException){}
        return null;
    }
    void SavePersistedReconcileCheckpoint((string Catalog,string Identity,long Revision,string SemanticIdentity,long SemanticRevision) key)
    {
        if(readOnly)return;
        try
        {
            using var db=Open();using var c=db.CreateCommand();
            c.CommandText="""
                CREATE TABLE IF NOT EXISTS semantic_reconcile_checkpoint(
                    singleton INTEGER PRIMARY KEY CHECK(singleton=1),
                    catalog_path TEXT NOT NULL,
                    catalog_identity TEXT NOT NULL,
                    catalog_revision INTEGER NOT NULL,
                    semantic_identity TEXT NOT NULL,
                    semantic_revision INTEGER NOT NULL
                );
                INSERT INTO semantic_reconcile_checkpoint(singleton,catalog_path,catalog_identity,catalog_revision,semantic_identity,semantic_revision)
                VALUES(1,$cat,$cid,$crev,$sid,$srev)
                ON CONFLICT(singleton) DO UPDATE SET
                    catalog_path=excluded.catalog_path,
                    catalog_identity=excluded.catalog_identity,
                    catalog_revision=excluded.catalog_revision,
                    semantic_identity=excluded.semantic_identity,
                    semantic_revision=excluded.semantic_revision;
                """;
            c.Parameters.AddWithValue("$cat",key.Catalog);
            c.Parameters.AddWithValue("$cid",key.Identity);
            c.Parameters.AddWithValue("$crev",key.Revision);
            c.Parameters.AddWithValue("$sid",key.SemanticIdentity);
            c.Parameters.AddWithValue("$srev",key.SemanticRevision);
            c.ExecuteNonQuery();
        }
        catch(SqliteException){}
    }
    public async Task<SemanticReconciliationReport> ReconcileAsync(IndexStore index,DurableWorkGraph? graph=null,CancellationToken token=default,IProgress<SemanticReconciliationPage>? progress=null)
    {
        ArgumentNullException.ThrowIfNull(index);await reconcileGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var watch=System.Diagnostics.Stopwatch.StartNew();var generation=index.MetadataGeneration();var semantic=MaintenanceGeneration();
            var key=(index.DatabasePath,generation.Identity,generation.Revision,semantic.Identity,semantic.Revision);
            lastReconcileCheck??=LoadPersistedReconcileCheckpoint();
            if(generation.Revision>=0&&lastReconcileCheck==key)return LastReconciliation=new(0,0,0,0,0,0,true,watch.Elapsed.TotalMilliseconds);
            List<string[]>? deltas=null;
            if(lastReconcileCheck is {} previous&&previous.Catalog==index.DatabasePath&&previous.Identity==generation.Identity&&previous.SemanticIdentity==semantic.Identity)
            {
                var changed=index.MetadataChanges(generation.Identity,previous.Revision,generation.Revision);IReadOnlyList<string>? written;
                using(var db=Open())written=MetadataChangeLog.Paths(db,"semantic_maintenance_generation","semantic_maintenance_changes",semantic.Identity,previous.SemanticRevision,semantic.Revision);
                if(changed is not null&&written is not null)
                {var paths=changed.Concat(written).Distinct(StringComparer.OrdinalIgnoreCase).Take(513).ToArray();if(paths.Length<=512)deltas=paths.Chunk(128).ToList();}
            }
            graph??=index.WorkGraph;string source="text-reconciliation/"+Guid.NewGuid().ToString("N");
            long examined=0;int removed=0,pending=0,retained=0,pages=0,maxPage=0,deferred=0;
            for(int phase=0;phase<2;phase++)
            {
                using(var probe=Open())using(var command=probe.CreateCommand())
                {command.CommandText=phase==0?"SELECT 1 FROM semantic_documents LIMIT 1":"SELECT 1 FROM semantic_pending LIMIT 1";if(command.ExecuteScalar() is null)continue;}
                string after="",afterSignature="";int deltaPage=0;
                while(true)
                {
                    token.ThrowIfCancellationRequested();if(deltas is not null&&deltaPage>=deltas.Count)break;
                    using var turn=await DomainWorkTurn.EnterAsync(graph,WorkDispatchRoute.Maintenance,source,"text.reconcile",token,BackendWorkKind.Discovery).ConfigureAwait(false);
                    (string Identity,long Revision) pageGeneration=default;
                    var batch=await Task.Run(()=>
                    {
                        using var db=Open();using var attachment=deltas is null?new CatalogAttachment(db,index.DatabasePath):null;
                        if(deltas is null)db.CreateFunction<string,string,string,long,long,int,int,int>("scout_signature_matches",(saved,title,root,stamp,bytes,version,epoch)=>saved==Signature(new("",title,root,stamp,bytes,ContentVersion:version,RevisionEpoch:epoch))?1:0,isDeterministic:true);
                        using var pageTransaction=db.BeginTransaction(deferred:true);
                        using var c=db.CreateCommand();c.Transaction=pageTransaction;c.CommandText=phase==0
                            ?"SELECT path,signature,profile FROM semantic_documents WHERE path COLLATE NOCASE>$p COLLATE NOCASE ORDER BY path COLLATE NOCASE LIMIT 128"
                            :"SELECT DISTINCT path,signature,NULL FROM semantic_pending WHERE path COLLATE NOCASE>$p COLLATE NOCASE OR (path=$p COLLATE NOCASE AND signature>$s COLLATE BINARY) ORDER BY path COLLATE NOCASE,signature COLLATE BINARY LIMIT 128";
                        if(deltas is null)c.CommandText=phase==0
                            ?"SELECT d.path,d.signature,d.profile FROM semantic_documents d WHERE d.path COLLATE NOCASE>$p COLLATE NOCASE AND NOT EXISTS(SELECT 1 FROM source_catalog.files f WHERE f.path=d.path) ORDER BY d.path COLLATE NOCASE LIMIT 128"
                            :"SELECT p.path,p.signature,NULL FROM semantic_pending p WHERE (p.path COLLATE NOCASE,p.signature COLLATE BINARY)>($p COLLATE NOCASE,$s COLLATE BINARY) GROUP BY p.path COLLATE NOCASE,p.signature COLLATE BINARY HAVING NOT EXISTS(SELECT 1 FROM source_catalog.files f WHERE f.path=p.path AND (f.name IS NULL OR f.root IS NULL OR scout_signature_matches(p.signature,f.name,f.root,f.stamp,f.bytes,f.body_version,f.content_epoch)=1)) ORDER BY p.path COLLATE NOCASE,p.signature COLLATE BINARY LIMIT 128";
                        if(deltas is not null)c.CommandText=phase==0
                            ?"SELECT path,signature,profile FROM semantic_documents WHERE path IN (SELECT value FROM json_each($paths)) ORDER BY path COLLATE NOCASE LIMIT 128"
                            :"SELECT DISTINCT path,signature,NULL FROM semantic_pending WHERE path IN (SELECT value FROM json_each($paths)) AND (path COLLATE NOCASE>$p COLLATE NOCASE OR (path=$p COLLATE NOCASE AND signature>$s COLLATE BINARY)) ORDER BY path COLLATE NOCASE,signature COLLATE BINARY LIMIT 128";
                        if(deltas is not null)c.Parameters.AddWithValue("$paths",JsonSerializer.Serialize(deltas[deltaPage]));
                        c.Parameters.AddWithValue("$p",after);c.Parameters.AddWithValue("$s",afterSignature);var rows=new List<ReconcileRow>();
                        using var cancel=token.Register(c.Cancel);using(var read=c.ExecuteReader())while(read.Read()){token.ThrowIfCancellationRequested();rows.Add(new(read.GetString(0),read.GetString(1),read.IsDBNull(2)?null:read.GetString(2)));}
                        c.CommandText="SELECT identity,revision FROM semantic_maintenance_generation WHERE singleton=1";using(var version=c.ExecuteReader()){version.Read();pageGeneration=(version.GetString(0),version.GetInt64(1));}return rows;
                    },token).ConfigureAwait(false);
                    if(batch.Count==0){if(deltas is null)break;deltaPage++;after="";afterSignature="";continue;}int removedPage=0,pendingPage=0,retainedPage=0;bool deferredPage=false;
                    progress?.Report(new(phase==1,batch.Count));
                    try{await Task.Run(()=>
                    {
                        using var db=Open();using var attachment=new CatalogAttachment(db,index.DatabasePath);
                        // Only this sidecar is written. The attached catalogue supplies
                        // one short read snapshot; it is never mutated by reconciliation.
                        using var tx=db.BeginTransaction(deferred:true);using var c=db.CreateCommand();c.Transaction=tx;
                        // Anchor the sidecar snapshot before reading the catalogue.
                        // A replacement publication cannot be deleted using an old page,
                        // even if its path/profile/signature happen to be identical.
                        c.CommandText="SELECT identity,revision FROM semantic_maintenance_generation WHERE singleton=1";
                        using(var version=c.ExecuteReader()){version.Read();if(version.GetString(0)!=pageGeneration.Identity||version.GetInt64(1)!=pageGeneration.Revision){deferredPage=true;return;}}
                        c.CommandText="SELECT path,name,root,stamp,bytes,body_chars,body_version,content_epoch FROM source_catalog.files WHERE path IN (SELECT value FROM json_each($paths))";
                        c.Parameters.AddWithValue("$paths",JsonSerializer.Serialize(batch.Select(r=>r.Path).Distinct(StringComparer.OrdinalIgnoreCase)));
                        var live=new Dictionary<string,IndexedDocument>(StringComparer.OrdinalIgnoreCase);
                        using(var cancel=token.Register(c.Cancel))using(var read=c.ExecuteReader())while(read.Read()){token.ThrowIfCancellationRequested();var d=new IndexedDocument(read.GetString(0),read.GetString(1),read.GetString(2),read.GetInt64(3),read.GetInt64(4),read.GetInt32(5),read.GetInt32(6),read.GetInt32(7));live.Add(d.Path,d);}
                        foreach(var row in batch)
                        {
                            token.ThrowIfCancellationRequested();bool present=live.TryGetValue(row.Path,out var doc);
                            if(present&&(phase==0||row.Signature==Signature(doc!)))continue;
                            c.Parameters.Clear();c.Parameters.AddWithValue("$p",row.Path);c.Parameters.AddWithValue("$s",row.Signature);
                            if(!present)
                            {
                                c.CommandText="SELECT "+PotentialMove;
                                if(Convert.ToInt64(c.ExecuteScalar())!=0){retainedPage++;continue;}
                            }
                            if(phase==0)
                            {
                                c.CommandText="DELETE FROM semantic_documents WHERE path=$p AND signature=$s AND profile=$f AND NOT EXISTS(SELECT 1 FROM source_catalog.files WHERE path=$p COLLATE NOCASE) AND NOT "+PotentialMove;c.Parameters.AddWithValue("$f",row.Profile!);removedPage+=c.ExecuteNonQuery();
                            }
                            else
                            {
                                c.CommandText="DELETE FROM semantic_pending WHERE path=$p AND signature=$s";if(c.ExecuteNonQuery()>0)pendingPage++;
                            }
                        }
                        token.ThrowIfCancellationRequested();tx.Commit();
                    },token).ConfigureAwait(false);}
                    catch(SqliteException error)when(error.SqliteExtendedErrorCode==517&&!token.IsCancellationRequested)
                    {deferredPage=true;removedPage=0;pendingPage=0;retainedPage=0;}
                    if(deferredPage)deferred++;
                    examined+=batch.Count;removed+=removedPage;pending+=pendingPage;retained+=retainedPage;pages++;maxPage=Math.Max(maxPage,batch.Count);
                    after=batch[^1].Path;afterSignature=batch[^1].Signature;
                    if(deltas is not null&&(phase==0||batch.Count<128)){deltaPage++;after="";afterSignature="";}
                }
            }
            if(generation.Revision>=0&&deferred==0){lastReconcileCheck=key;SavePersistedReconcileCheckpoint(key);}else lastReconcileCheck=null;
            return LastReconciliation=new(examined,removed,pending,retained,pages,maxPage,false,watch.Elapsed.TotalMilliseconds){Incremental=deltas is not null,DeferredPages=deferred};
        }
        catch(SqliteException)when(token.IsCancellationRequested){throw new OperationCanceledException(token);}
        finally{reconcileGate.Release();}
    }
}
