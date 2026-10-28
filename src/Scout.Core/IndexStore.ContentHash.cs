using Microsoft.Data.Sqlite;
namespace Scout.Core;

public sealed partial class IndexStore
{
    /// <summary>One bounded hash quantum. CatalogCoordinator owns the access scope
    /// and cancels/drains this work before applying another folder configuration.</summary>
    public async Task<FileHashProgress?> ContinueContentHashAsync(CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();if(readOnly)return null;
        string database=ContentIdentity.CheckpointDatabase(new SqliteConnectionStringBuilder(connectionString).DataSource);
        if(!File.Exists(database))return null;
        var graph=new DurableWorkGraph(WorkGraphPath);
        using var turn=await DomainWorkTurn.EnterAsync(graph,WorkDispatchRoute.Maintenance,
            "content-hash/"+WorkGraphPath,"hash.continue",token,BackendWorkKind.Extraction).ConfigureAwait(false);
        PendingFileHash? publication=null;
        var result=await Task.Run<FileHashProgress?>(()=>
        {
            var checkpoints=new ResumableFileHashStore(database);var pending=checkpoints.NextPending();
            if(pending is null)return null;
            try
            {
                token.ThrowIfCancellationRequested();
                if(!CanAccessPath(pending.Path)){checkpoints.Defer(pending);return new("access_denied",0,0,0);}
                var progress=ContentIdentity.Continue(pending.Path,pending.Scope,checkpoints,token);
                if(progress.State is not ("partial" or "complete"))checkpoints.Defer(pending);
                if(progress.State=="complete"&&pending.Scope=="local-user")
                    publication=pending;
                // A finished raw hash is reused on the next proof preparation. It
                // must never retroactively certify outputs from an older revision.
                return progress;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException)
            {checkpoints.Defer(pending);return new("unavailable",0,0,0);}
        },token).ConfigureAwait(false);
        if(publication is not null)
        {
            token.ThrowIfCancellationRequested();
            // Metadata/revision CAS is the existing catalog publication boundary.
            // A changed native token refuses publication with zero new body reads.
            var verified=await VerifyContentAsync(publication.Path,publication.Scope,long.MaxValue,token,true).ConfigureAwait(false);
            await Task.Run(()=>
            {
                var checkpoints=new ResumableFileHashStore(database);
                if(verified.State=="verified"&&result?.Sha256 is {} hash)
                    checkpoints.ConfirmPublished(publication,hash);
                else checkpoints.Defer(publication);
            },token).ConfigureAwait(false);
        }
        return result;
    }
}
