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
    SemanticStore? semanticStore;SemanticEngineSession? semanticWorker;
    string? semanticStorePath,semanticStoreKey;
    string? semanticVerifiedProfile;
    CancellationTokenSource? semanticCancellation,queryCancellation;
    readonly SemaphoreSlim semanticQueryGate=new(1);
    readonly Dictionary<string,float[]> recentQueryVectors=new(StringComparer.Ordinal);
    double semanticQueryLoadMs,semanticQueryEncodeMs,semanticQueryScanMs;
    readonly Dictionary<string,double> semanticQueryStages=new();
    long semanticSnapshotBytes,semanticSnapshotBuilds,semanticSnapshotHits,semanticSnapshotRefreshes;
    string QueryRetrievalReport()=>$"Última consulta por significado: preparación {semanticQueryLoadMs:F0} ms · embedding {semanticQueryEncodeMs:F0} ms · recuperación y filtros {semanticQueryScanMs:F0} ms\nCaché de recuperación: {semanticSnapshotBytes/1048576.0:F1} MiB estimados · {semanticSnapshotBuilds} cargas · {semanticSnapshotRefreshes} actualizaciones parciales · {semanticSnapshotHits} reutilizaciones · máximo 100 documentos mostrados\nEtapas de la última consulta (ms, sin consultas ni rutas): "+string.Join(" · ",semanticQueryStages.Select(s=>$"{s.Key}: {s.Value:F0}"));
    bool semanticBusy,queryBusy,semanticPaused,semanticPassFailed;
    SemanticJobStore? semanticJobs;
    SemanticResourceSession? semanticResources;
    string semanticResourceReport="Sin sesión de recursos";
    string semanticJobReport="Sin cola abierta";
    string semanticRelocationReport="Reubicación semántica: sin comprobar";
    void ReportRelocation(SemanticRelocationReport report)
    {
        if(!report.Cached)semanticRelocationReport=$"Última comprobación de rutas: {report.MovedDocuments} documentos y {report.ReusedChunks} fragmentos reubicados sin inferencia · {report.SkippedDocuments} candidatos no reutilizados · {report.PendingDocuments} documentos parciales ({report.PendingChunks} fragmentos)";
    }
    volatile bool semanticSuspended;
    DateTime semanticLastUse=DateTime.UtcNow,lastSemanticActivity=DateTime.UtcNow;
    string semanticStatus="Sin tarea semántica",semanticError="";
    int semanticDone,semanticTotal,fragmentDone,fragmentTotal,semanticErrors,semanticAlreadySaved,fragmentRestored,semanticDeferred;
    double secondsPerFragment;int measuredBatches;
    int fragmentEncoded,fragmentReused,fragmentGlobalReused,fragmentBatchReused,semanticProgressiveWaiting,semanticLastMicrobatch;double semanticReadMs,semanticLoadMs,semanticEncodeMs,semanticSaveMs;
    readonly Stopwatch semanticElapsed=new();
    string lastWorkerReport="Sin sesión de modelo en esta ejecución";
    Task semanticRelease=Task.CompletedTask;
    void ReleaseWorker()
    {
        if(semanticWorker is null)return;
        var retired=semanticWorker;lastWorkerReport=retired.DeviceDescription+"\n"+retired.Telemetry;semanticWorker=null;
        // Process teardown can wait for native exit. Keep it off the WPF thread,
        // and gate the next model admission until retirement has completed.
        semanticRelease=Task.Run(retired.Dispose);
        // The bounded retrieval snapshot is independent of the model process.
        // Its own identity/revision/profile checks still govern reuse.
    }
    async Task FinishSemanticPassModel()
    {
        if(!queryBusy&&(exiting||semanticPassFailed||settings.SemanticAutomaticPaused))
        {ReleaseWorker();await semanticRelease;}
    }
    async Task<SemanticEngineSession> ReadyWorker(CancellationToken token)
    {await semanticRelease.WaitAsync(token);token.ThrowIfCancellationRequested();if(exiting)throw new OperationCanceledException("Scout está cerrándose.");return Worker;}
    void ReleaseIdleModel()
    {
        var idle=DateTime.UtcNow-semanticLastUse;
        if((!semanticBusy||semanticPaused)&&!queryBusy&&semanticWorker is not null&&!semanticWorker.RequestActive&&idle>TimeSpan.FromSeconds(semanticPaused?30:60))ReleaseWorker();
        if(!semanticBusy&&!queryBusy&&idle>TimeSpan.FromMinutes(5))semanticStore?.ClearSearchCache();
    }
    SemanticEngineOptions CurrentEngineOptions=>new(settings.SemanticBackend,settings.SemanticDevice,settings.SemanticNativeDevice,settings.SemanticNativeRuntimePath,settings.SemanticNativeModelPath,settings.SemanticMode);
    SemanticStore StoreFor(string path,string key)
    {if(semanticStore is null||semanticStorePath!=path||semanticStoreKey!=key){semanticStore=new SemanticStore(path);semanticStorePath=path;semanticStoreKey=key;}return semanticStore;}
    SemanticStore? DiagnosticVectors=>!CurrentEngineOptions.Native?StoreFor(Path.Combine(ScoutSettings.DataDirectory,"semantic.sqlite"),CurrentEngineOptions.Key):semanticStoreKey==CurrentEngineOptions.Key?semanticStore:null;
    SemanticStore Vectors=>DiagnosticVectors??throw new InvalidOperationException("Perfil nativo pendiente de verificar; aún no se ha abierto su índice separado.");
    SemanticStore SessionVectors(SemanticEngineSession session)
    {
        semanticVerifiedProfile=session.ActiveProfile;
        return StoreFor(session.StorePath??throw new InvalidOperationException("Falta verificar el perfil nativo antes de abrir su índice."),session.Options.Key);
    }
    SemanticEngineSession Worker
    {
        get
        {
            if(semanticWorker is null){semanticWorker=new SemanticEngineSession(CurrentEngineOptions,ScoutSettings.DataDirectory);semanticWorker.Progress=phase=>Dispatcher.BeginInvoke(new Action(()=>{semanticStatus=phase;lastSemanticActivity=DateTime.UtcNow;UpdateStatus();}));}
            return semanticWorker;
        }
    }
    bool SemanticEnabled(){if(settings.SemanticEnabled)return true;Notify("Activa la búsqueda semántica en Preferencias > Semántica.");return false;}
    static int ChunkCount(int characters)=>characters<=0?0:characters<=3000?1:1+(int)Math.Ceiling((characters-3000)/2650.0);
    void ToggleSemanticPause(){semanticPaused=!semanticPaused;if(semanticJobs is not null)semanticJobs.Paused=semanticPaused;UpdateSemanticResourceMode();semanticLastUse=DateTime.UtcNow;UpdateStatus();}
    void UpdateSemanticResourceMode()=>semanticResources?.Transition(semanticSuspended?SemanticSessionMode.Suspended:semanticPaused?SemanticSessionMode.Paused:queryBusy?SemanticSessionMode.Waiting:SemanticSessionMode.Active);
    async Task WaitForIndexTurn(CancellationToken token,Action? check=null)
    {await ResourceGovernor.Process.WaitAsync(token);UpdateSemanticResourceMode();while(semanticPaused||semanticSuspended||queryBusy||foregroundSearches>0||searchTimer.IsEnabled||Stopwatch.GetElapsedTime(searchInputTimestamp).TotalMilliseconds<350){token.ThrowIfCancellationRequested();check?.Invoke();await Task.Delay(75,token);UpdateSemanticResourceMode();}token.ThrowIfCancellationRequested();check?.Invoke();UpdateSemanticResourceMode();semanticLastUse=DateTime.UtcNow;}
    readonly Dictionary<string,SemanticStore> legacySearchStores=new(StringComparer.Ordinal);
    bool InSemanticScope(string path)=>settings.SemanticScope!="Documentos"||new[]{".pdf",".docx",".odt",".txt",".md",".rst",".tex"}.Contains(Path.GetExtension(path).ToLowerInvariant());
    Task IndexSemantic()=>backendActivities.RunAsync(IndexSemanticCore);
    async Task IndexSemanticCore()
    {
        if(!SemanticEnabled())return;if(semanticBusy||queryBusy||checkingSemanticProfile){Notify("Ya hay una tarea de índice, consulta o verificación activa.");return;}
        if(!await EnsureIndexReady())return;if(exiting||semanticBusy)return;
        settings.SemanticAutomaticPaused=false;settings.Save();automaticSemanticFailed=false;
        mediaProcessed=mediaPlanned=mediaEmpty=0;mediaProcessing=false;semanticPassFailed=false;
        semanticBusy=true;semanticPaused=false;semanticTotal=0;semanticCancellation=new();var token=semanticCancellation.Token;
        semanticDone=fragmentDone=fragmentTotal=semanticErrors=measuredBatches=semanticAlreadySaved=fragmentRestored=semanticDeferred=0;secondsPerFragment=0;fragmentEncoded=fragmentReused=fragmentGlobalReused=fragmentBatchReused=semanticProgressiveWaiting=semanticLastMicrobatch=0;semanticReadMs=semanticLoadMs=semanticEncodeMs=semanticSaveMs=0;semanticError="";semanticElapsed.Restart();semanticStatus="Preparando plan de archivos…";UpdateStatus();
        Microsoft.Win32.PowerModeChangedEventHandler powerChanged=(_,args)=>
        {
            if(args.Mode==Microsoft.Win32.PowerModes.Suspend)semanticSuspended=true;
            else if(args.Mode==Microsoft.Win32.PowerModes.Resume)semanticSuspended=false;
            try{UpdateSemanticResourceMode();}catch(Exception ex){semanticResourceReport="No se pudo persistir transición de energía: "+ex.Message;}
        };
        bool powerSubscribed=false;
        try
        {
            semanticJobs=new SemanticJobStore(Path.Combine(ScoutSettings.DataDirectory,"semantic-jobs.sqlite"));
            semanticResources=new SemanticResourceSession(semanticJobs);
            semanticPaused=semanticJobs.Paused;
            Microsoft.Win32.SystemEvents.PowerModeChanged+=powerChanged;powerSubscribed=true;
            await WaitForIndexTurn(token);
            var initialSession=await ReadyWorker(token);var metadata=await initialSession.Info(token);await CheckResourceBudget(token);var profile=metadata.Profile;var vectorStore=SessionVectors(initialSession);
            var embeddingCache=new SemanticEmbeddingCache(initialSession.StorePath!);
            await Task.Run(()=>SemanticDocumentProcessor.ReconcilePublished(store,vectorStore,profile,token),token);
            var allDocuments=await Task.Run(store.Documents,token);
            ReportRelocation(await Task.Run(()=>vectorStore.RelocateExactMoves(store,profile,metadata.Dimension,token),token));
            await Task.Run(()=>vectorStore.Reconcile(store.CatalogDocuments()),token);
            var documents=allDocuments.Where(d=>InSemanticScope(d.Path)).ToList();semanticTotal=documents.Count;
            var pending=new List<IndexedDocument>();
            var current=await Task.Run(()=>vectorStore.CurrentPaths(documents,profile),token);
            foreach(var doc in documents){token.ThrowIfCancellationRequested();if(current.Contains(doc.Path))semanticDone++;else{pending.Add(doc);fragmentTotal+=ChunkCount(doc.Characters);}}
            await Task.Run(()=>{foreach(var doc in pending){token.ThrowIfCancellationRequested();semanticJobs.Enqueue(doc,profile,rebuildMissing:true);}},token);
            semanticJobReport=semanticJobs.Report();
            semanticAlreadySaved=semanticDone;
            fragmentRestored=await Task.Run(()=>vectorStore.PendingCount(pending,profile,SemanticModelContract.Dimension),token);
            semanticStatus=pending.Count==0?"Índice guardado al día · no se generarán embeddings":$"Continuando pendiente · {semanticAlreadySaved:N0} archivos ya guardados · {fragmentRestored:N0} fragmentos recuperables";UpdateStatus();
            mediaProcessing=true;
            try{await IndexNativeMedia(profile,token);}finally{mediaProcessing=false;}
            int initialPendingCount=pending.Count;int admittedText=0;
            Task<string?>? preparedBody=null;
            for(int documentIndex=0;documentIndex<pending.Count;documentIndex++)
            {
                if(automaticSemanticRunning&&admittedText>=16){RequestAutomaticSemantics();break;}
                var doc=pending[documentIndex];bool continuing=documentIndex>=initialPendingCount;if(continuing)semanticProgressiveWaiting--;await WaitForIndexTurn(token);var readWatch=Stopwatch.StartNew();
                var body=await (preparedBody??Task.Run(()=>store.DocumentBodySnapshot(doc),token));semanticReadMs+=readWatch.Elapsed.TotalMilliseconds;
                // One bounded read-ahead overlaps SQLite text retrieval with model work.
                var nextDoc=documentIndex+1<pending.Count?pending[documentIndex+1]:null;
                if(body is not null)semanticResources.ObserveBody(body);
                preparedBody=nextDoc is null||!SemanticResourceBudget.CanPrefetch(body is null?0:SemanticResourceBudget.TextBytes(body),nextDoc.Characters)?null:Task.Run(()=>store.DocumentBodySnapshot(nextDoc),token);
                int doneBefore=fragmentDone,reusedBefore=fragmentReused,encodedBefore=fragmentEncoded,globalBefore=fragmentGlobalReused,batchBefore=fragmentBatchReused;
                double loadBefore=semanticLoadMs,encodeBefore=semanticEncodeMs,saveBefore=semanticSaveMs;int lastEncoded=0;
                var processor=new SemanticDocumentProcessor(store,vectorStore,semanticJobs,embeddingCache,profile,SemanticModelContract.Dimension);
                var host=new SemanticDocumentHost
                {
                    Wait=(ct,check)=>WaitForIndexTurn(ct,check),CheckBudget=CheckResourceBudget,Budget=semanticResources.Budget,
                    ObserveBatch=semanticResources.ObserveBatch,
                    Encode=async(texts,ct)=>
                    {
                        var session=await ReadyWorker(ct);
                        var batch=await SemanticBatchEncoder.EncodeAsync(embeddingCache,profile,SemanticModelContract.Dimension,texts,(missing,cancellation)=>session.Embed(missing,"document",cancellation),ct);
                        return new(batch,batch.EncodedInputs>0?session.LastLoadMilliseconds:0,batch.EncodedInputs>0?session.LastEncodeMilliseconds:0,session.LastBatchSize,session.LastWasCalibration);
                    },
                    Progress=p=>
                    {
                        if(p.Phase=="prepared"&&!continuing)fragmentTotal+=p.Total-ChunkCount(doc.Characters);
                        fragmentDone=doneBefore+p.Advanced;fragmentReused=reusedBefore+p.Reused;fragmentEncoded=encodedBefore+p.Encoded;
                        fragmentGlobalReused=globalBefore+p.CacheHits;fragmentBatchReused=batchBefore+p.DuplicateHits;
                        semanticLoadMs=loadBefore+p.LoadMs;semanticEncodeMs=encodeBefore+p.EncodeMs;semanticSaveMs=saveBefore+p.SaveMs;
                        if(p.Encoded>0)semanticLastMicrobatch=p.Microbatch;
                        if(p.Phase=="encoded"&&p.Encoded>lastEncoded)
                        {
                            int inputs=p.Encoded-lastEncoded;
                            if(measuredBatches++>0&&!p.Calibration){double rate=p.BatchSeconds/inputs;secondsPerFragment=secondsPerFragment==0?rate:secondsPerFragment*.75+rate*.25;}
                            lastEncoded=p.Encoded;
                        }
                        semanticStatus=p.Phase=="publishing"?"Guardando · "+doc.Title:$"Procesando · {doc.Title} · fragmento {Math.Min(p.Completed+1,p.Total)}/{p.Total}";
                        lastSemanticActivity=semanticLastUse=DateTime.UtcNow;UpdateStatus();
                    }
                };
                var result=await processor.ProcessAsync(doc,body,new(continuing,automaticSemanticRunning,settings.SemanticMode=="Economico"),host,token);
                if(result.State!=SemanticDocumentState.Deferred)admittedText++;
                if(result.State==SemanticDocumentState.Partial)
                {
                    pending.Add(doc);semanticProgressiveWaiting++;
                    semanticStatus=$"Avance guardado · {doc.Title} · primeros {result.Completed} fragmentos; completará después de otros archivos (aún no disponible por significado)";UpdateStatus();continue;
                }
                if(result.State is SemanticDocumentState.Changed or SemanticDocumentState.Deferred)
                {semanticStatus="Archivo modificado, diferido o sin texto · pendiente en la siguiente pasada: "+doc.Title;semanticDeferred++;}
                semanticJobReport=await Task.Run(semanticJobs.Report,token);semanticDone++;UpdateStatus();
            }
            semanticStatus=automaticSemanticRunning&&automaticSemanticRequested?$"Lote guardado · {Percentage(semanticDone,semanticTotal)} tareas de archivo revisadas · continuará automáticamente":semanticDeferred>0?$"Pasada terminada · {semanticDone-semanticErrors-semanticDeferred:N0} guardados · {semanticDeferred:N0} archivos cambiaron o aún no tienen texto disponible: vuelve a indexar para incorporarlos":$"Índice semántico listo · {semanticDone:N0}/{semanticTotal:N0} archivos · {semanticErrors} con error";if(!automaticSemanticRunning)Notify(semanticStatus);
        }
        catch(OperationCanceledException){semanticStatus="Tarea detenida · se conservan documentos y fragmentos guardados. Reanuda con Indexar por significado.";Notify(semanticStatus);}
        catch(Exception ex){semanticPassFailed=true;semanticError=ex.Message;semanticStatus="Error semántico · consulta el diagnóstico";Notify(ex.Message);}
        finally
        {
            if(powerSubscribed)Microsoft.Win32.SystemEvents.PowerModeChanged-=powerChanged;
            semanticSuspended=false;
            try
            {
                if(semanticResources is not null){await semanticResources.DisposeAsync();semanticResourceReport=semanticResources.Report();}
                if(semanticJobs is not null)semanticJobReport=semanticJobs.Report();
            }
            catch(Exception ex){semanticResourceReport="No se pudo completar telemetría durable: "+ex.Message;}
            finally{semanticResources=null;semanticJobs?.Dispose();semanticJobs=null;}
            semanticElapsed.Stop();semanticLastUse=DateTime.UtcNow;semanticBusy=false;semanticPaused=false;
            semanticCancellation.Dispose();semanticCancellation=null;
            // Index completion is not model inactivity. Keep the verified session
            // through the existing idle grace; explicit pause/error/exit can retire it.
            await FinishSemanticPassModel();UpdateStatus();
        }
    }
    async Task SemanticSearch(string query)
    {
        if(!SemanticEnabled())return;if(queryBusy){Notify("Ya hay una consulta semántica activa.");return;}
        if(!await EnsureIndexReady())return;
        var revision=searchRevision;var root=RootFilter.SelectedIndex>0?RootFilter.SelectedItem as string:null;
        var callerToken=searchCancellation?.Token??CancellationToken.None;
        try
        {
            var hits=await FindSemanticHits(query,root,callerToken);
            if(exiting||revision!=searchRevision)return;
            semanticResultsVisible=true;scroller?.Stop();var view=new ListCollectionView(hits.Select(h=>new ResultItem(h.Hit,"Por significado")).ToList());view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));Results.ItemsSource=view;if(hits.Count>0)Results.SelectedIndex=0;EmptyState.Visibility=hits.Count==0?Visibility.Visible:Visibility.Collapsed;
        }
        catch(OperationCanceledException){if(!exiting&&revision==searchRevision&&!callerToken.IsCancellationRequested)Notify("Consulta cancelada.");}
        catch(Exception ex){if(exiting||revision!=searchRevision||callerToken.IsCancellationRequested)return;semanticError=ex.Message;Notify(ex.Message);}
    }
    Task<List<SemanticHit>> FindSemanticHits(string query,string? root,CancellationToken caller)=>backendActivities.RunAsync(()=>FindSemanticHitsCore(query,root,caller));
    Task<List<SemanticHit>> FindSemanticHitsProgressive(string query,string? root,CancellationToken caller,Action<IReadOnlyList<SemanticHit>> textReady)=>backendActivities.RunAsync(()=>FindSemanticHitsCore(query,root,caller,textReady));
    async Task<List<SemanticHit>> FindSemanticHitsCore(string query,string? root,CancellationToken caller,Action<IReadOnlyList<SemanticHit>>? textReady=null)
    {
        await semanticQueryGate.WaitAsync(caller);
        using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(caller);
        queryCancellation=cancellation;var token=cancellation.Token;queryBusy=true;UpdateStatus();
        try
        {
            var watch=Stopwatch.StartNew();var stageWatch=Stopwatch.StartNew();semanticQueryStages.Clear();
            void Stage(string name){semanticQueryStages[name]=stageWatch.Elapsed.TotalMilliseconds;stageWatch.Restart();}
            var querySession=await ReadyWorker(token);
            var info=await querySession.Info(token);Stage("engine_ready");
            await CheckResourceBudget(token);Stage("resource_check");var profile=info.Profile;var vectorStore=SessionVectors(querySession);
            string? legacyProfile=profile.Contains("|ipc-b11671-v1",StringComparison.Ordinal)?profile[..profile.IndexOf("|ipc-b11671-v1",StringComparison.Ordinal)]:null;
            string? legacyPath=legacyProfile is null?null:SemanticEngineSession.NativeStorePath(ScoutSettings.DataDirectory,legacyProfile);
            if(await Task.Run(vectorStore.Count,token)==0&&(legacyPath is null||!File.Exists(legacyPath))&&(!CurrentEngineOptions.Native||!File.Exists(NativeMediaStorePath)))return [];
            Stage("load");semanticQueryLoadMs=watch.Elapsed.TotalMilliseconds;watch.Restart();
            // Cache only query vectors, with the verified model profile in the key.
            // File edits invalidate document eligibility, not the meaning of a query.
            string key=profile+"\n"+query;
            if(!recentQueryVectors.TryGetValue(key,out var vector))
            {
                vector=(await querySession.Embed(new[]{query},SearchQuery.Parse(QueryBox.Text.Trim()).CodeOnly?"code":"query",token))[0];
                if(recentQueryVectors.Count>=16)recentQueryVectors.Remove(recentQueryVectors.Keys.First());
                recentQueryVectors[key]=vector;
            }
            Stage("embedding");semanticQueryEncodeMs=watch.Elapsed.TotalMilliseconds;watch.Restart();
            var eligibility=await Task.Run(()=>store.CreateSemanticEligibility(token),token);Stage("eligibility");
            ReportRelocation(await Task.Run(()=>vectorStore.RelocateExactMoves(store,profile,info.Dimension,token),token));Stage("relocation");
            var queryPlan=SearchQuery.Parse(QueryBox.Text.Trim());
            var live=eligibility.Documents.Where(d=>queryPlan.Matches(d.Path)&&InSemanticScope(d.Path)).ToDictionary(d=>d.Path,StringComparer.OrdinalIgnoreCase);
            var current=await Task.Run(()=>vectorStore.CurrentPaths(live.Values,profile),token);
            Stage("current");var hits=await Task.Run(()=>vectorStore.Search(vector,profile,info.Dimension,root,token,current,limit:100,canAdmit:eligibility.CanAdmit),token);Stage("text_search");
            if(legacyProfile is not null&&legacyPath is not null&&File.Exists(legacyPath))
            {
                if(!legacySearchStores.TryGetValue(legacyPath,out var legacy)){legacy=new SemanticStore(legacyPath,readOnly:true);legacySearchStores[legacyPath]=legacy;}
                var legacyCurrent=await Task.Run(()=>legacy.CurrentPaths(live.Values,legacyProfile),token);
                var oldHits=await Task.Run(()=>legacy.Search(vector,legacyProfile,info.Dimension,root,token,legacyCurrent,limit:100,canAdmit:eligibility.CanAdmit),token);
                var preferred=hits.Select(h=>h.Hit.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                hits=MediaQuery.Interleave(hits,oldHits.Where(h=>!preferred.Contains(h.Hit.Path)).ToArray());
            }
            if(vectorStore.LastSearchTiming is {} detail)
            {
                semanticQueryStages["text_snapshot"]=detail.SnapshotMs;semanticQueryStages["text_scoring"]=detail.ScoringMs;
                semanticQueryStages["text_sorting"]=detail.SortingMs;semanticQueryStages["text_access"]=detail.AccessMs;semanticQueryStages["text_details"]=detail.DetailsMs;
            }
            if(vectorStore.LastSnapshotTiming is {} snapshotTiming)
            {
                semanticQueryStages["snapshot_count"]=snapshotTiming.VectorCountMs;semanticQueryStages["snapshot_read"]=snapshotTiming.VectorsMs;
            }
            hits=await Task.Run(()=>hits.Where(h=>live.TryGetValue(h.Hit.Path,out var doc)&&store.IsCurrent(doc)).ToList(),token);
            Stage("text_revalidation");
            token.ThrowIfCancellationRequested();textReady?.Invoke(hits);
            // Cross-modal similarity uses unprefixed text, as in the model's
            // multimodal contract. The asymmetric document-search prompt is a
            // different query representation and must not be reused here.
            var mediaVector=vector;
            if(CurrentEngineOptions.Native&&settings.Media.NativeMultimodalEnabled)
            {
                string mediaKey=profile+"\nmedia-similarity-v1\n"+query;
                if(!recentQueryVectors.TryGetValue(mediaKey,out mediaVector))
                {
                    mediaVector=(await querySession.Embed(new[]{query},"similarity",token))[0];
                    if(recentQueryVectors.Count>=32)recentQueryVectors.Remove(recentQueryVectors.Keys.First());
                    recentQueryVectors[mediaKey]=mediaVector;
                }
            }
            Stage("media_embedding");var mediaHits=await Task.Run(()=>FindNativeMedia(mediaVector,profile,root,token,MediaQuery.WantsAudio(query),vector,queryPlan),token);Stage("media_search");
            hits=MediaQuery.Interleave(hits,mediaHits);
            token.ThrowIfCancellationRequested();
            semanticQueryScanMs=watch.Elapsed.TotalMilliseconds;
            var cacheState=vectorStore.SearchCacheState;semanticSnapshotBytes=cacheState.SnapshotBytes;semanticSnapshotBuilds=cacheState.SnapshotBuilds;semanticSnapshotHits=cacheState.CacheHits;semanticSnapshotRefreshes=vectorStore.SearchSnapshotRefreshes;
            return hits;
        }
        finally
        {
            queryBusy=false;queryCancellation=null;semanticLastUse=DateTime.UtcNow;semanticQueryGate.Release();UpdateStatus();
        }
    }
    string SemanticSummary()=>queryBusy?"Buscando por significado · los resultados de texto siguen disponibles":semanticBusy?(semanticPaused?"Semántica pausada":semanticTotal==0?semanticStatus:$"Semántica · {Percentage(semanticDone,semanticTotal)} tareas de archivo del lote"):semanticStatus;
    string SemanticDetails(string treeMemory)=>resourceProtectionReport+"\n"+semanticRelocationReport+"\n"+SemanticDetailsCore(treeMemory);
    string SemanticDetailsCore(string treeMemory)
    {
        var eta=semanticBusy&&!semanticPaused&&secondsPerFragment>0?Personalization.Duration(Math.Max(0,fragmentTotal-fragmentDone)*secondsPerFragment):"Calculando / no disponible";
        return $"{SemanticSummary()}\n\nArchivos completos reutilizados al iniciar: {semanticAlreadySaved:N0}\nFragmentos guardados recuperables al iniciar: {fragmentRestored:N0}\nArchivos modificados durante la tarea, pendientes: {semanticDeferred:N0}\nDocumentos largos esperando segunda pasada: {semanticProgressiveWaiting:N0} (primeros 30 fragmentos guardados, aún no buscables hasta completar)\nFragmentos calculados por el modelo: {fragmentEncoded:N0}\nFragmentos de contenido idéntico reutilizados: {fragmentReused:N0}\nReutilizados de caché global: {fragmentGlobalReused:N0} · duplicados del mismo lote: {fragmentBatchReused:N0}\n{semanticResources?.Report()??semanticResourceReport}\nCola durable (unidades por documento): {semanticJobReport}\nEtapa: {semanticStatus}\nPerfilado de la pasada (etapas solapadas): espera de lectura {semanticReadMs/1000:F1} s · carga {semanticLoadMs/1000:F1} s · embeddings {semanticEncodeMs/1000:F1} s · SQLite {semanticSaveMs/1000:F1} s\nÚltimo microlote del motor: {semanticLastMicrobatch}\nTiempo transcurrido: {Personalization.Duration(semanticElapsed.Elapsed.TotalSeconds)}\nRestante estimado: {eta}\nVelocidad estimada: {(secondsPerFragment>0?(1/secondsPerFragment).ToString("F2"):"—")} fragmentos/s\nCon error en este lote: {semanticErrors}\nÚltima actividad: {lastSemanticActivity.ToLocalTime():T}\nModo: {settings.SemanticMode}\nAlcance elegido: {settings.SemanticScope} (se aplica al plan nuevo)\n\nDispositivo: {semanticWorker?.DeviceDescription??"Sin iniciar"}\nPolítica de alimentación: {semanticWorker?.PowerDescription??"Pendiente"}\nMemoria del motor: {semanticWorker?.Telemetry??"Worker descargado"}\nÚltima sesión: {lastWorkerReport}\nMotor: {semanticWorker?.BackendDescription??settings.SemanticBackend}\nPerfil: {semanticWorker?.ActiveProfile??"Pendiente"}\nModelo: {(CurrentEngineOptions.Native?"EmbeddingGemma GGUF Q8 experimental":SemanticModelContract.Model)}\nÍndice: {semanticStorePath??"Pendiente"}\nPID propio: {semanticWorker?.ProcessId?.ToString()??"No iniciado"}\nRAM del árbol del motor: {treeMemory}\nRAM del lanzador: {(semanticWorker?.MemoryBytes??0)/1048576.0:F0} MB (puede existir un intérprete hijo)\nPython: {semanticWorker?.PythonPath??"No iniciado"}\nÚltimo error: {semanticError}\nDiagnóstico del proceso: {semanticWorker?.LastDiagnostic??"—"}";
    }
}
