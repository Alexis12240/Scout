using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    sealed class SemanticViewRefresh(SearchCoordinator.SearchSession session,SavedSemanticQuery query,SemanticStore vectors,
        string engine,string input,string mode,int root,long version,string? legacyPath,string? legacyProfile)
    {
        public readonly SearchCoordinator.SearchSession Session=session;
        public readonly SavedSemanticQuery Query=query;
        public readonly SemanticStore Vectors=vectors;
        public readonly string Engine=engine,Input=input,Mode=mode;
        public readonly int Root=root;
        public readonly string? LegacyPath=legacyPath,LegacyProfile=legacyProfile;
        public long Version=version;
        public bool SemanticOnly;
        public Action<IReadOnlyList<Hit>>? Publish;
    }
    SemanticViewRefresh? semanticViewRefresh;
    long mediaRepairVersion=>store.MediaRelocationVersion;
    long semanticRefreshNotifiedVersion;
    readonly MaintenancePollPolicy semanticRefreshPoll=new();
    bool SemanticRefreshMatches(SemanticViewRefresh view)
    {
        if(!view.Session.IsCurrent||view.Engine!=ConfiguredEngineOptions.Key||view.Input!=QueryBox.Text.Trim()
            ||view.Mode!=mode||view.Root!=RootFilter.SelectedIndex
            ||!string.Equals(view.Query.Request.Root,RootFilter.SelectedIndex>0?RootFilter.SelectedItem as string:null,StringComparison.OrdinalIgnoreCase)||!settings.SemanticEnabled||!settings.Media.NativeMultimodalEnabled)return false;
        var tools=FindMediaTools();return tools is not null&&NativeMediaProfile(view.Query.Profile,settings.Media,tools)==view.Query.MediaProfile;
    }
    void RegisterSemanticViewRefresh(SearchCoordinator.SearchSession session,bool semanticOnly,Action<IReadOnlyList<Hit>> publish)
    {
        if(semanticViewRefresh is not {} view||!ReferenceEquals(view.Session,session)||!session.IsCurrent)return;
        view.SemanticOnly=semanticOnly;view.Publish=publish;
    }
    async Task<List<SemanticHit>> ReadSavedSemanticHits(SemanticViewRefresh view,CancellationToken token)
    {
        if(!SemanticRefreshMatches(view))throw new OperationCanceledException("La consulta guardada ya no coincide.",token);
        // Counted so idle release never clears the resident snapshots under this read.
        backgroundSearchReads++;
        try
        {
            SemanticStore? legacy=null;
            if(view.LegacyPath is {} path&&File.Exists(path))legacy=await LegacySearchStoreAsync(path,token);
            var media=await Task.Run(()=>new MultimodalStore(NativeMediaStorePath,coordinatorHealth),token);
            return (await view.Query.SearchAsync(store,view.Vectors,media,InSemanticScope,token,legacy,view.LegacyProfile)).ToList();
        }
        finally{backgroundSearchReads--;backgroundSearchLastUse=DateTime.UtcNow;}
    }
    async Task RefreshSemanticViewAfterRepair(CancellationToken scopeToken)
    {
        var view=semanticViewRefresh;
        if(view is null||view.Publish is null||view.Version>=mediaRepairVersion||!semanticResultsVisible||!IsVisible||compact
            ||internalPageOpen||webVisible||previewOpen||actionPanelOpen||queryBusy||resultRefresh.ForegroundSearches>0||searchTimer.IsEnabled
            ||catalogConfigurationChanging||exiting||!SemanticRefreshMatches(view))return;
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(view.Session.Token,scopeToken);
        try
        {
            await semanticRefreshPoll.RunAsync(async ct=>
            {
                long observed=mediaRepairVersion;
                var result=await searchCoordinator.RefreshDocumentsAsync(view.Session,view.Query.Request,new WindowSearchSources(this,view.Session,view),view.SemanticOnly,ct);
                ct.ThrowIfCancellationRequested();
                if(result is null||!ReferenceEquals(view,semanticViewRefresh)||!SemanticRefreshMatches(view)||!semanticResultsVisible)return false;
                var personalized=await ApplyQueryAffinityAsync(view.Query.Request.Query,result.Documents,ct);
                if(!view.Session.TryPublish(SearchPublicationStage.Complete,()=>view.Publish(personalized)))return false;
                view.Version=observed;return true;
            },lifetime.Token);
        }
        catch(OperationCanceledException)when(!view.Session.IsCurrent||scopeToken.IsCancellationRequested||exiting||catalogConfigurationChanging){}
        catch(Exception){ /* Source health and the refresh poll retain the fault and retry floor. Keep the existing view. */ }
    }
}
