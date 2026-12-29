using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;
public partial class MainWindow
{
    ChangeJournal? changeJournal;
    MaintenanceCoordinator? maintenanceCoordinator;
    bool catalogRefreshRequested;
    StatusText catalogRefreshReason=UiStrings.PendingValueLower;
    StatusText changeJournalError="";
    readonly JournalApplyFailurePolicy journalApplyFailures=new();
    ChangeSnapshot? lastChangeSnapshot;
    Task InitializeChangeJournalAsync()=>backendActivities.RunAsync(InitializeChangeJournalCore);
    async Task InitializeChangeJournalCore()
    {
        changeJournal=await Task.Run(()=>new ChangeJournal(store?.ChangeJournalPath ?? ScoutStoragePaths.Catalog(ScoutSettings.DataDirectory)));
        await Catalog.InitializeSessionAsync(settings.Roots.ToArray(),changeJournal,ntfsAccessLifetime.Token);
    }
    void QueueJournalChange(string root,string path,bool contentChanged=false)=>changeJournal?.TryRecord(Path.GetFullPath(root),path,contentChanged);
    void QueueJournalGap(string root,string reason)=>changeJournal?.TryGap(Path.GetFullPath(root),reason);

    // Uses the existing fileChangesTimer; no extra polling or scheduling lane.
    async Task<bool> ApplyJournalChangesAsync()
    {
        if(changeJournal is null||!indexReady||applyingFileChanges||paused||exiting||catalogConfigurationChanging)return false;
        applyingFileChanges=true;
        try
        {
            var result=await Catalog.ApplyChangesAsync(settings.Roots.ToArray(),changeJournal,Volatile.Read(ref dirty)!=0,ntfsAccessLifetime.Token);
            lastChangeSnapshot=result.Changes;catalogRefreshRequested=result.Refresh.Reconcile;
            catalogRefreshReason=StatusText.Of(result.Refresh.NativePreferred?UiStrings.ChangeJournalNativePrefix:UiStrings.ChangeJournalFallbackPrefix,result.Refresh.Reason);
            changeJournalError="";journalApplyFailures.RecordSuccess();
            if(result.Applied==0)return false;
            indexCount=await Task.Run(store.Count);QueueExtractionTurn();RequestAutomaticSemantics();if(!exiting){await RefreshIndexedResults();UpdateStatus();}return true;
        }
        catch(Exception ex)
        {
            // The journal retains unconfirmed events and gaps: retry on the next tick and
            // fall back to a whole-catalog reconciliation only when failures repeat.
            if(ex is not OperationCanceledException)changeJournalError=ex.Message;
            if(journalApplyFailures.RecordFailure(ex))Interlocked.Exchange(ref dirty,1);
            return false;
        }
        finally{applyingFileChanges=false;}
    }
    async Task RunCatalogReconciliationAsync(string[] roots,IProgress<IndexProgress>? progress,CancellationToken token)
    {
        if(changeJournal is null){await Catalog.ScanAsync(roots,progress,token);return;}
        maintenanceCoordinator??=new MaintenanceCoordinator(store,changeJournal);
        // The catalog lane retains its captured scope and cancellation until the
        // maintenance owner has checked scan receipts and confirmed the journal.
        await Catalog.ReconcileAsync(roots,progress,maintenanceCoordinator,token,nativeJournal:changeJournal);
        lastChangeSnapshot=await changeJournal.SnapshotAsync();
    }
    Task DrainMaintenanceAsync()=>maintenanceCoordinator?.DrainAsync()??Task.CompletedTask;
    string ChangeJournalReport()
    {
        string errorText=changeJournalError.Show();
        return (catalogCoordinator?.NativeReport??UiText.Get(UiStrings.ChangeJournalNtfsPendingFallback))+"\n"+
            UiText.Get(UiStrings.ChangeJournalDiscoveryLine,indexReady?store.DiscoveryReport:UiText.Get(UiStrings.PendingValueLower))+"\n"+
            (mftContinuationError.Length>0?mftContinuationError+"\n":"")+
            catalogRefreshReason.Show()+"\n"+UiText.Get(UiStrings.ChangeJournalQueueDescription)+"\n"+
            (changeJournal is null?UiText.Get(UiStrings.ChangeJournalUninitialized):string.IsNullOrEmpty(errorText)?UiText.Get(UiStrings.ChangeJournalActiveStatus):UiText.Get(UiStrings.ChangeJournalPendingStatus,errorText))+
            (lastChangeSnapshot is null?"":"\n"+UiText.Get(UiStrings.ChangeJournalGenerationStatus,lastChangeSnapshot.Generation,lastChangeSnapshot.Events.Count,lastChangeSnapshot.Gaps.Count,string.Join(", ",lastChangeSnapshot.Gaps.Select(g=>g.Reason).Distinct())));
    }
}
