using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    Task? indexInitialization;
    bool indexReady;
    readonly Stopwatch startupClock=Stopwatch.StartNew();
    double firstLoadedMs,indexOpenMs,appsReadyMs;
    string startupError="";
    Task InitializeIndex()=>backendActivities.RunAsync(InitializeIndexCore);
    async Task InitializeIndexCore()
    {
        var watch=Stopwatch.StartNew();
        try
        {
            indexPhase=UiStrings.OpeningSavedIndexApplications;UpdateStatus();
            var opened=await Task.Run(()=>{
                var result=new IndexStore(Path.Combine(ScoutSettings.DataDirectory,"index.sqlite"),false,coordinatorHealth);
                result.ConfigureAccess(settings.Roots,settings.ExcludedFolders);return (Store:result,Count:result.Count());
            });
            if(exiting)return;
            store=opened.Store;indexCount=opened.Count;indexReady=true;indexOpenMs=watch.Elapsed.TotalMilliseconds;
            indexPhase=UiStrings.SavedIndexAvailable;UpdateStatus();
            if(System.Windows.Application.Current is App app&&app.StartupReceipt is {} receipt)_=receipt.RecordAsync("local-index-ready");
        }
        catch(Exception ex)
        {
            startupError=ex.Message;indexPhase=UiStrings.CouldNotOpenSaved;UpdateStatus();
            if(System.Windows.Application.Current is App app&&app.StartupReceipt is {} receipt)_=receipt.RecordAsync("local-index-failed",ex.GetType().Name);
            if(!exiting)Notify("Las aplicaciones siguen disponibles. No se pudo abrir el índice: "+ex.Message);
        }
    }
    async Task<bool> EnsureIndexReady()
    {
        indexInitialization??=InitializeIndex();await indexInitialization;return indexReady&&!exiting;
    }
    Task InitializeAfterFirstFrame()=>backendActivities.RunAsync(InitializeAfterFirstFrameCore);
    async Task InitializeAfterFirstFrameCore()
    {
        firstLoadedMs=startupClock.Elapsed.TotalMilliseconds;
        // Yield through render before migrations, shortcut discovery and filesystem watchers.
        await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ContextIdle);
        if(exiting)return;
        indexInitialization??=InitializeIndex();
        WatchApps();var scan=RefreshApps(true);
        await RefreshResults();
        await scan;appsReadyMs=startupClock.Elapsed.TotalMilliseconds;
        if(exiting)return;
        await RefreshRunning();if(exiting)return;ApplyTimerCadence();runningTimer.Start();
        if(await EnsureIndexReady())
        {
            await ConvertLegacyStorageAsync();if(exiting)return;
            await PrepareNtfsRuntimeAtStartup();if(exiting)return;
            bool journalSessionInitialized=false;
            try{await InitializeChangeJournalAsync();journalSessionInitialized=true;}catch{System.Threading.Interlocked.Exchange(ref dirty,1);}
            if(exiting)return;
            ResetWatchers(recordGap:!journalSessionInitialized);ApplyTimerCadence();fileChangesTimer.Start();
            await RefreshResults();
            if(settings.Roots.Count>0)
            {
                await ApplyJournalChangesAsync();
                // Queue the initial name reconciliation before optional parser/model
                // maintenance. Existing search remains usable while it runs.
                if(changeJournal is null||catalogRefreshRequested)IndexNow().Observe("startup-index");
            }
            ApplyTimerCadence();updateTimer.Start();RequestAutomaticSemantics();_ = RunAutomaticSemantics();
            if((ntfsRuntime.Snapshot.State is NtfsRuntimeState.AuthorizationRequired or NtfsRuntimeState.ComponentMissing or NtfsRuntimeState.Degraded or NtfsRuntimeState.Faulted) && IsVisible&&!exiting&&QueryBox.Text.Length==0)ShowNtfsSettings();
        }
    }
    string storageConversionReport="";
    /// <summary>One-time conversion of databases created before Scout set incremental
    /// auto-vacuum (see <see cref="SqliteStorageConversion"/>). Runs after the saved index is
    /// searchable and before the change journal, extraction, maintenance timers and semantic
    /// work start writing, so no background writer waits on it; readers keep searching.
    /// A database skipped for disk space or a busy writer is retried on the next start.</summary>
    async Task ConvertLegacyStorageAsync()
    {
        string data=ScoutSettings.DataDirectory;
        string[] owned=
        [
            store.DatabasePath,store.WorkGraphPath,store.WorkGraphPath+".mft.sqlite",store.PdfTextPath,
            Path.Combine(data,"changes.sqlite"),Path.Combine(data,"semantic-jobs.sqlite"),Path.Combine(data,"semantic-multimodal.sqlite"),
            Path.Combine(data,"transcripts.sqlite"),Path.Combine(data,"content-hashes.sqlite"),Path.Combine(data,"query-preferences.sqlite")
        ];
        try
        {
            var pending=await Task.Run(()=>owned.Where(SqliteStorageConversion.Pending).ToArray());
            if(pending.Length==0)return;
            for(int i=0;i<pending.Length&&!exiting;i++)
            {
                indexPhase=StatusText.Of(UiStrings.OptimizingStorage,$"{i+1}/{pending.Length}");UpdateStatus();
                string path=pending[i];
                var r=await Task.Run(()=>SqliteStorageConversion.Convert(path,token:ntfsAccessLifetime.Token));
                storageConversionReport+=$"{Path.GetFileName(r.Path)}: {r.Outcome} {r.BytesBefore/1048576.0:F0}→{r.BytesAfter/1048576.0:F0} MB {r.Elapsed.TotalSeconds:F1} s\n";
            }
        }
        catch(Exception ex) when(ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            // Conversion only improves compaction; Scout works unchanged without it.
            storageConversionReport+="interrumpida: "+ex.GetType().Name+"\n";
        }
        finally{indexPhase=UiStrings.SavedIndexAvailable;UpdateStatus();}
    }
    string StartupReport()=>$"Arranque: evento Loaded {firstLoadedMs:F0} ms (no mide el primer píxel) · apps disponibles {appsReadyMs:F0} ms · apertura/migración SQLite {indexOpenMs:F0} ms\nÍndice listo: {indexReady}\nError de arranque: {startupError}"+(storageConversionReport.Length==0?"":"\nConversión única de almacenamiento:\n"+storageConversionReport.TrimEnd());
}
