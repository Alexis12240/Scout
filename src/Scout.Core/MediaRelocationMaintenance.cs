using Microsoft.Data.Sqlite;
namespace Scout.Core;

public sealed record MediaRelocationProgress(long Examined,long Relocated,long HashBytes,long Deferred,long Sweeps);

/// <summary>Externally ticked, model-independent repair. One source per turn and
/// at most one 16 MiB resumable hash quantum; queries never call this service.
/// Cursor is advisory: replay after cancellation/restart is safe at each store's
/// existing proof/revision transaction. No permit or timer survives a call.</summary>
public sealed class MediaRelocationMaintenance(IndexStore index,string mediaDatabase,TimeProvider? timeProvider=null)
{
    readonly SemaphoreSlim gate=new(1,1);
    readonly TimeProvider clock=timeProvider??TimeProvider.System;
    readonly DurableWorkGraph graph=new(index.WorkGraphPath);
    string after="",access=""; (string Identity,long Revision) generation;
    DateTimeOffset retryAt;
    long examined,relocated,hashBytes,deferred,sweeps;
    public MediaRelocationProgress Snapshot=>new(Interlocked.Read(ref examined),Interlocked.Read(ref relocated),Interlocked.Read(ref hashBytes),Interlocked.Read(ref deferred),Interlocked.Read(ref sweeps));
    public async Task<bool> ContinueAsync(CancellationToken token=default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(async()=>
            {
                using var turn=await DomainWorkTurn.EnterAsync(graph,WorkDispatchRoute.Maintenance,"media-relocation","repair",token,BackendWorkKind.Discovery).ConfigureAwait(false);
                var observed=index.MoveGeneration();string scope=index.MoveAccessIdentity;
                // Finish the current bounded traversal despite unrelated catalogue
                // writes. A changed generation restarts at its next boundary,
                // so a busy extractor cannot starve every path after the first.
                if(observed.Identity!=generation.Identity||scope!=access){after="";retryAt=default;generation=observed;access=scope;}
                else if(after.Length==0&&observed!=generation){retryAt=default;generation=observed;}
                if(clock.GetUtcNow()<retryAt)return false;
                var page=index.MediaRelocationPage(after,1,token);
                if(page.Count==0){after="";retryAt=observed==generation?clock.GetUtcNow().AddSeconds(60):default;Interlocked.Increment(ref sweeps);return false;}
                var doc=page[0];var moves=index.MediaMovesForCandidates(page,token);
                string mediaDir=Path.GetDirectoryName(Path.GetFullPath(mediaDatabase))!;
                string transcripts=ScoutStoragePaths.IsConsolidatedMediaPath(mediaDatabase)?Path.GetFullPath(mediaDatabase):Path.Combine(mediaDir,ScoutStoragePaths.LegacyTranscriptsFileName);
                var databases=new[]{index.PdfTextPath,mediaDatabase,transcripts}.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var checkpoints=moves.SelectMany(move=>databases.Where(db=>HasProof(db,move.OldPath,doc,token)))
                    .Select(ContentIdentity.CheckpointDatabase).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                foreach(string checkpoint in checkpoints)
                {
                    token.ThrowIfCancellationRequested();
                    FileHashProgress progress;
                    try{progress=ContentIdentity.Continue(doc.Path,"derived-media-proof-v1",new ResumableFileHashStore(checkpoint),token);}
                    catch(Exception error)when(error is IOException or UnauthorizedAccessException){break;}
                    Interlocked.Add(ref hashBytes,progress.BytesRead);
                    // A single physical quantum per call, even with separate sidecar directories.
                    if(progress.State=="partial"||progress.State=="complete"&&progress.BytesRead>0&&checkpoint!=checkpoints[^1])
                    {Interlocked.Increment(ref deferred);return true;}
                    if(progress.State!="complete")break;
                }
                // No original content reads here: reuse only checkpoints whose
                // native revision still matches. Missing proof is never adopted.
                int changed=DerivedMediaRelocation.RelocateBounded(index,mediaDatabase,page,token,true);
                token.ThrowIfCancellationRequested();after=doc.Path;
                Interlocked.Increment(ref examined);Interlocked.Add(ref relocated,changed);
                return true;
            },token).ConfigureAwait(false);
        }
        finally{gate.Release();}
    }
    static bool HasProof(string database,string old,IndexedDocument doc,CancellationToken token)
    {
        if(!File.Exists(database))return false;
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());db.Open();
        using var c=db.CreateCommand();using var cancelled=token.Register(c.Cancel);
        c.CommandText="SELECT 1 FROM sqlite_master WHERE type='table' AND name='derived_source_proof'";if(c.ExecuteScalar() is null)return false;
        c.CommandText="SELECT 1 FROM derived_source_proof WHERE path=$old AND stamp=$stamp AND bytes=$bytes LIMIT 1";
        c.Parameters.AddWithValue("$old",old);c.Parameters.AddWithValue("$stamp",doc.Stamp);c.Parameters.AddWithValue("$bytes",doc.Bytes);
        return c.ExecuteScalar() is not null;
    }
}
