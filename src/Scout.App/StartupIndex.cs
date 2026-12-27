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
                string catalogPath=ScoutStoragePaths.Catalog(ScoutSettings.DataDirectory);
                string legacyIndexPath=Path.Combine(ScoutSettings.DataDirectory,ScoutStoragePaths.LegacyIndexFileName);
                bool readOnlyLegacy=StorageDomainMigration.NeedsCatalogMigration(ScoutSettings.DataDirectory)&&File.Exists(legacyIndexPath);
                var result=new IndexStore(readOnlyLegacy?legacyIndexPath:catalogPath,readOnlyLegacy,coordinatorHealth);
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
            if(!exiting)NotifyFailure(UiText.Get(UiStrings.IndexOpenFailedAppsAvailable,PlainError.Text(ex,UiText.Language)));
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
        EnsureMediaExtractionConfigured();
        _=LoadSearchTelemetryAsync();
        indexInitialization??=InitializeIndex();
        WatchApps();
        bool hadCachedApps=TryLoadCachedApps();
        var scan=RefreshApps(true);
        if(hadCachedApps)
        {
            appsReadyMs=startupClock.Elapsed.TotalMilliseconds;
            scan.Observe("startup-apps-refresh");
        }
        else
        {
            await scan;appsReadyMs=startupClock.Elapsed.TotalMilliseconds;
        }
        if(exiting)return;
        await RefreshResults();
        await RefreshRunning();if(exiting)return;ApplyTimerCadence();runningTimer.Start();
        if(await EnsureIndexReady())
        {
            await MigrateStorageDomainsAtStartupAsync();if(exiting)return;
            await ConvertLegacyStorageAsync();if(exiting)return;
            await PrepareNtfsRuntimeAtStartup();if(exiting)return;
            SweepTemporaryLeftovers();
            bool journalSessionInitialized=false;
            try{await InitializeChangeJournalAsync();journalSessionInitialized=true;}catch{System.Threading.Interlocked.Exchange(ref dirty,1);}
            if(exiting)return;
            ResetWatchers(recordGap:!journalSessionInitialized);ApplyTimerCadence();fileChangesTimer.Start();
            if(IsVisible||QueryBox.Text.Length>0)await RefreshResults();
            if(settings.Roots.Count>0)
            {
                await ApplyJournalChangesAsync();
                // Queue the initial name reconciliation before optional parser/model
                // maintenance. Existing search remains usable while it runs.
                if(changeJournal is null||catalogRefreshRequested)IndexNow().Observe("startup-index");
            }
            ApplyTimerCadence();updateTimer.Start();RequestAutomaticSemantics();RunAutomaticSemantics().Observe("startup-semantics");
            PreWarmSemanticSearchAsync().Observe("startup-semantic-prewarm");
            if((ntfsRuntime.Snapshot.State is NtfsRuntimeState.AuthorizationRequired or NtfsRuntimeState.ComponentMissing or NtfsRuntimeState.Degraded or NtfsRuntimeState.Faulted) && IsVisible&&!exiting&&QueryBox.Text.Length==0)ShowNtfsSettings();
        }
    }
    /// <summary>Pieces of files and update packages an abrupt end left in the temporary folder.
    /// Once per session, off the interface and after the start has settled.</summary>
    void SweepTemporaryLeftovers()
    {
        var token=ntfsAccessLifetime.Token;
        Task.Run(async()=>
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(2),token);
                using var self=System.Diagnostics.Process.GetCurrentProcess();
                TemporaryLeftovers.Sweep(Path.GetTempPath(),self.StartTime.ToUniversalTime(),DateTime.UtcNow,token);
            }
            catch(OperationCanceledException){}
        }).Observe("startup-temporary-sweep");
    }
    async Task MigrateStorageDomainsAtStartupAsync()
    {
        string data=ScoutSettings.DataDirectory;
        string catalogPath=ScoutStoragePaths.Catalog(data);
        try
        {
            var report=await Task.Run(()=>StorageDomainMigration.MigrateDirectory(data,token:ntfsAccessLifetime.Token));
            if(exiting)return;
            if(!store.DatabasePath.Equals(catalogPath,StringComparison.OrdinalIgnoreCase)&&File.Exists(catalogPath))
            {
                var previous=store;
                var opened=await Task.Run(()=>
                {
                    var next=new IndexStore(catalogPath,false,coordinatorHealth);
                    next.ConfigureAccess(settings.Roots,settings.ExcludedFolders);
                    return (Store:next,Count:next.Count());
                });
                if(exiting)return;
                var drainDeadline=Environment.TickCount64+1500;
                while((resultRefresh.ForegroundSearches>0||searchCoordinator.Snapshot.Active>0)&&!exiting&&Environment.TickCount64<drainDeadline)
                {
                    await Task.Delay(15);
                }
                if(exiting)return;
                store=opened.Store;indexCount=opened.Count;
                _ = Task.Run(() =>
                {
                    previous.ClearMemoryCaches();
                    ClearSqlitePool(previous.DatabasePath);
                });
                UpdateStatus();
                if(IsVisible)_ = RefreshIndexedResults();
            }
            if(!string.IsNullOrEmpty(report.Failure))
            {
                storageConversionReport="Migración de dominios aplazada: "+report.Failure;
                _=FailureLog.Record(new InvalidOperationException(report.Failure),"storage-domain-migration");
            }
            else if(report.Changed)
            {
                storageConversionReport="Dominios consolidados: "+string.Join(", ",report.Domains.Select(d=>Path.GetFileName(d.TargetPath)+"="+d.Outcome));
            }
            else if(report.Domains.Any(d=>d.Outcome==DomainMigrationOutcome.SkippedDiskSpace))
            {
                storageConversionReport="Migración de dominios aplazada por espacio libre en disco.";
            }
        }
        catch(Exception ex) when(ex is not OperationCanceledException)
        {
            storageConversionReport="Migración de dominios aplazada: "+ex.Message;
            _=FailureLog.Record(ex,"storage-domain-migration");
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
        new[]
        {
            store.DatabasePath,store.PdfTextPath,ScoutStoragePaths.Preferences(data),
            Path.Combine(data,ScoutStoragePaths.LegacyIndexFileName),
            Path.Combine(data,ScoutStoragePaths.LegacyIndexFileName+ScoutStoragePaths.LegacyWorkGraphSuffix),
            Path.Combine(data,ScoutStoragePaths.LegacyIndexFileName+ScoutStoragePaths.LegacyWorkGraphSuffix+ScoutStoragePaths.LegacyMftSuffix),
            Path.Combine(data,ScoutStoragePaths.LegacyChangesFileName),Path.Combine(data,ScoutStoragePaths.LegacySemanticJobsFileName),
            Path.Combine(data,ScoutStoragePaths.LegacySemanticMultimodalFileName),Path.Combine(data,ScoutStoragePaths.LegacyTranscriptsFileName),
            Path.Combine(data,ScoutStoragePaths.LegacyContentHashesFileName),Path.Combine(data,ScoutStoragePaths.LegacyQueryPreferencesFileName)
        }
        .Where(File.Exists)
        .Select(Path.GetFullPath)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();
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
            storageConversionReport+=UiText.Get(UiStrings.StartupStorageConversionInterrupted,ex.GetType().Name)+"\n";
        }
        finally{indexPhase=UiStrings.SavedIndexAvailable;UpdateStatus();}
    }
    string StartupReport()=>UiText.Get(UiStrings.StartupReportSummary,firstLoadedMs,appsReadyMs,indexOpenMs,indexReady,startupError)+(storageConversionReport.Length==0?"":"\n"+UiText.Get(UiStrings.StartupStorageConversionHeader)+"\n"+storageConversionReport.TrimEnd());
}
