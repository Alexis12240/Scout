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
    string catalogRefreshReason="pendiente";
    string changeJournalError="";
    readonly JournalApplyFailurePolicy journalApplyFailures=new();
    ChangeSnapshot? lastChangeSnapshot;
    Task InitializeChangeJournalAsync()=>backendActivities.RunAsync(InitializeChangeJournalCore);
    async Task InitializeChangeJournalCore()
    {
        changeJournal=await Task.Run(()=>new ChangeJournal(Path.Combine(ScoutSettings.DataDirectory,"changes.sqlite")));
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
            catalogRefreshReason=(result.Refresh.NativePreferred?"Prioridad MFT/USN · ":"Reconciliación/fallback · ")+result.Refresh.Reason;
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
    string ChangeJournalReport()=>(catalogCoordinator?.NativeReport??"NTFS pendiente; FileSystemWatcher + Win32 activos")+"\nDescubrimiento: "+(indexReady?store.DiscoveryReport:"pendiente")+"\n"+
        (mftContinuationError.Length>0?mftContinuationError+"\n":"")+
        catalogRefreshReason+"\nCola SQLite con generaciones; eventos verificados se confirman por ruta; gaps requieren reconciliación.\n"+
        (changeJournal is null?"Journal no inicializado":string.IsNullOrEmpty(changeJournalError)?"Journal activo; recibos exactos por ruta y barrido completo para gaps":"Journal pendiente: "+changeJournalError)+
        (lastChangeSnapshot is null?"":$"\nGeneración {lastChangeSnapshot.Generation}; eventos pendientes {lastChangeSnapshot.Events.Count}; gaps {lastChangeSnapshot.Gaps.Count}: "+string.Join(", ",lastChangeSnapshot.Gaps.Select(g=>g.Reason).Distinct()));
}
