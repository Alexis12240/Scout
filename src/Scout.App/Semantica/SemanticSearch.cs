using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    SemanticStore? semanticStore;
    InferenceSessionOwner<SemanticEngineOptions,SemanticEngineSession>? modelSessions;
    readonly object modelSessionsGate=new();
    InferenceSessionOwner<SemanticEngineOptions,SemanticEngineSession> ModelSessions
    {
        get
        {
            if(modelSessions is { } existing)return existing;
            lock(modelSessionsGate)return modelSessions??=new(CreateModelSession,options=>options.Key,health:coordinatorHealth);
        }
    }
    SemanticEngineSession? semanticWorker=>modelSessions?.Current;
    RuntimeProvisioner? runtimeProvisioner;
    volatile bool cudaPendingWorkerSwap;
    RuntimeProvisioner RuntimeProvisioning
    {
        get
        {
            if(runtimeProvisioner is null)
            {
                runtimeProvisioner=new RuntimeProvisioner(ScoutSettings.RuntimesDirectory);
                Environment.SetEnvironmentVariable("SCOUT_PDFIUM_DIR",runtimeProvisioner.PdfiumDirectory);
            }
            return runtimeProvisioner;
        }
    }
    void EnsurePdfiumRuntimeProvisioning()
    {
        if(exiting||ManualInitialization||App.SuppressAutomaticStartup)return;
        var provisioner=RuntimeProvisioning;
        if(File.Exists(PdfiumNative.DefaultDllPath)||provisioner.IsPdfiumInstalled())return;
        provisioner.TryStartPdfiumBackground(modelClient.Value,onCompleted:installed=>
        {
            if(installed)
            {
                Environment.SetEnvironmentVariable("SCOUT_PDFIUM_DIR",provisioner.PdfiumDirectory);
                PdfiumNative.ResetProbe();
                _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!exiting && mediaContentReader is not null)
                    {
                        ConfigureMediaExtraction();
                    }
                }));
            }
        },onError:ex=>_=FailureLog.Record(ex,"pdfium-provision"));
    }
    void EnsureAutomaticCudaProvisioning()
    {
        if(exiting||ManualInitialization||App.SuppressAutomaticStartup||!settings.AutoProvisionCuda)return;
        var provisioner=RuntimeProvisioning;
        if(provisioner.IsCudaInstalled())return;
        provisioner.TryStartCudaBackground(modelClient.Value,onCompleted:installed=>
        {
            if(!installed)return;
            Dispatcher.BeginInvoke(new Action(async()=>
            {
                try
                {
                    if(exiting||!settings.AutoProvisionCuda)return;
                    cudaPendingWorkerSwap=true;
                    if(!semanticBusy&&!queryBusy&&semanticWorker is {HasVerifiedCudaRuntime:false})
                    {
                        cudaPendingWorkerSwap=false;
                        textPlanLiveCache.Invalidate();
                        ReleaseWorker();
                        await semanticRelease;
                        UpdateStatus();
                    }
                }
                catch(Exception ex){_=FailureLog.Record(ex,"cuda-swap");}
            }));
        },onError:ex=>_=FailureLog.Record(ex,"cuda-provision"));
    }
    SemanticEngineSession CreateModelSession(SemanticEngineOptions options)
    {
        EnsurePdfiumRuntimeProvisioning();
        var session=new SemanticEngineSession(options,ScoutSettings.DataDirectory,health:coordinatorHealth,onNvidiaWithoutCuda:()=>Dispatcher.BeginInvoke(new Action(EnsureAutomaticCudaProvisioning)));
        session.Progress=phase=>Dispatcher.BeginInvoke(new Action(()=>{if(exiting||!ReferenceEquals(semanticWorker,session))return;semanticStatus=phase;lastSemanticActivity=DateTime.UtcNow;UpdateStatus();}));
        return session;
    }
    readonly SemanticEngineContext engineContext=new();
    readonly TextPlanLiveCache textPlanLiveCache=new();
    string? semanticStorePath,semanticStoreKey;
    string? semanticVerifiedProfile;
    CancellationTokenSource? semanticCancellation,queryCancellation;
    readonly SemaphoreSlim semanticQueryGate=new(1);
    readonly SemaphoreSlim semanticStoreGate=new(1);
    int semanticPauseRevision;
    readonly Dictionary<string,float[]> recentQueryVectors=new(StringComparer.Ordinal);
    double semanticQueryLoadMs,semanticQueryEncodeMs,semanticQueryScanMs;
    readonly Dictionary<string,double> semanticQueryStages=new();
    long semanticSnapshotBytes,semanticSnapshotBuilds,semanticSnapshotHits,semanticSnapshotRefreshes;
    string QueryRetrievalReport()=>$"Última consulta por significado: preparación {semanticQueryLoadMs:F0} ms · embedding {semanticQueryEncodeMs:F0} ms · recuperación y filtros {semanticQueryScanMs:F0} ms\nCaché de recuperación: {semanticSnapshotBytes/1048576.0:F1} MiB estimados · {semanticSnapshotBuilds} cargas · {semanticSnapshotRefreshes} actualizaciones parciales · {semanticSnapshotHits} reutilizaciones · lotes ampliables de 100 documentos\nEtapas de la última consulta (ms, sin consultas ni rutas): "+string.Join(" · ",semanticQueryStages.Select(s=>$"{s.Key}: {s.Value:F0}"));
    static readonly TimeSpan JobReportRefreshInterval=TimeSpan.FromMilliseconds(1500);
    volatile bool semanticBusy,queryBusy,semanticPaused,semanticPassFailed;
    DurableWorkGraph? semanticGraph;
    SemanticResourceSession? semanticResources;
    string semanticResourceReport="Sin sesión de recursos";
    string semanticJobReport="Sin cola abierta";
    string semanticRelocationReport="Reubicación semántica: sin comprobar";
    void ReportRelocation(SemanticRelocationReport report)
    {
        if(!report.Cached)semanticRelocationReport=$"Última comprobación de rutas: {report.MovedDocuments} documentos y {report.ReusedChunks} fragmentos reubicados sin inferencia · {report.SkippedDocuments} candidatos no reutilizados · {report.PendingDocuments} documentos parciales ({report.PendingChunks} fragmentos)";
    }
    volatile bool semanticSuspended;
    DateTime semanticLastUse=DateTime.UtcNow,lastSemanticActivity=DateTime.UtcNow,lastInteractiveSemanticUse=DateTime.MinValue;
    readonly SemanticPowerGate workerPowerGate=new();
    string semanticStatus=UiText.Get(UiStrings.NoSemanticTask),semanticError="";
    int semanticDone,semanticTotal,fragmentDone,fragmentTotal,semanticErrors,semanticAlreadySaved,fragmentRestored,semanticDeferred;
    double secondsPerFragment;int measuredBatches;
    int fragmentEncoded,fragmentReused,fragmentGlobalReused,fragmentBatchReused,semanticProgressiveWaiting,semanticLastMicrobatch;double semanticReadMs,semanticLoadMs,semanticEncodeMs,semanticSaveMs;
    readonly Stopwatch semanticElapsed=new();
    string lastWorkerReport="Sin sesión de modelo en esta ejecución";
    volatile Task semanticRelease=Task.CompletedTask;
    Task semanticPausePersistence=Task.CompletedTask;
    /// <summary>What a verified model said about itself. A pass that only checks whether something is pending
    /// plans with it, so a file that changed no longer keeps hundreds of megabytes loaded with nothing to read.</summary>
    sealed record VerifiedEngine(SemanticEngineOptions Options,SemanticEngineInfo Info,string StorePath,string? DeviceId,int MaxSequences);
    volatile VerifiedEngine? verifiedEngine;
    volatile string? plannedProfile;
    volatile bool passUsedEngine;
    VerifiedEngine? KnownEngine()=>verifiedEngine is {} known&&!cudaPendingWorkerSwap&&known.Options.Key==CurrentEngineOptions.Key
        &&(semanticWorker?.ActiveProfile is not {} active||active==known.Info.Profile)&&File.Exists(known.StorePath)?known:null;
    async Task<VerifiedEngine> StartEngineAsync(CancellationToken token)
    {
        passUsedEngine=true;
        var session=await ReadyWorker(token);var info=await session.Info(token);
        return verifiedEngine=new(session.Options,info,session.StorePath??throw new InvalidOperationException("Falta verificar el perfil nativo antes de abrir su índice."),
            session.ActiveDeviceId,session.RecommendedMaxSequences);
    }
    /// <summary>The model for a unit of the index. If it is no longer the one the pass was planned with, nothing is
    /// saved under the old profile: the pass stops and another one plans again from the start.</summary>
    async Task<SemanticEngineSession> IndexWorker(CancellationToken token)
    {
        passUsedEngine=true;
        var session=await ReadyWorker(token).ConfigureAwait(false);
        if(plannedProfile is {} planned)
        {
            string active=session.ActiveProfile??(await session.Info(token).ConfigureAwait(false)).Profile;
            if(active!=planned)
            {
                verifiedEngine=null;RecordSemanticProgress(RequestAutomaticSemantics);semanticCancellation?.Cancel();
                throw new OperationCanceledException("El motor cambió desde la última pasada; se vuelve a planear.");
            }
        }
        return session;
    }
    void ReleaseWorker()
    {
        verifiedEngine=null;
        if(semanticWorker is null)return;
        var retired=semanticWorker;lastWorkerReport=retired.DeviceDescription+"\n"+retired.Telemetry;
        // Process teardown can wait for native exit. Keep it off the WPF thread,
        // and gate the next model admission until retirement has completed.
        semanticRelease=ModelSessions.RetireAsync();
        // The bounded retrieval snapshot is independent of the model process.
        // Its own identity/revision/profile checks still govern reuse.
    }
    /// <summary>When the last automatic pass that used the model ended with nothing left to read.</summary>
    DateTime enginePassEnded=DateTime.MinValue;
    bool EngineRests()=>HiddenEngineRest.Rests(windowVisible,semanticWorker is not null,ResourceGovernor.Unplugged,DateTime.UtcNow-enginePassEnded);
    async Task FinishSemanticPassModel(bool finished)
    {
        if(passUsedEngine)enginePassEnded=finished?DateTime.UtcNow:DateTime.MinValue;
        if(!queryBusy&&(exiting||semanticPassFailed||settings.SemanticAutomaticPaused||cudaPendingWorkerSwap))
        {cudaPendingWorkerSwap=false;textPlanLiveCache.Invalidate();ReleaseWorker();await semanticRelease;}
        else if(finished&&!queryBusy&&HiddenEngineRest.LeavesAfterPass(windowVisible,DateTime.UtcNow-lastInteractiveSemanticUse))
        {
            // What the model said about itself is kept: the next pass plans with it and loads nothing in vain.
            if(semanticWorker is {} current)lastWorkerReport=current.DeviceDescription+"\n"+current.Telemetry;
            semanticRelease=ModelSessions.RetireAsync();await semanticRelease;
        }
    }
    async Task<SemanticEngineSession> ReadyWorker(CancellationToken token)
    {await semanticRelease.WaitAsync(token);token.ThrowIfCancellationRequested();if(exiting)throw new OperationCanceledException("Scout está cerrándose.");return await ModelSessions.GetAsync(CurrentEngineOptions,token);}
    bool clearingIdleSearchCaches;
    DateTime idleCachesClearedFor=DateTime.MinValue;
    /// <summary>Last reading with Scout hidden: with Estado open, it no longer is.</summary>
    WindowMemory? hiddenMemory;
    TimeSpan hiddenMemoryAfter;
    long documentsReleasedFor=-1;
    /// <summary>A minute after hiding, what was looked at leaves the memory: up to 64 MB of PDFs and the remains of the previews.
    /// It does not depend on having searched by meaning: opening Scout only to look at a document counts too.</summary>
    void ReleaseSeenDocuments()
    {
        long used=Math.Max(ForegroundUse.HiddenAt,PdfiumNative.LastUsed);
        if(exiting||IsVisible||documentsReleasedFor==used||Environment.TickCount64-used<60_000)return;
        documentsReleasedFor=used;
        _=backendActivities.RunAsync(()=>Task.Run(()=>
        {
            PdfiumNative.ClearDocumentCache();
            GC.Collect(GC.MaxGeneration,GCCollectionMode.Forced,blocking:false);
        }));
    }
    async void ReleaseIdleModel()
    {
        try
        {
            if(!IsVisible){hiddenMemory=WindowMemory.Read();hiddenMemoryAfter=TimeSpan.FromMilliseconds(Environment.TickCount64-ForegroundUse.HiddenAt);}
            ReleaseSeenDocuments();
            var idle=DateTime.UtcNow-semanticLastUse;
        // Called every 2 s by the running-apps timer. Once the model is unloaded and
        // the caches were cleared for this period of disuse, there is nothing to do
        // until the next semantic use moves semanticLastUse.
        bool modelHeld=modelSessions is not null&&(modelSessions.Snapshot is var model&&(model.Loaded||model.Retiring||model.Waiting>0));
        // A background view refresh reads the same resident snapshots without the model:
        // it restarts the cache idle window (not the model's) and blocks release while it runs.
        var cacheUse=backgroundSearchLastUse>semanticLastUse?backgroundSearchLastUse:semanticLastUse;
        if(!modelHeld&&idleCachesClearedFor==cacheUse)return;
        if(modelHeld&&modelSessions is not null)
        {
            if(semanticWorker is {} current)lastWorkerReport=current.DeviceDescription+"\n"+current.Telemetry;
            bool recentQuery=DateTime.UtcNow-lastInteractiveSemanticUse<=WorkerIdlePolicy.InteractiveGrace;
            bool onBattery=workerPowerGate.Resolve(SemanticPower.OnBattery(),DateTimeOffset.UtcNow);
            var memInfo=GC.GetGCMemoryInfo();
            bool highMemory=memInfo.HighMemoryLoadThresholdBytes>0&&memInfo.MemoryLoadBytes>=memInfo.HighMemoryLoadThresholdBytes*0.85;
            var idleTimeout=semanticPaused?WorkerIdlePolicy.CriticalOrPausedGrace:WorkerIdlePolicy.ComputeTimeout(recentQuery,onBattery,highMemory);
            var idleRelease=modelSessions.RetireIfIdleAsync(new(idle,semanticBusy,semanticPaused,queryBusy){IdleTimeoutOverride=idleTimeout},session=>session.RequestActive);
            semanticRelease=Task.WhenAll(idleRelease,modelSessions.Retirement);
        }
        var cacheIdleWindow=!IsVisible?TimeSpan.FromMinutes(1):TimeSpan.FromMinutes(5);
        if(!exiting&&!clearingIdleSearchCaches&&!semanticBusy&&!queryBusy&&resultRefresh.ForegroundSearches==0&&backgroundSearchReads==0
            &&!checkingSemanticProfile&&DateTime.UtcNow-cacheUse>cacheIdleWindow)
        {
            clearingIdleSearchCaches=true;var clearedFor=cacheUse;
            var stores=legacySearchStores.Values.Concat(semanticStore is null?Array.Empty<SemanticStore>():new[]{semanticStore}).Distinct().ToArray();
            // Clear UI-owned references only at admission. A query may start while
            // the worker waits for a search gate, and its new state must survive.
            legacySearchStores.Clear();recentQueryVectors.Clear();
            try
            {
                await backendActivities.RunAsync(()=>Task.Run(()=>
                {
                    foreach(var cached in stores){cached.ClearSearchCache();cached.ClearConnectionPool();}
                    ClearResidentMultimodalSearchCache();
                    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                    // Never compacting nor giving every page back to Windows: the key can be pressed at any moment, and the
                    // window would stop for half a second, and then again to bring back all it draws with.
                    GC.Collect(GC.MaxGeneration,GCCollectionMode.Forced,blocking:false);
                }));
                idleCachesClearedFor=clearedFor;
            }
            catch(Exception ex){semanticError=UiText.Get(UiStrings.CouldNotReleaseSearch)+ex.Message;}
            finally{clearingIdleSearchCaches=false;}
        }
        }
        catch(Exception error){FailureLog.RecordTolerated(error,"release-idle-model");}
    }
    SemanticEngineOptions CurrentEngineOptions=>engineContext.Resolve(ConfiguredEngineOptions);
    SemanticEngineOptions ConfiguredEngineOptions=>new(settings.SemanticBackend,settings.SemanticDevice,settings.SemanticNativeDevice,settings.SemanticNativeRuntimePath,settings.SemanticNativeModelPath,settings.SemanticMode);
    async Task<SemanticStore> StoreForAsync(string path,string key)
    {
        await semanticStoreGate.WaitAsync();
        try
        {
            if(semanticStore is null||semanticStorePath!=path||semanticStoreKey!=key)
            {semanticStore=await Task.Run(()=>new SemanticStore(path,256L*1024*1024,false,coordinatorHealth));semanticStorePath=path;semanticStoreKey=key;}
            return semanticStore;
        }
        finally{semanticStoreGate.Release();}
    }
    Task PreWarmSemanticSearchAsync() => backendActivities.RunAsync(PreWarmSemanticSearchCoreAsync);
    async Task PreWarmSemanticSearchCoreAsync()
    {
        if(exiting||ManualInitialization||App.SuppressAutomaticStartup||!settings.SemanticEnabled)return;
        try
        {
            // Yield past first frame, app discovery, and watchers before warming semantic search.
            await Task.Delay(2000,ntfsAccessLifetime.Token).ConfigureAwait(false);
            if(exiting||!settings.SemanticEnabled)return;
            // Never hold 150-256 MiB of pre-warmed vector caches when Scout started hidden in tray.
            bool visibleNow=await Dispatcher.InvokeAsync(()=>IsVisible);
            if(!visibleNow)return;
            var gov=ResourceGovernor.Process;
            // Keep RAM and battery light: skip startup pre-warm under memory/CPU pressure or on battery.
            if(gov.Policy.DelayMilliseconds>=ResourceGovernor.StressedDelayMilliseconds)return;
            bool onBattery=workerPowerGate.Resolve(SemanticPower.OnBattery(),DateTimeOffset.UtcNow);
            if(onBattery)return;
            // Warm the native embedding worker + bounded vector snapshot in background so the
            // very first semantic search returns immediately instead of paying cold load.
            var session=await ModelSessions.GetAsync(CurrentEngineOptions,ntfsAccessLifetime.Token).ConfigureAwait(false);
            if(exiting||ntfsAccessLifetime.IsCancellationRequested)return;
            await session.Info(ntfsAccessLifetime.Token).ConfigureAwait(false);
            if(exiting||ntfsAccessLifetime.IsCancellationRequested)return;
            var vectors=await SessionVectorsAsync(session).ConfigureAwait(false);
            string? profile=session.ActiveProfile;
            if(!string.IsNullOrWhiteSpace(profile)&&!exiting)
            {
                await Task.Run(()=>vectors.TryWarmSearchSnapshot(profile,SemanticModelContract.Dimension,ntfsAccessLifetime.Token),ntfsAccessLifetime.Token).ConfigureAwait(false);
                // Mark semanticLastUse so ReleaseIdleModel() always reclaims the warmed cache once hidden/idle.
                await Dispatcher.InvokeAsync(()=>{semanticLastUse=DateTime.UtcNow;});
            }
        }
        catch(OperationCanceledException){}
        catch(Exception ex){if(!exiting)_=FailureLog.Record(ex,"semantic-prewarm");}
    }
    Task semanticVectorsAhead=Task.CompletedTask;
    /// <summary>A query needs the engine and the index in memory. They used to load one after the other, and every keystroke
    /// began the index again: both now load at once and outlive the query that asked. Same budget, same idle release.</summary>
    void ReadVectorsAhead(SemanticEngineSession session,Task engineStart)
    {
        if(semanticVectorsAhead.IsCompleted)semanticVectorsAhead=backendActivities.RunAsync(()=>ReadVectorsAheadAsync(session,engineStart));
    }
    async Task ReadVectorsAheadAsync(SemanticEngineSession session,Task engineStart)
    {
        try
        {
            // An engine that fails to start never says its profile.
            await Task.WhenAny(session.ExpectedProfile,engineStart);
            string? profile=session.ExpectedProfile.IsCompletedSuccessfully?session.ExpectedProfile.Result:session.ActiveProfile;
            if(profile is null||exiting||session.Options.Key!=ConfiguredEngineOptions.Key)return;
            string path=session.ExpectedStorePath(profile);
            if(!File.Exists(path))return;
            var vectors=await StoreForAsync(path,session.Options.Key);
            if(await Task.Run(()=>vectors.TryWarmSearchSnapshot(profile,SemanticModelContract.Dimension,ntfsAccessLifetime.Token)))
                semanticLastUse=DateTime.UtcNow; // Idle release counts from here, also if the query was abandoned.
        }
        catch(OperationCanceledException){}
        catch(Exception error){if(!exiting)_=FailureLog.Record(error,"semantic-vectors-ahead");}
    }
    SemanticStore? DiagnosticVectors=>semanticStoreKey==CurrentEngineOptions.Key?semanticStore:null;
    async Task<SemanticStore> SessionVectorsAsync(SemanticEngineSession session)
    {
        semanticVerifiedProfile=session.ActiveProfile;
        return await StoreForAsync(session.StorePath??throw new InvalidOperationException("Falta verificar el perfil nativo antes de abrir su índice."),session.Options.Key);
    }
    bool SemanticEnabled(){if(settings.SemanticEnabled)return true;Notify(UiText.Get(UiStrings.EnableSemanticSearchPreferences));return false;}
    static int ChunkCount(int characters)=>SemanticScopePolicy.EstimateChunks(characters);
    Task PersistSemanticPause(DurableWorkGraph graph,bool paused)
    {
        var previous=semanticPausePersistence;
        // The previous write only orders this one; its fault belongs to its own awaiter.
        return semanticPausePersistence=backendActivities.RunAsync(()=>Task.Run(async()=>{try{await previous.ConfigureAwait(false);}catch{}graph.Paused=paused;}));
    }
    async void ToggleSemanticPause()
    {
        semanticPauseRevision++;semanticPaused=!semanticPaused;var paused=semanticPaused;var graph=semanticGraph??(indexReady?store.WorkGraph:null);
        UpdateSemanticResourceMode();semanticLastUse=DateTime.UtcNow;UpdateStatus();
        if(graph is not null)try{await PersistSemanticPause(graph,paused);}
        catch(Exception ex){semanticError=UiText.Get(UiStrings.CouldNotSavePause)+ex.Message;}
    }
    IndexActivitySnapshot CaptureIndexActivity()=>new(semanticPaused,semanticSuspended,queryBusy,resultRefresh.ForegroundSearches,searchTimer.IsEnabled||Dictating,searchTiming.SinceInput(Stopwatch.GetTimestamp()));
    /// <summary>The voice engine and the index share the graphics card and the processor: the index waits while someone speaks.</summary>
    bool Dictating=>dictation?.State is DictationState.Starting or DictationState.Listening or DictationState.Transcribing;
    void UpdateSemanticResourceMode()=>semanticResources?.Transition(CaptureIndexActivity().Mode);
    async Task WaitForIndexTurn(CancellationToken token,Action? check=null,bool yieldOnPause=false,bool inference=false)
    {
        var resources=semanticResources;
        bool blockedTooLong=false;
        // It counts from the first look: the time that Scout is in use is not one of being stuck.
        Stopwatch? waitWatch=null;
        if(await Task.Run(()=>IndexActivityGate.WaitAsync(() =>
        {
            waitWatch??=Stopwatch.StartNew();
            var activity=CaptureIndexActivity();
            if(!activity.CanExecute&&!blockedTooLong&&waitWatch.Elapsed>TimeSpan.FromSeconds(20))
            {
                blockedTooLong=true;
                if(!queryBusy&&semanticWorker is {RequestActive:false})Dispatcher.BeginInvoke(new Action(ReleaseWorker));
            }
            return activity;
        },token,check,yieldOnPause,activity=>resources?.Transition(activity.Mode),inference),token).ConfigureAwait(false))
            RecordSemanticProgress(()=>{if(passUsedEngine)semanticLastUse=DateTime.UtcNow;});
    }
    readonly Dictionary<string,SemanticStore> legacySearchStores=new(StringComparer.Ordinal);
    readonly Dictionary<string,Task<SemanticStore>> legacySearchStoreOpening=new(StringComparer.Ordinal);
    int backgroundSearchReads;
    DateTime backgroundSearchLastUse=DateTime.MinValue;
    /// <summary>One resident previous-runtime store per path, shared by the visible query
    /// and background view refreshes (both on the WPF thread). Concurrent first uses
    /// await the same open instead of each building its own 384 MiB snapshot.</summary>
    Task<SemanticStore> LegacySearchStoreAsync(string path,CancellationToken token)
    {
        if(legacySearchStores.TryGetValue(path,out var open))return Task.FromResult(open);
        if(!legacySearchStoreOpening.TryGetValue(path,out var opening))legacySearchStoreOpening[path]=opening=OpenAndRegister(path);
        return opening.WaitAsync(token);
        async Task<SemanticStore> OpenAndRegister(string target)
        {
            try{var opened=await Task.Run(()=>OpenLegacySearchStore(target));legacySearchStores[target]=opened;return opened;}
            finally{legacySearchStoreOpening.Remove(target);}
        }
    }
    // The read-only index of the previous runtime still answers most meaning queries
    // (24k documents, 310k chunks on the reference profile). Without a resident
    // snapshot every query re-read all its vectors from SQLite: seconds warm, far
    // more after idle. The snapshot uses the same bounded budget as the current
    // index and is released with the other search caches after 5 idle minutes.
    internal const long LegacySearchCacheBytes=128L*1024*1024;
    static SemanticStore OpenLegacySearchStore(string path)=>new(path,LegacySearchCacheBytes,readOnly:true);
    bool InSemanticScope(string path)=>InSemanticScope(path,settings.SemanticScope);
    static bool InSemanticScope(string path,string scope)=>SemanticScopePolicy.Contains(path,scope==SemanticScopes.Documents);
    static readonly TimeSpan AutomaticNameBudget=TimeSpan.FromMinutes(10);
    Task IndexSemantic()=>backendActivities.RunAsync(IndexSemanticCore);
    async Task IndexSemanticCore()
    {
        if(!SemanticEnabled())return;if(semanticBusy||queryBusy||checkingSemanticProfile){Notify(UiText.Get(UiStrings.IndexingTaskQueryVerification));return;}
        if(!await EnsureIndexReady())return;if(exiting||semanticBusy||queryBusy||checkingSemanticProfile)return;
        using var engineScope=engineContext.Begin(SemanticEngineOperation.Index,ConfiguredEngineOptions);
        string passScope=settings.SemanticScope;bool passAutomatic=automaticSemanticRunning,passEconomic=settings.SemanticMode==SemanticModes.Economy;
        var passMedia=System.Text.Json.JsonSerializer.Deserialize<MediaOptions>(System.Text.Json.JsonSerializer.Serialize(settings.Media))!;
        if(settings.SemanticAutomaticPaused){settings.SemanticAutomaticPaused=false;settings.Save();}
        automaticSemanticFailed=false;
        // Resuming by hand clears the failures that stopped automatic indexing.
        if(!passAutomatic)automaticWork.ClearFailures();
        mediaProcessed=mediaPlanned=mediaEmpty=mediaCurrent=0;mediaProcessing=false;semanticPassFailed=false;
        plannedProfile=null;passUsedEngine=false;
        semanticBusy=true;semanticPaused=false;semanticTotal=0;semanticCancellation=new();var token=semanticCancellation.Token;
        semanticDone=fragmentDone=fragmentTotal=semanticErrors=measuredBatches=semanticAlreadySaved=fragmentRestored=semanticDeferred=0;secondsPerFragment=0;fragmentEncoded=fragmentReused=fragmentGlobalReused=fragmentBatchReused=semanticProgressiveWaiting=semanticLastMicrobatch=0;semanticReadMs=semanticLoadMs=semanticEncodeMs=semanticSaveMs=0;semanticError="";semanticElapsed.Restart();semanticStatus=UiText.Get(UiStrings.PreparingFilePlan);UpdateStatus();
        // Suspend-resume registration also reports Modern Standby, which never reached
        // SystemEvents.PowerModeChanged: that time was counted as unobserved.
        void PowerChanged(bool suspended)
        {
            semanticSuspended=suspended;
            try{UpdateSemanticResourceMode();}catch(Exception ex){RecordSemanticProgress(()=>semanticResourceReport="No se pudo persistir transición de energía: "+ex.Message);}
        }
        SuspendResumeNotification? power=null;bool namesLeft=true;
        try
        {
            int pauseRevision=semanticPauseRevision;
            var graph = await Task.Run(()=>store.WorkGraph,token);
            semanticGraph=graph;
            semanticResources=await Task.Run(()=>new SemanticResourceSession(graph),token);
            bool savedPause=await Task.Run(()=>graph.Paused,token);
            if(pauseRevision==semanticPauseRevision)semanticPaused=savedPause;
            else await PersistSemanticPause(graph,semanticPaused);
            power=SuspendResumeNotification.Register(PowerChanged);
            await WaitForIndexTurn(token);
            // An automatic pass often finds nothing to do: the model starts only if something has to be read.
            var engine=passAutomatic?KnownEngine():null;
            if(engine is null)engine=await StartEngineAsync(token);else plannedProfile=engine.Info.Profile;
            var metadata=engine.Info;await CheckResourceBudget(token);var profile=metadata.Profile;semanticVerifiedProfile=profile;var vectorStore=await StoreForAsync(engine.StorePath,engine.Options.Key);
            var embeddingCache=await Task.Run(()=>new SemanticEmbeddingCache(engine.StorePath),token);
            var dispatcher = new DurableWorkDispatcher(graph);
            var processor = await Task.Run(()=>new SemanticDocumentProcessor(store, vectorStore, jobs: null, embeddingCache, profile, SemanticModelContract.Dimension),token);
            await using var epochCommitter = !passEconomic
                ? new SemanticEpochCommitter(store, vectorStore, jobStore: null, embeddingCache, graph)
                : null;
            var options = new SemanticDocumentOptions(Automatic: passAutomatic,Economic: passEconomic,BoundedQuantum: true,EpochCommitter: epochCommitter);
            var preparation=await new TextWorkPlanner(store,vectorStore,jobs: null,embeddingCache,graph).PrepareAsync(
                new(profile,metadata.Dimension,passScope==SemanticScopes.Documents,options,semanticResources.Budget),dispatcher,token,liveCache:textPlanLiveCache);
            if(!preparation.Recovery.SweepComplete||preparation.Reconciliation?.DeferredPages>0)RequestAutomaticSemantics();ReportRelocation(preparation.Relocation);
            semanticTotal=preparation.Documents;semanticDone=preparation.Current+preparation.Unavailable;semanticDeferred=preparation.Unavailable;
            semanticAlreadySaved=preparation.Current;fragmentTotal=preparation.Fragments;fragmentRestored=preparation.Restored;
            semanticJobReport=await Task.Run(graph.Report);
            semanticStatus=preparation.Pending==0?UiText.Get(UiStrings.SavedIndexUpDate):UiText.Get(UiStrings.ContinuingPendingWorkFiles,semanticAlreadySaved,fragmentRestored);UpdateStatus();
            NativeMediaPass? mediaPass = null;
            bool mediaPreparationPending = false;
            try
            {
                var mediaPreparation = await PrepareNativeMedia(profile, graph, dispatcher, passMedia, passScope, passAutomatic, token);
                mediaPass = mediaPreparation.Pass; mediaPreparationPending = mediaPreparation.Pending;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (SemanticResourceBudgetException) { throw; }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or System.Text.Json.JsonException or OperationCanceledException)
            {
                mediaPreparationPending = true;
                nativeMediaWarning = StatusText.WithSuffix(UiStrings.MediaPreparationFailed, ex.Message);
                nativeMediaReport = nativeMediaWarning;
                int unavailable = Math.Max(0, mediaPlanned - mediaCurrent);
                semanticDeferred += unavailable; semanticDone += unavailable;
                UpdateStatus();
            }
            await using var coalescer=!passEconomic
                ?new EmbeddingCoalescer(async(combined,batchToken)=>
                {
                    var session=await IndexWorker(batchToken).ConfigureAwait(false);
                    var values=await session.Embed(combined,"document",batchToken).ConfigureAwait(false);
                    if(session.ActiveProfile!=profile)throw new InvalidDataException("El perfil del lote no coincide con el perfil de la pasada.");
                    return values;
                },maxBatchInputs:SemanticResourceBudget.MaxCoalescedBatchInputs,maxBatchBytes:SemanticResourceBudget.MaxCoalescedBatchBytes,flushDelay:TimeSpan.FromMilliseconds(25),maxBatchInputsProvider:()=>Math.Clamp(semanticWorker?.RecommendedMaxSequences??engine.MaxSequences,8,SemanticResourceBudget.MaxCoalescedBatchInputs))
                :null;
            long lastJobReportStamp=Stopwatch.GetTimestamp();
            int jobReportInFlight=0;
            async Task MaybeRefreshJobReportAsync(CancellationToken reportToken)
            {
                if(Stopwatch.GetElapsedTime(Interlocked.Read(ref lastJobReportStamp))<JobReportRefreshInterval)return;
                if(Interlocked.CompareExchange(ref jobReportInFlight,1,0)!=0)return;
                try
                {
                    string report=await Task.Run(graph.Report,reportToken).ConfigureAwait(false);
                    Interlocked.Exchange(ref lastJobReportStamp,Stopwatch.GetTimestamp());
                    RecordSemanticProgress(()=>semanticJobReport=report);
                }
                finally{Volatile.Write(ref jobReportInFlight,0);}
            }
            async Task<WorkUnitOutcome> ExecuteUnit(WorkDispatch selected,bool continuing,CancellationToken unitToken)
            {
                unitToken.ThrowIfCancellationRequested();
                var doc = selected.Work.Binding!.Document;
                string workSource = selected.Work.Source;
                if (selected.Route == WorkDispatchRoute.Media)
                {
                    if (mediaPass is null) return new(WorkUnitState.Deferred);
                    mediaProcessing=true;
                    MediaUnitState mediaState;
                    try { mediaState = await IndexNativeMediaUnit(mediaPass, doc, token).ConfigureAwait(false); }
                    finally { mediaProcessing=false; }
                    if (mediaState == MediaUnitState.Partial)return new(WorkUnitState.Partial);
                    await MaybeRefreshJobReportAsync(token).ConfigureAwait(false);
                    RecordSemanticProgressAndStatus(()=>
                    {
                        if (mediaState is MediaUnitState.Changed or MediaUnitState.Deferred)semanticDeferred++;
                        semanticDone++; mediaProcessed++;
                    });
                    return new(mediaState switch
                    {
                        MediaUnitState.Committed=>WorkUnitState.Committed,MediaUnitState.Changed=>WorkUnitState.Changed,
                        MediaUnitState.Failed=>WorkUnitState.Failed,_=>WorkUnitState.Deferred
                    });
                }
                int lastAdvanced=0,lastReused=0,lastEncodedCount=0,lastCacheHits=0,lastDuplicateHits=0,lastEncodedForRate=0;
                double lastLoadMs=0,lastEncodeMs=0,lastSaveMs=0;
                var host=new SemanticDocumentHost
                {
                    Wait=(ct,check)=>WaitForIndexTurn(ct,check,yieldOnPause:true,inference:true),ShouldYield=()=>semanticPaused||semanticSuspended,CheckBudget=CheckResourceBudget,Budget=semanticResources.Budget,
                    ObserveBody=semanticResources.ObserveBody,ObserveBatch=semanticResources.ObserveBatch,
                    Encode=async(texts,ct)=>
                    {
                        var session=await IndexWorker(ct).ConfigureAwait(false);
                        var batch=await SemanticBatchEncoder.EncodeAsync(embeddingCache,profile,SemanticModelContract.Dimension,texts,async(missing,cancellation)=>
                        {
                            if(coalescer is not null)
                                return await coalescer.SubmitAsync(missing,cancellation).ConfigureAwait(false);
                            var values=await session.Embed(missing,"document",cancellation).ConfigureAwait(false);
                            if(session.ActiveProfile!=profile)throw new InvalidDataException("El perfil del lote no coincide con el perfil de la pasada.");
                            return values;
                        },ct,coalescer is null?null:coalescer.PauseProducer).ConfigureAwait(false);
                        return new(batch,batch.EncodedInputs>0?session.LastLoadMilliseconds:0,batch.EncodedInputs>0?session.LastEncodeMilliseconds:0,session.LastBatchSize,session.LastWasCalibration);
                    },
                    Progress=p=>RecordSemanticProgressAndStatus(()=>
                    {
                        if(p.Phase=="prepared"&&!continuing)fragmentTotal+=p.Total-ChunkCount(doc.Characters);
                        fragmentDone+=p.Advanced-lastAdvanced;lastAdvanced=p.Advanced;
                        fragmentReused+=p.Reused-lastReused;lastReused=p.Reused;
                        fragmentEncoded+=p.Encoded-lastEncodedCount;lastEncodedCount=p.Encoded;
                        fragmentGlobalReused+=p.CacheHits-lastCacheHits;lastCacheHits=p.CacheHits;
                        fragmentBatchReused+=p.DuplicateHits-lastDuplicateHits;lastDuplicateHits=p.DuplicateHits;
                        semanticLoadMs+=p.LoadMs-lastLoadMs;lastLoadMs=p.LoadMs;
                        semanticEncodeMs+=p.EncodeMs-lastEncodeMs;lastEncodeMs=p.EncodeMs;
                        semanticSaveMs+=p.SaveMs-lastSaveMs;lastSaveMs=p.SaveMs;
                        if(p.Encoded>0)semanticLastMicrobatch=p.Microbatch;
                        if(p.Phase=="encoded"&&p.Encoded>lastEncodedForRate)
                        {
                            int inputs=p.Encoded-lastEncodedForRate;
                            if(measuredBatches++>0&&!p.Calibration){double rate=p.BatchSeconds/inputs;secondsPerFragment=secondsPerFragment==0?rate:secondsPerFragment*.75+rate*.25;}
                            lastEncodedForRate=p.Encoded;
                        }
                        semanticStatus=p.Phase=="publishing"?UiText.Get(UiStrings.Saving)+doc.Title:UiText.Get(UiStrings.ProcessingFragment,doc.Title,Math.Min(p.Completed+1,p.Total),p.Total);
                        lastSemanticActivity=semanticLastUse=DateTime.UtcNow;
                    })
                };
                var execution=await ExecuteTextUnitAsync(new TextUnitExecutor(store,processor,graph),selected,continuing,options,host,unitToken).ConfigureAwait(false);
                if(execution.Outcome.State==WorkUnitState.Replaced)
                {
                    RecordSemanticProgress(()=>semanticReadMs+=execution.ReadMilliseconds);
                    return execution.Outcome;
                }
                if(execution.Failure is {} error)
                {
                    RecordSemanticProgressAndStatus(()=>
                    {
                        semanticReadMs+=execution.ReadMilliseconds;
                        semanticErrors++;semanticDone++;semanticError=error.Message;FailureLog.Record(error,"semantic-unit");
                        semanticStatus=UiText.Get(UiStrings.FilePendingDueError)+doc.Title;
                    });
                    return execution.Outcome;
                }
                if(execution.Result is {State:SemanticDocumentState.Partial} partial)
                {
                    RecordSemanticProgressAndStatus(()=>
                    {
                        semanticReadMs+=execution.ReadMilliseconds;
                        semanticStatus=UiText.Get(UiStrings.ProgressSavedFirstFragments,doc.Title,partial.Completed);
                    });
                    return execution.Outcome;
                }
                await MaybeRefreshJobReportAsync(unitToken).ConfigureAwait(false);
                if(execution.Outcome.State==WorkUnitState.Committed)
                {
                    textPlanLiveCache.MarkCommitted(doc.Path);
                }
                RecordSemanticProgressAndStatus(()=>
                {
                    semanticReadMs+=execution.ReadMilliseconds;
                    if(execution.Outcome.State==WorkUnitState.Committed)semanticError="";
                    if(execution.Outcome.State is WorkUnitState.Changed or WorkUnitState.Deferred)
                    {semanticStatus=UiText.Get(UiStrings.FileChangedDeferredWithout)+doc.Title;semanticDeferred++;}
                    semanticDone++;
                });
                return execution.Outcome;
            }
            var passCoordinator=new WorkPassCoordinator(graph,dispatcher,automaticWork);
            var passOptions=passAutomatic
                ? new WorkPassOptions(4096, TimeSpan.FromMinutes(15), DispatchLanePolicy.TextFirst)
                : WorkPassOptions.Manual with { LanePolicy = DispatchLanePolicy.TextFirst };
            var passResult=await passCoordinator.RunAsync(passOptions,new WorkPassHost
            {
                Wait=ct=>WaitForIndexTurn(ct),
                CanExecute=()=>CaptureIndexActivity().CanExecute,
                Execute=ExecuteUnit,
                Progress=p=>RecordSemanticProgress(()=>semanticProgressiveWaiting=p.TextContinuing),
                Coalescer=coalescer
            },token);
            // Back to the window's thread: what follows tells the user how the pass ended. Left on a pool
            // thread, the notice threw, and a finished pass was recorded as failed and its model unloaded.
            if(epochCommitter is not null)await epochCommitter.FlushAsync(token);
            semanticJobReport=await Task.Run(graph.Report,token);
            semanticDeferred+=passResult.Blocked;semanticDone+=passResult.Blocked;
            if(mediaPreparationPending)RetryAutomaticSemantics();
            if (mediaPass is not null) UpdateNativeMediaPass(mediaPass);
            // Names go last, once the text is in: a small vector per file, also for an index made before they existed.
            if(engine.Options.Native)
            {
                namesLeft=false;
                var names=await SemanticNamePass.RunAsync(vectorStore,profile,SemanticModelContract.Dimension,async(texts,ct)=>
                {
                    var session=await IndexWorker(ct).ConfigureAwait(false);
                    var values=await session.Embed(texts,"similarity",ct).ConfigureAwait(false);
                    if(session.ActiveProfile!=profile)throw new InvalidDataException("El perfil del lote no coincide con el perfil de la pasada.");
                    return values;
                },async ct=>{await WaitForIndexTurn(ct,inference:true).ConfigureAwait(false);await CheckResourceBudget(ct).ConfigureAwait(false);},
                (done,all)=>RecordSemanticProgressAndStatus(()=>{semanticStatus=UiText.Get(UiStrings.ReadingFileNames,done,all);lastSemanticActivity=semanticLastUse=DateTime.UtcNow;}),
                passAutomatic?AutomaticNameBudget:null,token);
                if(names.Remaining>0){namesLeft=true;RecordSemanticProgress(RequestAutomaticSemantics);}
            }
            // Hours of reading on the wall leave a large index ready; on battery, the next search does it.
            if(passUsedEngine&&SemanticPower.OnBattery()!=true)_=backendActivities.RunAsync(()=>Task.Run(()=>vectorStore.PrepareLargeIndex(profile,SemanticModelContract.Dimension)));
            semanticStatus=mediaPreparationPending?UiText.Get(UiStrings.PassCompletedFilesSaved,semanticDone-semanticDeferred-semanticErrors):automaticSemanticRunning&&automaticSemanticRequested?UiText.Get(UiStrings.BatchSavedFileTasks,Percentage(semanticDone,semanticTotal)):semanticDeferred>0?UiText.Get(UiStrings.PassCompletedSavedFiles,semanticDone-semanticErrors-semanticDeferred,semanticDeferred):UiText.Get(UiStrings.SemanticIndexReadyFiles,semanticDone,semanticTotal,semanticErrors);if(!automaticSemanticRunning)Notify(semanticStatus);
        }
        catch(OperationCanceledException){semanticStatus=UiText.Get(UiStrings.TaskStoppedSavedDocuments);Notify(semanticStatus);}
        catch(SemanticResourceBudgetException ex)
        {
            // Not a pass error: the worker was released at a safe boundary and confirmed
            // progress is kept. Marking it failed left automatic indexing off until resume.
            semanticError=ex.Message;semanticStatus=ex.Message;automaticWork.ResourceStopped();
        }
        catch(Exception ex){semanticPassFailed=true;semanticError=ex.Message;_=FailureLog.Record(ex,"semantic-pass");semanticStatus=UiText.Get(UiStrings.SemanticErrorSeeDiagnostics);Notify(ex.Message);}
        finally
        {
            power?.Dispose();
            semanticSuspended=false;
            var activeGraph=semanticGraph;semanticGraph=null;
            try
            {
                try{await semanticPausePersistence;}catch(Exception ex){semanticError=UiText.Get(UiStrings.CouldNotSavePause)+ex.Message;}
                if(semanticResources is not null){await semanticResources.DisposeAsync();semanticResourceReport=semanticResources.Report();}
                if(activeGraph is not null)semanticJobReport=await Task.Run(activeGraph.Report);
            }
            catch(Exception ex){semanticResourceReport="No se pudo completar telemetría durable: "+ex.Message;}
            finally{semanticResources=null;}
            engineScope.Dispose();
            semanticElapsed.Stop();if(passUsedEngine)semanticLastUse=DateTime.UtcNow;plannedProfile=null;semanticBusy=false;semanticPaused=false;
            semanticCancellation.Dispose();semanticCancellation=null;
            // Index completion is not model inactivity. Keep the verified session
            // through the existing idle grace; explicit pause/error/exit can retire it.
            await FinishSemanticPassModel(passAutomatic&&passUsedEngine&&!semanticPassFailed&&!namesLeft&&semanticDone>=semanticTotal);UpdateStatus();
        }
    }
    async Task SemanticSearch(string query)
    {
        if(!SemanticEnabled())return;if(queryBusy){Notify(UiText.Get(UiStrings.SemanticQueryAlreadyActive));return;}
        using var session=searchCoordinator.Begin();searchRevision=session.Revision;BrandMascot.SearchBegin(searchRevision,ExpandingCurrentResults);
        var root=RootFilter.SelectedIndex>0?RootFilter.SelectedItem as string:null;
        var queryPlan=SearchQuery.Parse(QueryBox.Text.Trim());var callerToken=session.Token;
        static long Now()=>System.Diagnostics.Stopwatch.GetTimestamp();
        var watch=System.Diagnostics.Stopwatch.StartNew();
        var timingRun=searchTiming.BeginRun(Now());
        var outcome=SearchOutcome.Cancelled;
        int? candidates=null;
        try
        {
            if(!await EnsureIndexReady()||!session.IsCurrent)return;
            bool firstPublished=false;
            BarGlow.Progress=0;
            var hits=await MeasureSearch(SearchStage.Semantic,()=>FindSemanticHitsForView(query,root,callerToken,queryPlan,session,documentResultLimit,textReady:partial=>
            {
                if(exiting||partial.Count==0)return;
                if(session.TryPublish(SearchPublicationStage.SemanticText,()=>
                {
                    BrandMascot.SearchPublished(session.Revision,partial.Count,true,false);semanticResultsVisible=true;scroller?.Stop();var view=new ListCollectionView(partial.Select(h=>new ResultItem(h.Hit,ResultGroups.ByMeaning)).ToList());view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));Results.ItemsSource=view;if(partial.Count>0)Results.SelectedIndex=0;UpdateMoreResults(partial.Count,true);EmptyState.Visibility=Visibility.Collapsed;
                }))
                {
                    if(!firstPublished){firstPublished=true;timingRun.FirstPublished(Now());}
                }
            }));
            var personalized=await ApplyQueryAffinityAsync(query,hits.Select(h=>h.Hit).ToArray(),callerToken);
            if(exiting||!session.TryPublish(SearchPublicationStage.Complete,()=>
            {
                BrandMascot.SearchPublished(session.Revision,hits.Count,true,true);semanticResultsVisible=true;scroller?.Stop();var view=new ListCollectionView(personalized.Select(h=>new ResultItem(h,ResultGroups.ByMeaning)).ToList());view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));Results.ItemsSource=view;if(hits.Count>0)Results.SelectedIndex=0;UpdateMoreResults(hits.Count,true);EmptyState.Visibility=hits.Count==0?Visibility.Visible:Visibility.Collapsed;
            }))return;
            if(!firstPublished)timingRun.FirstPublished(Now());
            timingRun.Completed(Now());
            if(BarGlow.TakeLit())DeliverAnswer();
            candidates=hits.Count;
            outcome=SearchOutcome.Completed;
            RegisterSemanticViewRefresh(session,true,documents=>
            {
                var selected=(Results.SelectedItem as ResultItem)?.Hit.Path;
                var view=new ListCollectionView(documents.Select(h=>new ResultItem(h,ResultGroups.ByMeaning)).ToList());
                view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));Results.ItemsSource=view;
                Results.SelectedItem=view.Cast<ResultItem>().FirstOrDefault(h=>h.Hit.Path==selected)??view.Cast<ResultItem>().FirstOrDefault();
                EmptyState.Visibility=documents.Count==0?Visibility.Visible:Visibility.Collapsed;
            });
            session.Complete(SearchOutcome.Completed);
        }
        catch(OperationCanceledException){outcome=SearchOutcome.Cancelled;if(!exiting&&session.IsCurrent)Notify(UiText.Get(UiStrings.QueryCancelled));}
        catch(Exception ex){outcome=SearchOutcome.Failed;if(exiting||!session.IsCurrent)return;session.Complete(SearchOutcome.Failed);BrandMascot.SearchFailed(session.Revision);semanticError=ex.Message;Notify(ex.Message);}
        finally
        {
            BarGlow.Progress=null;
            BrandMascot.FinishSearchAnimation(session.Revision);
            session.Complete(outcome);
            searchTelemetry.Record(SearchStage.Interactive,timingRun.DebounceMs+watch.Elapsed.TotalMilliseconds,candidates,outcome);
            searchTelemetry.RecordTiming(
                timingRun.IsTyped?SearchTimingScope.Typed:SearchTimingScope.Internal,
                outcome,
                timingRun.DebounceMs,
                timingRun.WorkLauncherMs,
                timingRun.WorkFirstMs,
                timingRun.WorkLocalFirstMs,
                timingRun.WorkCompleteMs,
                candidates);
            SaveSearchTelemetry();
        }
    }
    // Kept for the existing nonvisual Windows acceptance probes. A probe does
    // not acquire ownership of the visible query or retain a view continuation.
    Task<List<SemanticHit>> FindSemanticHits(string query,string? root,CancellationToken caller)
    {var plan=SearchQuery.Parse(query);return backendActivities.RunAsync(()=>FindSemanticHitsCore(plan.Text,root,caller,plan,null));}
    Task<List<SemanticHit>> FindSemanticHitsForView(string query,string? root,CancellationToken caller,SearchQuery queryPlan,SearchCoordinator.SearchSession session,int resultLimit=100,Action<IReadOnlyList<SemanticHit>>? textReady=null)=>backendActivities.RunAsync(()=>FindSemanticHitsCore(query,root,caller,queryPlan,session,textReady,resultLimit));
    Task<List<SemanticHit>> FindSemanticHitsProgressive(string query,string? root,CancellationToken caller,SearchQuery queryPlan,Action<IReadOnlyList<SemanticHit>> textReady,SearchCoordinator.SearchSession session,int resultLimit=100)=>backendActivities.RunAsync(()=>FindSemanticHitsCore(query,root,caller,queryPlan,session,textReady,resultLimit));
    async Task<List<SemanticHit>> FindSemanticHitsCore(string query,string? root,CancellationToken caller,SearchQuery queryPlan,SearchCoordinator.SearchSession? session,Action<IReadOnlyList<SemanticHit>>? textReady=null,int resultLimit=100)
    {
        await semanticQueryGate.WaitAsync(caller);
        lastInteractiveSemanticUse=DateTime.UtcNow;
        using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(caller);
        using var engineScope=engineContext.Begin(SemanticEngineOperation.Query,ConfiguredEngineOptions);
        var queryMedia=System.Text.Json.JsonSerializer.Deserialize<MediaOptions>(System.Text.Json.JsonSerializer.Serialize(settings.Media))!;
        string queryScope=settings.SemanticScope;
        queryCancellation=cancellation;var token=cancellation.Token;queryBusy=true;BarGlow.SetSearching(true);UpdateStatus();
        Task<SemanticEligibilitySnapshot>? eligibilityTask=null;
        Task<List<SemanticHit>>? primarySearchTask=null,legacySearchTask=null,mediaSearchTask=null;
        static void ObserveFault(Task task)=>_=task.ContinueWith(t=>_=t.Exception,TaskContinuationOptions.OnlyOnFaulted);
        try
        {
            var watch=Stopwatch.StartNew();var stageWatch=Stopwatch.StartNew();semanticQueryStages.Clear();
            int stagesDone=0;
            void Stage(string name){semanticQueryStages[name]=stageWatch.Elapsed.TotalMilliseconds;stageWatch.Restart();stagesDone++;if(BarGlow.Progress is not null)BarGlow.Progress=stagesDone/9.0;}
            var querySession=await ReadyWorker(token);
            var engineStart=querySession.InfoForQuery(token);ReadVectorsAhead(querySession,engineStart);
            var info=await engineStart;Stage("engine_ready");
            var profile=info.Profile;var vectorStore=await SessionVectorsAsync(querySession);
            int ipcMarker=profile.IndexOf("|ipc-b11671-",StringComparison.Ordinal);
            string? legacyProfile=ipcMarker>=0?profile[..ipcMarker]:null;
            string? legacyPath=legacyProfile is null?null:SemanticEngineSession.NativeStorePath(ScoutSettings.DataDirectory,legacyProfile);
            if(await Task.Run(vectorStore.Count,token)==0&&(legacyPath is null||!File.Exists(legacyPath))&&(!CurrentEngineOptions.Native||!File.Exists(NativeMediaStorePath)))return [];
            Stage("load");semanticQueryLoadMs=watch.Elapsed.TotalMilliseconds;watch.Restart();
            // Cache only query vectors, with the verified model profile in the key.
            // File edits invalidate document eligibility, not the meaning of a query.
            // Eligibility reads only the catalog: overlap it with the query embedding.
            eligibilityTask=Task.Run(()=>store.CreateSemanticEligibility(token),token);
            ObserveFault(eligibilityTask);
            string effectiveQuery=!string.IsNullOrWhiteSpace(queryPlan.Text)?queryPlan.Text:query;
            var queryRequest=new SearchDocumentRequest(effectiveQuery,root,queryPlan);
            string embeddingKind=queryRequest.EmbeddingKind,key=queryRequest.QueryVectorKey(profile);
            bool useNativeMedia=CurrentEngineOptions.Native&&queryMedia.NativeMultimodalEnabled;
            string mediaKey=profile+"\nmedia-similarity-v1\n"+effectiveQuery;
            float[]? cachedMediaVector=null;
            bool hasCachedMediaVector=useNativeMedia&&recentQueryVectors.TryGetValue(mediaKey,out cachedMediaVector);
            bool hasMediaStore=useNativeMedia&&File.Exists(NativeMediaStorePath);
            if(!recentQueryVectors.TryGetValue(key,out var vector))
            {
                if(hasMediaStore&&!hasCachedMediaVector)
                {
                    // Single IPC + single GPU batch: encode the prefixed text query and the unprefixed
                    // cross-modal similarity query together in one round-trip.
                    var textKind=embeddingKind=="code"?EmbeddingInputKind.CodeQuery:EmbeddingInputKind.SearchQuery;
                    string preparedTextPrompt=EmbeddingText.Prepare(effectiveQuery,textKind);
                    var dual=await querySession.Embed([preparedTextPrompt,effectiveQuery],"similarity",token);
                    vector=dual[0];
                    cachedMediaVector=dual[1];
                    hasCachedMediaVector=true;
                    if(recentQueryVectors.Count>=128)recentQueryVectors.Remove(recentQueryVectors.Keys.First());
                    recentQueryVectors[mediaKey]=cachedMediaVector;
                }
                else
                {
                    vector=(await querySession.Embed([effectiveQuery],embeddingKind,token))[0];
                }
                if(recentQueryVectors.Count>=128)recentQueryVectors.Remove(recentQueryVectors.Keys.First());
                recentQueryVectors[key]=vector;
            }
            else if(hasMediaStore&&!hasCachedMediaVector)
            {
                cachedMediaVector=(await querySession.Embed([effectiveQuery],"similarity",token))[0];
                if(recentQueryVectors.Count>=128)recentQueryVectors.Remove(recentQueryVectors.Keys.First());
                recentQueryVectors[mediaKey]=cachedMediaVector;
                hasCachedMediaVector=true;
            }
            Stage("embedding");semanticQueryEncodeMs=watch.Elapsed.TotalMilliseconds;watch.Restart();
            var eligibility=await eligibilityTask;Stage("eligibility");
            if(session is null)
            {
                var relocationGraph=await Task.Run(()=>store.WorkGraph,token);
                ReportRelocation(await vectorStore.RelocateExactMovesAsync(store,profile,info.Dimension,relocationGraph,token));
            }
            var admits=FileUse.Meant(query,queryPlan.HasFilters,eligibility.CanAdmit,path=>eligibility.TryGetDocument(path,out var known)?known.Root:null);
            Stage("relocation");
            bool needsFilter=queryPlan.HasFilters||queryScope==SemanticScopes.Documents;
            IReadOnlyCollection<IndexedDocument> liveDocs=needsFilter
                ? eligibility.Documents.Where(d=>queryPlan.Matches(d)&&InSemanticScope(d.Path,queryScope)).ToArray()
                : eligibility.Documents;
            long? preCapturedRepairVersion=null;
            // Overlap primary text, legacy text, and native media scans across independent stores
            // while keeping legacySearchStores strictly on WPF.
            primarySearchTask=Task.Run(()=>
            {
                var current=vectorStore.CurrentPaths(liveDocs,profile);
                return vectorStore.Search(vector,profile,info.Dimension,root,token,current,limit:resultLimit,canAdmit:admits);
            },token);
            ObserveFault(primarySearchTask);
            var mediaIntent=MediaQuery.DetectIntent(query,queryPlan);
            if(hasCachedMediaVector&&hasMediaStore)
            {
                preCapturedRepairVersion=mediaRepairVersion;
                bool wantsAudio=MediaQuery.WantsAudio(query);
                mediaSearchTask=Task.Run(()=>FindNativeMedia(cachedMediaVector!,profile,root,token,queryMedia,queryScope,wantsAudio,vector,queryPlan,resultLimit,mediaIntent),token);
                ObserveFault(mediaSearchTask);
            }
            if(legacyProfile is not null&&legacyPath is not null&&File.Exists(legacyPath))
            {
                var legacy=await LegacySearchStoreAsync(legacyPath,token);
                legacySearchTask=Task.Run(()=>
                {
                    var legacyCurrent=legacy.CurrentPaths(liveDocs,legacyProfile);
                    return legacy.Search(vector,legacyProfile,info.Dimension,root,token,legacyCurrent,limit:resultLimit,canAdmit:admits);
                },token);
                ObserveFault(legacySearchTask);
            }
            var hits=await primarySearchTask;
            if(legacySearchTask is not null)
            {
                var oldHits=await legacySearchTask;
                var preferred=hits.Select(h=>h.Hit.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                hits=MediaQuery.Interleave(hits,oldHits.Where(h=>!preferred.Contains(h.Hit.Path)).ToArray(),resultLimit);
            }
            Stage("text_search");
            if(vectorStore.LastSearchTiming is {} detail)
            {
                semanticQueryStages["text_snapshot"]=detail.SnapshotMs;semanticQueryStages["text_scoring"]=detail.ScoringMs;
                semanticQueryStages["text_sorting"]=detail.SortingMs;semanticQueryStages["text_access"]=detail.AccessMs;semanticQueryStages["text_details"]=detail.DetailsMs;
            }
            if(vectorStore.LastSnapshotTiming is {} snapshotTiming)
            {
                semanticQueryStages["snapshot_count"]=snapshotTiming.VectorCountMs;semanticQueryStages["snapshot_read"]=snapshotTiming.VectorsMs;
            }
            hits=await Task.Run(()=>
            {
                var candidates=new List<(SemanticHit Hit,IndexedDocument Doc)>(hits.Count);
                foreach(var h in hits)
                {
                    if(eligibility.TryGetDocument(h.Hit.Path,out var doc)&&doc is not null&&(!needsFilter||(queryPlan.Matches(doc)&&InSemanticScope(doc.Path,queryScope))))
                        candidates.Add((h,doc));
                }
                if(candidates.Count==0)return new List<SemanticHit>();
                var current=SemanticStore.FilterCurrentBatch(store,candidates.Select(c=>c.Doc).ToArray(),token);
                return candidates
                    .Where(c=>current.Contains(c.Doc.Path))
                    .Select(c=>c.Hit.Hit.StampUtcTicks>0?c.Hit:c.Hit with{Hit=c.Hit.Hit with{StampUtcTicks=c.Doc.Stamp}})
                    .ToList();
            },token);
            Stage("text_revalidation");
            token.ThrowIfCancellationRequested();textReady?.Invoke(hits);
            // Cross-modal similarity uses unprefixed text, as in the model's
            // multimodal contract. The asymmetric document-search prompt is a
            // different query representation and must not be reused here.
            var mediaVector=vector;
            long repairVersion;
            List<SemanticHit> mediaHits;
            if(mediaSearchTask is not null)
            {
                mediaVector=cachedMediaVector!;
                repairVersion=preCapturedRepairVersion!.Value;
                Stage("media_embedding");
                mediaHits=await mediaSearchTask;
                Stage("media_search");
            }
            else
            {
                if(useNativeMedia)
                {
                    if(hasCachedMediaVector)mediaVector=cachedMediaVector!;
                    else
                    {
                        mediaVector=(await querySession.Embed(new[]{effectiveQuery},"similarity",token))[0];
                        if(recentQueryVectors.Count>=32)recentQueryVectors.Remove(recentQueryVectors.Keys.First());
                        recentQueryVectors[mediaKey]=mediaVector;
                    }
                }
                repairVersion=mediaRepairVersion;
                Stage("media_embedding");
                mediaHits=await Task.Run(()=>FindNativeMedia(mediaVector,profile,root,token,queryMedia,queryScope,MediaQuery.WantsAudio(query),vector,queryPlan,resultLimit,mediaIntent),token);
                Stage("media_search");
            }
            hits=MediaQuery.Interleave(hits,mediaHits,mediaIntent,resultLimit);
            token.ThrowIfCancellationRequested();
            if(session is {IsCurrent:true}&&useNativeMedia&&FindMediaTools() is {} replayTools&&File.Exists(NativeMediaStorePath))
                semanticViewRefresh=new(session,new SavedSemanticQuery(new SearchDocumentRequest(query,root,queryPlan){ResultLimit=resultLimit},profile,info.Dimension,vector,
                    NativeMediaProfile(profile,queryMedia,replayTools),mediaVector),vectorStore,CurrentEngineOptions.Key,
                    QueryBox.Text.Trim(),mode,RootFilter.SelectedIndex,repairVersion,legacyPath,legacyProfile);
            semanticQueryScanMs=watch.Elapsed.TotalMilliseconds;
            var cacheState=vectorStore.SearchCacheState;semanticSnapshotBytes=cacheState.SnapshotBytes;semanticSnapshotBuilds=cacheState.SnapshotBuilds;semanticSnapshotHits=cacheState.CacheHits;semanticSnapshotRefreshes=vectorStore.SearchSnapshotRefreshes;
            return hits;
        }
        finally
        {
            // A failed or cancelled query must not leave overlapped catalog or store
            // reads running after the query has released its gate.
            if(eligibilityTask is {IsCompleted:false}||primarySearchTask is {IsCompleted:false}||legacySearchTask is {IsCompleted:false}||mediaSearchTask is {IsCompleted:false})
                cancellation.Cancel();
            engineScope.Dispose();
            queryBusy=false;BarGlow.SetSearching(false);queryCancellation=null;semanticLastUse=DateTime.UtcNow;semanticQueryGate.Release();UpdateStatus();
        }
    }
    string SemanticSummary()=>queryBusy?UiText.Get(UiStrings.SemanticSummarySearching):semanticBusy?(semanticPaused?UiText.Get(UiStrings.SemanticSummaryPaused):semanticTotal==0?semanticStatus:UiText.Get(UiStrings.SemanticSummaryBatch,Percentage(semanticDone,semanticTotal))):semanticStatus;
    string WindowMemoryReport()
    {
        static string Line(UiString text,WindowMemory memory,TimeSpan hiddenFor=default)=>UiText.Get(text,memory.Private/1048576.0,memory.Data/1048576.0,memory.Reserved/1048576.0,memory.Rest/1048576.0,memory.At.ToString("T"),hiddenFor.TotalMinutes);
        return Line(UiStrings.WindowMemoryNow,WindowMemory.Read())+(hiddenMemory is {} hidden?"\n"+Line(UiStrings.WindowMemoryHidden,hidden,hiddenMemoryAfter):"");
    }
    string SemanticDetails(string treeMemory)=>resourceProtectionReport+"\n"+semanticRelocationReport+"\n"+SemanticDetailsCore(treeMemory);
    string SemanticDetailsCore(string treeMemory)
    {
        var eta=semanticBusy&&!semanticPaused&&secondsPerFragment>0?Personalization.Duration(Math.Max(0,fragmentTotal-fragmentDone)*secondsPerFragment,UiText.Language):UiText.Get(UiStrings.SemanticEtaCalculatingUnavailable);
        string notStarted=UiText.Get(UiStrings.SemanticDetailNotStarted);
        string pendingText=UiText.Get(UiStrings.StatusTilePending);
        return SemanticSummary()+"\n\n"+
            UiText.Get(UiStrings.SemanticDetailsCounters,semanticAlreadySaved,fragmentRestored,semanticDeferred,semanticProgressiveWaiting,fragmentEncoded,fragmentReused,fragmentGlobalReused,fragmentBatchReused)+"\n"+
            (semanticResources?.Report()??semanticResourceReport)+"\n"+
            UiText.Get(UiStrings.SemanticDetailsPipeline,semanticJobReport,semanticStatus,semanticReadMs/1000,semanticLoadMs/1000,semanticEncodeMs/1000,semanticSaveMs/1000)+"\n"+
            UiText.Get(UiStrings.SemanticDetailsTiming,semanticLastMicrobatch,Personalization.Duration(semanticElapsed.Elapsed.TotalSeconds,UiText.Language),eta,(secondsPerFragment>0?(1/secondsPerFragment).ToString("F2"):"—"),semanticErrors)+"\n"+
            UiText.Get(UiStrings.SemanticDetailsConfig,lastSemanticActivity.ToLocalTime().ToString("T"),UiText.Display(settings.SemanticMode,SemanticModes.Label),UiText.Display(settings.SemanticScope,SemanticScopes.Label))+"\n\n"+
            UiText.Get(UiStrings.SemanticDetailsWorker,semanticWorker?.DeviceDescription??notStarted,semanticWorker?.PowerDescription??pendingText,semanticWorker?.Telemetry??UiText.Get(UiStrings.SemanticDetailWorkerUnloaded),lastWorkerReport,semanticWorker?.BackendDescription??settings.SemanticBackend,semanticWorker?.ActiveProfile??pendingText,(CurrentEngineOptions.Native?"EmbeddingGemma GGUF Q8 experimental":SemanticModelContract.Model),semanticStorePath??pendingText)+"\n"+
            UiText.Get(UiStrings.SemanticDetailsProcess,semanticWorker?.ProcessId?.ToString()??UiText.Get(UiStrings.SemanticDetailNotStartedPid),treeMemory,(semanticWorker?.MemoryBytes??0)/1048576.0,semanticWorker?.PythonPath??UiText.Get(UiStrings.SemanticDetailNotStartedPid),semanticError,semanticWorker?.LastDiagnostic??"—",Environment.WorkingSet/1048576.0)+"\n"+WindowMemoryReport();
    }
}
