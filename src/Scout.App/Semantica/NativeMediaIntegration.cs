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
    StatusText nativeMediaReport=UiStrings.NativeMediaNoPass,nativeMediaWarning="";
    string NativeMediaStorePath=>ScoutStoragePaths.Media(ScoutSettings.DataDirectory);
    readonly object multimodalStoreGate=new();
    MultimodalStore? residentMultimodalStore;
    string? residentMultimodalStorePath;
    MultimodalStore GetOrOpenMultimodalStore(string path)
    {
        string fullPath=Path.GetFullPath(path);
        lock(multimodalStoreGate)
        {
            if(residentMultimodalStore is not null&&string.Equals(residentMultimodalStorePath,fullPath,StringComparison.OrdinalIgnoreCase))
                return residentMultimodalStore;
            residentMultimodalStore=new MultimodalStore(fullPath,coordinatorHealth);
            residentMultimodalStorePath=fullPath;
            return residentMultimodalStore;
        }
    }
    void ClearResidentMultimodalSearchCache()
    {
        MultimodalStore? active;
        lock(multimodalStoreGate)active=residentMultimodalStore;
        active?.ClearSearchCache();
    }
    DateTime nativeMediaSummaryAt=DateTime.MinValue;
    StatusText nativeMediaStoredSummary=UiStrings.MediaReadingSavedIndex;
    bool nativeMediaSummarySampling;
    long mediaStoredFiles=-1;double mediaPagesDone,mediaPagesTotal,mediaSecondsDone,mediaSecondsTotal;
    int mediaCurrent,mediaEmpty;
    string nativeMediaWarningPath="";
    double mediaEmbedMilliseconds;
    string NativeMediaPerformanceReport()=>UiText.Get(UiStrings.NativeMediaSessionPerformance,NativeMediaReader.DecoderMilliseconds,mediaEmbedMilliseconds);
    async void SampleNativeMediaSummary()
    {
        if(nativeMediaSummarySampling||DateTime.UtcNow-nativeMediaSummaryAt<TimeSpan.FromSeconds(3))return;
        nativeMediaSummarySampling=true;nativeMediaSummaryAt=DateTime.UtcNow;
        try
        {
            if(await Task.Run(()=>File.Exists(NativeMediaStorePath)))
            {
                string? textProfile=semanticVerifiedProfile;var options=System.Text.Json.JsonSerializer.Deserialize<MediaOptions>(System.Text.Json.JsonSerializer.Serialize(settings.Media))!;var engine=CurrentEngineOptions;
                var snapshot=await Task.Run(()=>{var tools=FindMediaTools(engine);var sidecar=GetOrOpenMultimodalStore(NativeMediaStorePath);return(State:sidecar.State(),Pages:textProfile is null||tools is null?default:sidecar.PdfState(NativeMediaProfile(textProfile,options,tools),PdfProcessor(options)),Timeline:textProfile is null||tools is null?default:sidecar.TimelineState(NativeMediaProfile(textProfile,options,tools)));});
                var s=snapshot.State;var p=snapshot.Pages;var t=snapshot.Timeline;
                mediaStoredFiles=s.Documents;mediaPagesDone=p.Completed;mediaPagesTotal=p.Total;mediaSecondsDone=t.Completed;mediaSecondsTotal=t.Duration;
                nativeMediaStoredSummary=UiText.Get(UiStrings.SavedMediaFilesVisual,s.Documents,s.Units,s.Partial)+
                    (p.Total>0?UiText.Get(UiStrings.VisualSemanticPDFPages,CoveragePercent(p.Completed,p.Total),p.Completed,p.Total,p.Pending):"")+
                    (t.Duration>0?UiText.Get(UiStrings.AudioVideoTimeline,CoveragePercent(t.Completed,t.Duration),t.Completed,t.Duration,t.Pending):"");
            }
        }
        catch(Exception ex){nativeMediaStoredSummary=UiText.Get(UiStrings.MediaCouldNotRead)+ex.Message;}
        finally{nativeMediaSummarySampling=false;}
    }
    string NativeMediaSummary()
    {
        if(!CurrentEngineOptions.Native||!settings.Media.NativeMultimodalEnabled)return UiText.Get(UiStrings.NativeMediaDisabledSelected);
        SampleNativeMediaSummary();
        return nativeMediaStoredSummary.Show()+"\n"+nativeMediaReport.Show();
    }
    NativeMediaTools? FindMediaTools()=>FindMediaTools(CurrentEngineOptions);
    static NativeMediaTools? FindMediaTools(SemanticEngineOptions engine)
    {
        var paths=NativeSemanticEngineAdapter.ResolveRuntimePaths(engine,AppContext.BaseDirectory);
        return NativeMediaTools.Load(paths.ModelPath,paths.RuntimePath);
    }
    static string CompatibleMediaTextProfile(string profile)
    {
        int marker=profile.IndexOf("|ipc-b11671-",StringComparison.Ordinal);
        return marker>=0?profile[..marker]:profile;
    }
    static string NativeMediaProfile(string textProfile,MediaOptions options,NativeMediaTools tools)=>
        CompatibleMediaTextProfile(textProfile)+"|media-v1|mmproj:"+LlamaBackendOptions.PinnedProjectorSha256+"|image-tokens=70-280|marker-only|first256-l2|"+NativeMediaReader.Contract(options,tools.Ffmpeg,tools.Ffprobe);
    NativeMediaPass? activeNativeMediaPass;
    readonly MediaPlanLiveCache mediaPlanLiveCache = new();
    bool mediaShutdownHooked;
    sealed class NativeMediaPass(MediaPlanningResult plan,NativeMediaTools tools,MultimodalStore sidecar,DurableWorkGraph graph) : IDisposable, IAsyncDisposable
    {
        readonly object workerGate=new();
        PersistentMediaWorkerClient? visualWorker,ocrWorker;
        CancellationTokenRegistration cancellationRegistration;
        bool disposed;
        internal DurableWorkGraph Graph {get;}=graph;
        internal MediaPlanDefinition Definition=>plan.Definition;
        internal string TextProfile=>plan.Definition.TextProfile;
        internal string Profile=>plan.Definition.Profile;
        internal NativeMediaTools Tools {get;}=tools;
        internal MediaOptions Options=>plan.Definition.CopyOptions();
        internal MultimodalStore Sidecar {get;}=sidecar;
        internal int Total=>plan.Documents;
        internal int Saved=plan.Current,Reused,Encoded,Errors;
        internal void AttachCancellation(CancellationToken token)=>
            cancellationRegistration=token.Register(()=>_=DisposeAsync());
        internal PersistentMediaWorkerClient GetVisualWorker()
        {
            lock(workerGate)
            {
                ObjectDisposedException.ThrowIf(disposed,this);
                return visualWorker??=NativeMediaReader.CreateVisualWorker(Environment.ProcessPath!);
            }
        }
        internal PersistentMediaWorkerClient GetOcrWorker()
        {
            lock(workerGate)
            {
                ObjectDisposedException.ThrowIf(disposed,this);
                var timeout=TimeSpan.FromSeconds(Math.Clamp(plan.Definition.CopyOptions().TimeoutSeconds,5,300));
                return ocrWorker??=MediaOcrWorker.CreateClient(Environment.ProcessPath!,timeout,TimeSpan.FromSeconds(20));
            }
        }
        public async ValueTask DisposeAsync()
        {
            PersistentMediaWorkerClient? visual,ocr;
            CancellationTokenRegistration registration;
            lock(workerGate)
            {
                if(disposed)return;
                disposed=true;
                visual=visualWorker;visualWorker=null;
                ocr=ocrWorker;ocrWorker=null;
                registration=cancellationRegistration;cancellationRegistration=default;
            }
            registration.Dispose();
            if(visual is not null)await visual.DisposeAsync().ConfigureAwait(false);
            if(ocr is not null)await ocr.DisposeAsync().ConfigureAwait(false);
        }
        public void Dispose()=>DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
    sealed record NativeMediaPreparation(NativeMediaPass? Pass, bool Pending);

    // Planning publishes durable candidates. The dispatcher decides when a media
    // unit runs; preparing the media catalog no longer executes an entire media pass.
    async Task<NativeMediaPreparation> PrepareNativeMedia(string textProfile, DurableWorkGraph graph, DurableWorkDispatcher dispatcher, MediaOptions configured,string scope,bool automatic,CancellationToken token)
    {
        var previousPass=activeNativeMediaPass;activeNativeMediaPass=null;
        if(previousPass is not null)await previousPass.DisposeAsync();
        if(!mediaShutdownHooked)
        {
            mediaShutdownHooked=true;
            Dispatcher.ShutdownStarted+=(_,_)=>{activeNativeMediaPass?.Dispose();activeNativeMediaPass=null;};
        }
        if (!CurrentEngineOptions.Native || !configured.NativeMultimodalEnabled) return new(null, false);
        var engine=CurrentEngineOptions;
        var paths = await Task.Run(()=>NativeSemanticEngineAdapter.ResolveRuntimePaths(engine, AppContext.BaseDirectory),token);
        if (!NativeSemanticEngineAdapter.IsMultimodalCompatibleModelPath(paths.ModelPath))
        {
            nativeMediaReport = UiStrings.MediaProjectorIncompatibleModel;
            return new(null, false);
        }
        string? projector = await Task.Run(()=>LlamaPinnedRuntime.ResolveRuntimeAsset(paths.ModelPath, paths.RuntimePath, "mmproj-embeddinggemma-2-Q8_0.gguf"),token);
        if (projector is null) { nativeMediaReport = UiStrings.MediaProjectorMissing; return new(null, true); }
        var tools = await Task.Run(()=>FindMediaTools(engine),token);
        if (tools is null) { nativeMediaReport = UiStrings.MediaToolsMissing; return new(null, true); }
        string speechManifestAnchor = await Task.Run(()=>LlamaPinnedRuntime.ResolveRuntimeAsset(paths.ModelPath, paths.RuntimePath, "speech-tools.json") ?? paths.ModelPath, token);
        var options = await Task.Run(()=>SpeechTools.Resolve(configured, speechManifestAnchor, tools.Ffmpeg),token);
        bool onBattery = SemanticPower.OnBattery() == true;
        string? activeEngineDevice = semanticWorker?.ActiveDeviceId ?? verifiedEngine?.DeviceId;
        if (lexicalVulkanDevices is null
            && options.AsrEnabled
            && options.WhisperDependencies.ContainsKey("ggml-vulkan.dll")
            && SemanticDevicePolicy.ParsePreference(settings.SemanticNativeDevice) != SemanticDevicePreference.Cpu
            && (activeEngineDevice is null || activeEngineDevice.StartsWith("CUDA", StringComparison.OrdinalIgnoreCase)))
        {
            var probedVulkan = await ProbeSpeechVulkanDevicesAsync(engine, AppContext.BaseDirectory, token);
            if (probedVulkan.Count > 0)
            {
                lexicalVulkanDevices = probedVulkan;
            }
        }
        options.AsrDevice = SpeechTools.ResolveAsrDevice(options, activeEngineDevice, lexicalVulkanDevices, settings.SemanticNativeDevice, onBattery);
        options = SpeechTools.ApplyModel(options, settings.SpeechModel, options.AsrDevice.Length > 0, new ModelStore(ScoutSettings.ModelsDirectory));
        string profile = NativeMediaProfile(textProfile, options, tools);
        var sidecar = await Task.Run(()=>GetOrOpenMultimodalStore(NativeMediaStorePath),token);
        var definition=new MediaPlanDefinition(textProfile,profile,options,automatic?0:10,scope==SemanticScopes.Documents);
        var planner=new MediaWorkPlanner(store,jobs:null,sidecar,graph,NativeMediaStorePath);
        var plan=await planner.PrepareAsync(definition,dispatcher,token,liveCache:mediaPlanLiveCache);
        mediaEmpty=plan.Empty;mediaCurrent=plan.Current;mediaPlanned=plan.Documents;mediaProcessed=plan.Current;
        semanticTotal+=plan.Documents+plan.Unavailable;semanticDone+=plan.Current+plan.Unavailable;semanticDeferred+=plan.Unavailable;
        pdfEncoded=pdfReused=0;
        var pass=new NativeMediaPass(plan,tools,sidecar,graph);
        pass.AttachCancellation(token);
        activeNativeMediaPass=pass;
        if(nativeMediaWarningPath.Length>0&&await Task.Run(()=>IsCurrentEmptyMediaWarning(nativeMediaWarningPath),token))
        {nativeMediaWarning="";nativeMediaWarningPath="";}
        UpdateNativeMediaPass(pass);
        return new(pass, plan.Unavailable>0);
    }
    bool IsCurrentEmptyMediaWarning(string path)
    {try{return store.CanAccessPath(path)&&new FileInfo(path).Length==0;}catch(Exception error) when(error is IOException or UnauthorizedAccessException){return false;}}
    void UpdateNativeMediaPass(NativeMediaPass pass) => nativeMediaReport =
        StatusText.Of(UiStrings.MediaPassSummary,pass.Saved,pass.Total,pass.Encoded + pdfEncoded,pass.Reused + pdfReused,pass.Errors);

    // One existing checkpoint quantum: at most four PDF pages, sixty seconds of
    // timeline, or one image. Each quantum returns to the global selector.
    async Task<MediaUnitState> IndexNativeMediaUnit(NativeMediaPass pass,IndexedDocument doc,CancellationToken token)
    {
        // Audio and video load the speech model besides this one: not by itself from the battery.
        if(automaticSemanticRunning&&ResourceGovernor.Unplugged&&MediaFormats.IsAudioVideo(doc.Path))
        {RecordSemanticProgress(RetryAutomaticSemantics);return MediaUnitState.Deferred;}
        var executor=new MediaUnitExecutor(store,jobs:null,pass.Sidecar,pass.Graph);
        var result=await Task.Run(()=>executor.RunAsync(pass.Definition,doc,new MediaUnitExecution
        {
            Wait=ct=>WaitForMediaTurn(ct),
            Preparing=()=>RecordSemanticProgressAndStatus(()=>{semanticStatus=UiText.Get(UiStrings.PreparingMedia)+doc.Title;}),
            Run=async(kind,lease,check,ct)=>kind switch
            {
                MediaQuantumKind.Pdf=>await IndexPdfMedia(pass,doc,lease,ct,check),
                MediaQuantumKind.Timeline=>await IndexTimedMedia(doc,pass.Profile,pass.Tools,pass.Options,pass.Sidecar,lease,ct,check),
                _=>await IndexImageMedia(pass,doc,lease,check,ct)
            }
        },token),token);
        if(result.PublishedNow){pass.Saved++;mediaCurrent++;mediaPlanLiveCache.MarkCommitted(doc.Path);}
        if(result.State==MediaUnitState.Committed&&nativeMediaWarningPath==doc.Path){nativeMediaWarning="";nativeMediaWarningPath="";}
        if(result.State==MediaUnitState.Failed)
        {
            pass.Errors++;semanticErrors++;nativeMediaWarningPath=doc.Path;
            nativeMediaWarning=StatusText.Of(UiStrings.MediaFilePending,doc.Title,result.Reason,result.RetryAfter!.Value.TotalMinutes.ToString("0"));
        }
        UpdateNativeMediaPass(pass);return result.State;
    }
    async Task<bool> IndexImageMedia(NativeMediaPass pass,IndexedDocument doc,SemanticJobLease? lease,Action checkpoint,CancellationToken token)
    {
        var options=pass.Options;var tools=pass.Tools;
        var reader=new NativeMediaReader(options,Environment.ProcessPath!,tools.Ffmpeg,tools.Ffprobe,tools.Pdf,pass.GetVisualWorker());
        async IAsyncEnumerable<ImagePiece> Read([System.Runtime.CompilerServices.EnumeratorCancellation]CancellationToken ct)
        {await foreach(var piece in reader.Read(doc,ct))yield return new(piece.Bytes,piece.Channel);}
        var processor=new ImageMediaProcessor(pass.Sidecar,jobs:null,store.IsMediaCurrent);
        await processor.RunAsync(doc,pass.Profile,lease,new ImageExecution
        {
            Read=Read,State=()=>new(reader.Coverage,reader.Detail),Wait=WaitForMediaTurn,CheckBudget=CheckResourceBudget,GraphCheckpoint=checkpoint,
            Encode=async(piece,ct)=>
            {
                var session=await IndexWorker(ct).ConfigureAwait(false);var batch=await session.EmbedMedia(piece.Bytes,NativeMediaKind.Image,ct).ConfigureAwait(false);
                if(batch.Vectors.Length!=1)throw new InvalidDataException("Cantidad de vectores de imagen incompatible.");
                return new(batch.ProfileId+"|"+NativeMediaReader.Contract(options,tools.Ffmpeg,tools.Ffprobe),batch.Vectors[0],batch.Metrics.Request.TotalMilliseconds);
            },
            Progress=activity=>RecordSemanticProgressAndStatus(()=>
            {
                pass.Encoded+=activity.Encoded;pass.Reused+=activity.Reused;mediaEmbedMilliseconds+=activity.Milliseconds;
                lastSemanticActivity=DateTime.UtcNow;if(activity.Encoded+activity.Reused>0)semanticLastUse=DateTime.UtcNow;semanticStatus=UiText.Get(UiStrings.ImagePrefix)+doc.Title;UpdateNativeMediaPass(pass);
            })
        },token);return true;
    }
    List<SemanticHit> FindNativeMedia(float[] vector,string textProfile,string? root,CancellationToken token,MediaOptions options,string scope,bool audioOnly=false,float[]? textQuery=null,SearchQuery? queryPlan=null,int resultLimit=100,MediaQueryIntent mediaIntent=MediaQueryIntent.None)
    {
        if(!CurrentEngineOptions.Native||!options.NativeMultimodalEnabled||!File.Exists(NativeMediaStorePath))return [];
        var tools=FindMediaTools();if(tools is null)return [];
        // Route repair is independently supervised; an interactive lookup never hashes originals.
        var sidecar=GetOrOpenMultimodalStore(NativeMediaStorePath);string profile=NativeMediaProfile(textProfile,options,tools);
        return store.AttachMediaCaptions(sidecar.Search(vector,profile,root,d=>queryPlan?.Matches(d.Path,d.Stamp,d.Bytes)!=false&&InSemanticScope(d.Path,scope)&&store.IsMediaCurrent(new(d.Path,d.Title,d.Root,d.Stamp,d.Bytes,RevisionEpoch:d.RevisionEpoch)),token,audioOnly,textQuery,resultLimit,mediaIntent));
    }
}
