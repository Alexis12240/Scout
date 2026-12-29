using System;
using System.IO;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    readonly AutomaticWorkPolicy automaticWork=new();
    bool automaticSemanticRequested=>automaticWork.Requested;
    bool automaticSemanticFailed,automaticSemanticRunning;
    UiString automaticSemanticState=UiStrings.AutomaticIndexingWaitingAvailable;
    double? fileProgressPercent;
    int mediaProcessed,mediaPlanned;
    bool mediaProcessing;
    void RequestAutomaticSemantics()
    {
        automaticWork.Request();WakeBackgroundMaintenance();
    }
    void WakeBackgroundMaintenance()=>backgroundMaintenance.WakeAll();
    void RetryAutomaticSemantics()=>automaticWork.Retry(TimeSpan.FromMinutes(30));
    void StopSemanticIndexing()
    {
        settings.SemanticAutomaticPaused=true;settings.Save();
        automaticWork.Stop();semanticCancellation?.Cancel();if(!semanticBusy&&!queryBusy)ReleaseWorker();
        automaticSemanticState=UiStrings.AutomaticIndexingStoppedYou;
    }
    bool HasLocalSemanticModel()
    {
        if(CurrentEngineOptions.Native)
        {
            var paths=NativeSemanticEngineAdapter.ResolveRuntimePaths(CurrentEngineOptions,AppContext.BaseDirectory);
            return File.Exists(paths.ModelPath)&&File.Exists(Path.Combine(Path.GetDirectoryName(paths.RuntimePath)!,"llama.dll"));
        }
        if(!SemanticEngineSession.ReferenceAvailable)return false;
        string cache=Environment.GetEnvironmentVariable("HF_HUB_CACHE")??Path.Combine(
            Environment.GetEnvironmentVariable("HF_HOME")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".cache","huggingface"),"hub");
        string snapshot=Path.Combine(cache,"models--google--embeddinggemma-2","snapshots",SemanticModelContract.Revision);
        return File.Exists(Path.Combine(ScoutSettings.DataDirectory,"semantic-runtime",".venv","Scripts","python.exe"))&&
            File.Exists(Path.Combine(snapshot,"model.safetensors"))&&File.Exists(Path.Combine(snapshot,"config.json"))&&File.Exists(Path.Combine(snapshot,"tokenizer.json"));
    }
    Task RunAutomaticSemantics()=>backendActivities.RunAsync(RunAutomaticSemanticsCore);
    async Task RunAutomaticSemanticsCore()
    {
        if(exiting||catalogConfigurationChanging||ManualInitialization||!indexReady||!settings.SemanticEnabled||paused||settings.SemanticAutomaticPaused||
            automaticSemanticFailed||automaticSemanticRunning||!automaticSemanticRequested||semanticBusy||queryBusy||ForegroundRecentlyActive||systemResume.ShouldDeferBackgroundWork||checkingSemanticProfile||automaticWork.State==AutomaticWorkState.WaitingRetry||EngineRests())return;
        ResourceGovernor.Process.SetPerformanceMode(settings.SemanticMode);
        try
        {
            if(!CurrentEngineOptions.Native&&!SemanticEngineSession.ReferenceAvailable)
            {automaticSemanticState=UiStrings.FP32ProfilePreservedChoose;return;}
            if(!HasLocalSemanticModel()){automaticSemanticState=UiStrings.AutomaticIndexingPendingInstall;return;}
            if(!automaticWork.TryStart(true))return;
            automaticSemanticRunning=true;
            automaticSemanticState=UiStrings.AutomaticIndexingActiveConfirmed;
            await IndexSemantic();
            if(semanticPassFailed)AutomaticPassFailed();
            else
            {
                automaticWork.PassSucceeded();
                if(!settings.SemanticAutomaticPaused)
                {
                    bool allDone=semanticTotal>=0&&semanticDone>=semanticTotal&&mediaProcessed>=mediaPlanned&&semanticErrors==0&&semanticDeferred==0;
                    automaticSemanticState=automaticWork.NextAttempt is {} next&&next>DateTimeOffset.UtcNow
                        ?UiStrings.AutomaticIndexingProgressSaved
                        :automaticSemanticRequested&&!allDone?UiStrings.AutomaticIndexingNextBatch:UiStrings.AutomaticIndexingIdleWaiting;
                }
            }
        }
        catch(Exception ex){semanticError=ex.Message;_=FailureLog.Record(ex,"automatic-indexing");AutomaticPassFailed();}
        finally{if(automaticSemanticRunning)automaticWork.Complete();automaticSemanticRunning=false;}
    }
    // One failed pass (an engine deadline, a busy database) used to switch automatic
    // indexing off until the user resumed it; it now retries on its own with growing
    // waits, and only a failure that keeps repeating stops it for review.
    void AutomaticPassFailed()
    {
        if(automaticWork.PassFailed())automaticSemanticState=UiStrings.AutomaticIndexingRetryAfterError;
        else{automaticSemanticFailed=true;automaticSemanticState=UiStrings.AutomaticIndexingStoppedError;}
    }
    string AutomaticSummary()
    {
        string scopeNote=settings.SemanticScope==SemanticScopes.Documents
            ?UiText.Get(UiStrings.StatusTileScopeDocumentsAll)
            :UiText.Get(UiStrings.StatusTileScopeAll);
        if(!settings.SemanticEnabled)return UiText.Get(UiStrings.AutomaticIndexingDisabledPreferences);
        if(settings.SemanticAutomaticPaused)return UiText.Get(UiStrings.AutomaticIndexingStoppedYou)+" · "+scopeNote;
        var state=automaticSemanticState;
        if(state==UiStrings.AutomaticIndexingNextBatch&&!semanticBusy&&!mediaProcessing&&(!automaticSemanticRequested
            ||(settings.SemanticScope==SemanticScopes.Documents&&scopeSemanticTotal is int total&&scopeSemanticCurrent is int current&&current>=total)))
        {
            state=UiStrings.AutomaticIndexingIdleWaiting;
        }
        return UiText.Get(state)+" · "+scopeNote;
    }
    static string Percentage(int done,int total)=>total<=0?UiText.Get(UiStrings.NoFilesBatch):$"{Math.Clamp(100.0*done/total,0,done<total?99.9:100):F1}% · {done:N0}/{total:N0}";
    static string CoveragePercent(double done,double total)=>total<=0?UiText.Get(UiStrings.TotalStillUnknown):$"{Math.Clamp(100*done/total,0,done<total?99.9:100):F1}%";
    string SemanticPercentages()=>(semanticTotal>mediaPlanned?UiText.Get(UiStrings.TextPrefix)+Percentage(Math.Max(0,semanticDone-mediaProcessed),semanticTotal-mediaPlanned)+UiText.Get(UiStrings.FilesCheckedBatch):UiText.Get(UiStrings.TextNoFilesCurrent))+
        (mediaPlanned>0?UiText.Get(UiStrings.CurrentCatalogMedia)+Percentage(mediaCurrent,mediaPlanned)+UiText.Get(UiStrings.SavedFilesBatchCheck)+Percentage(mediaProcessed,mediaPlanned):"")+
        (mediaEmpty>0?UiText.Get(UiStrings.EmptyZeroByteFiles,mediaEmpty):"")+
        (fragmentTotal>0?UiText.Get(UiStrings.TextFragments)+Percentage(fragmentDone,fragmentTotal):"")+
        UiText.Get(UiStrings.ErrorsBatchDeferredAnother,semanticErrors,semanticDeferred)+
        (indexingBusy?UiText.Get(UiStrings.ScanStillDiscoveringChanges):"");
}
