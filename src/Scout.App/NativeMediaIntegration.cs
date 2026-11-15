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
    string nativeMediaReport="Medios nativos: sin pasada en esta sesión",nativeMediaWarning="";
    string NativeMediaStorePath=>Path.Combine(ScoutSettings.DataDirectory,"semantic-multimodal.sqlite");
    DateTime nativeMediaSummaryAt=DateTime.MinValue;
    string nativeMediaStoredSummary="Multimedia: consultando el índice guardado";
    bool nativeMediaSummarySampling;
    int mediaCurrent,mediaEmpty;
    string nativeMediaWarningPath="";
    double mediaEmbedMilliseconds;
    string NativeMediaPerformanceReport()=>$"Multimedia acumulada en esta sesión: lectores/OCR {NativeMediaReader.DecoderMilliseconds:F0} ms · inferencia {mediaEmbedMilliseconds:F0} ms. La recuperación se mide por consulta; las muestras de recursos corresponden a fronteras de lote.";
    async void SampleNativeMediaSummary()
    {
        if(nativeMediaSummarySampling||DateTime.UtcNow-nativeMediaSummaryAt<TimeSpan.FromSeconds(3))return;
        nativeMediaSummarySampling=true;nativeMediaSummaryAt=DateTime.UtcNow;
        try
        {
            if(await Task.Run(()=>File.Exists(NativeMediaStorePath)))
            {
                string? textProfile=semanticVerifiedProfile;var options=System.Text.Json.JsonSerializer.Deserialize<MediaOptions>(System.Text.Json.JsonSerializer.Serialize(settings.Media))!;var engine=CurrentEngineOptions;
                var snapshot=await Task.Run(()=>{var tools=FindMediaTools(engine);var sidecar=new MultimodalStore(NativeMediaStorePath,coordinatorHealth);return(State:sidecar.State(),Pages:textProfile is null||tools is null?default:sidecar.PdfState(NativeMediaProfile(textProfile,options,tools),PdfProcessor(options)),Timeline:textProfile is null||tools is null?default:sidecar.TimelineState(NativeMediaProfile(textProfile,options,tools)));});
                var s=snapshot.State;var p=snapshot.Pages;var t=snapshot.Timeline;
                nativeMediaStoredSummary=UiText.Format($"Multimedia guardada: {s.Documents:N0} archivos · {s.Units:N0} unidades visuales/texto/audio · {s.Partial:N0} coberturas parciales (vigencia y acceso se verifican al buscar)")+
                    (p.Total>0?UiText.Format($"\nPDF visual y semántico por páginas: {CoveragePercent(p.Completed,p.Total)} · {p.Completed:N0}/{p.Total:N0} páginas registradas · {p.Pending:N0} documentos por continuar"):"")+
                    (t.Duration>0?UiText.Format($"\nAudio/video · línea temporal: {CoveragePercent(t.Completed,t.Duration)} · {t.Completed:F1}/{t.Duration:F1} s examinados · {t.Pending} archivos por continuar; video por frames muestreados"):"");
            }
        }
        catch(Exception ex){nativeMediaStoredSummary=UiText.TranslateLabel("Multimedia: no se pudo consultar el estado guardado · ")+ex.Message;}
        finally{nativeMediaSummarySampling=false;}
    }
    string NativeMediaSummary()
    {
        if(!CurrentEngineOptions.Native||!settings.Media.NativeMultimodalEnabled)return UiText.TranslateLabel("Multimedia nativa desactivada para el motor elegido");
        SampleNativeMediaSummary();
        return UiText.TranslateLabel(nativeMediaStoredSummary)+"\n"+UiText.TranslateLabel(nativeMediaReport);
    }
    NativeMediaTools? FindMediaTools()=>FindMediaTools(CurrentEngineOptions);
    static NativeMediaTools? FindMediaTools(SemanticEngineOptions engine)
    {
        var paths=NativeSemanticEngineAdapter.ResolveRuntimePaths(engine,AppContext.BaseDirectory);
        return NativeMediaTools.Load(paths.ModelPath);
    }
    static string CompatibleMediaTextProfile(string profile)=>profile.Contains("|ipc-b11671-v1",StringComparison.Ordinal)?profile[..profile.IndexOf("|ipc-b11671-v1",StringComparison.Ordinal)]:profile;
    static string NativeMediaProfile(string textProfile,MediaOptions options,NativeMediaTools tools)=>
        CompatibleMediaTextProfile(textProfile)+"|media-v1|mmproj:"+LlamaBackendOptions.PinnedProjectorSha256+"|image-tokens=70-280|marker-only|first256-l2|"+NativeMediaReader.Contract(options,tools.Ffmpeg,tools.Ffprobe);
    sealed class NativeMediaPass(MediaPlanningResult plan,NativeMediaTools tools,MultimodalStore sidecar,DurableWorkGraph graph)
    {
        internal DurableWorkGraph Graph {get;}=graph;
        internal MediaPlanDefinition Definition=>plan.Definition;
        internal string TextProfile=>plan.Definition.TextProfile;
        internal string Profile=>plan.Definition.Profile;
        internal NativeMediaTools Tools {get;}=tools;
        internal MediaOptions Options=>plan.Definition.CopyOptions();
        internal MultimodalStore Sidecar {get;}=sidecar;
        internal int Total=>plan.Documents;
        internal int Saved=plan.Current,Reused,Encoded,Errors;
    }
    sealed record NativeMediaPreparation(NativeMediaPass? Pass, bool Pending);

    // Planning publishes durable candidates. The dispatcher decides when a media
    // unit runs; preparing the media catalog no longer executes an entire media pass.
    async Task<NativeMediaPreparation> PrepareNativeMedia(string textProfile, DurableWorkGraph graph, DurableWorkDispatcher dispatcher, MediaOptions configured,string scope,bool automatic,CancellationToken token)
    {
        if (!CurrentEngineOptions.Native || !configured.NativeMultimodalEnabled) return new(null, false);
        var engine=CurrentEngineOptions;
        var paths = await Task.Run(()=>NativeSemanticEngineAdapter.ResolveRuntimePaths(engine, AppContext.BaseDirectory),token);
        string projector = Path.Combine(Path.GetDirectoryName(paths.ModelPath)!, "mmproj-embeddinggemma-2-Q8_0.gguf");
        if (!await Task.Run(()=>File.Exists(projector),token)) { nativeMediaReport = "Medios pendientes: falta instalar el proyector multimodal emparejado"; return new(null, true); }
        var tools = await Task.Run(()=>FindMediaTools(engine),token);
        if (tools is null) { nativeMediaReport = "Medios pendientes: falta el manifiesto verificado de FFmpeg/ffprobe"; return new(null, true); }
        var options = await Task.Run(()=>SpeechTools.Resolve(configured, paths.ModelPath, tools.Ffmpeg),token);
        string profile = NativeMediaProfile(textProfile, options, tools);
        var sidecar = await Task.Run(()=>new MultimodalStore(NativeMediaStorePath,coordinatorHealth),token);
        var definition=new MediaPlanDefinition(textProfile,profile,options,automatic?0:10,scope=="Documentos");
        var planner=new MediaWorkPlanner(store,semanticJobs!,sidecar,graph,NativeMediaStorePath);
        var plan=await planner.PrepareAsync(definition,dispatcher,token);
        mediaEmpty=plan.Empty;mediaCurrent=plan.Current;mediaPlanned=plan.Documents;mediaProcessed=plan.Current;
        semanticTotal+=plan.Documents+plan.Unavailable;semanticDone+=plan.Current+plan.Unavailable;semanticDeferred+=plan.Unavailable;
        pdfEncoded=pdfReused=0;
        var pass=new NativeMediaPass(plan,tools,sidecar,graph);
        if(nativeMediaWarningPath.Length>0&&await Task.Run(()=>IsCurrentEmptyMediaWarning(nativeMediaWarningPath),token))
        {nativeMediaWarning="";nativeMediaWarningPath="";}
        UpdateNativeMediaPass(pass);
        return new(pass, plan.Unavailable>0);
    }
    bool IsCurrentEmptyMediaWarning(string path)
    {try{return store.CanAccessPath(path)&&new FileInfo(path).Length==0;}catch(Exception error) when(error is IOException or UnauthorizedAccessException){return false;}}
    void UpdateNativeMediaPass(NativeMediaPass pass) => nativeMediaReport =
        $"Medios: {pass.Saved}/{pass.Total} archivos guardados · {pass.Encoded + pdfEncoded} unidades calculadas · {pass.Reused + pdfReused} reutilizadas · {pass.Errors} errores; límites y cobertura por resultado";

    // One existing checkpoint quantum: at most four PDF pages, sixty seconds of
    // timeline, or one image. Each quantum returns to the global selector.
    async Task<MediaUnitState> IndexNativeMediaUnit(NativeMediaPass pass,IndexedDocument doc,CancellationToken token)
    {
        var executor=new MediaUnitExecutor(store,semanticJobs!,pass.Sidecar,pass.Graph);
        var result=await Task.Run(()=>executor.RunAsync(pass.Definition,doc,new MediaUnitExecution
        {
            Wait=ct=>WaitForMediaTurn(ct),
            Preparing=()=>SemanticUi(()=>{semanticStatus=UiText.TranslateLabel("Preparando multimedia · ")+doc.Title;UpdateStatus();}),
            Run=async(kind,lease,check,ct)=>kind switch
            {
                MediaQuantumKind.Pdf=>await IndexPdfMedia(doc,pass.TextProfile,pass.Profile,pass.Tools,pass.Options,pass.Sidecar,lease,ct,check),
                MediaQuantumKind.Timeline=>await IndexTimedMedia(doc,pass.Profile,pass.Tools,pass.Options,pass.Sidecar,lease,ct,check),
                _=>await IndexImageMedia(pass,doc,lease,check,ct)
            }
        },token),token);
        if(result.PublishedNow){pass.Saved++;mediaCurrent++;}
        if(result.State==MediaUnitState.Committed&&nativeMediaWarningPath==doc.Path){nativeMediaWarning="";nativeMediaWarningPath="";}
        if(result.State==MediaUnitState.Failed)
        {
            pass.Errors++;semanticErrors++;nativeMediaWarningPath=doc.Path;
            nativeMediaWarning="Archivo multimedia pendiente: "+doc.Title+" · "+result.Reason+" · reintento automático en "+result.RetryAfter!.Value.TotalMinutes.ToString("0")+" min.";
        }
        UpdateNativeMediaPass(pass);return result.State;
    }
    async Task<bool> IndexImageMedia(NativeMediaPass pass,IndexedDocument doc,SemanticJobLease lease,Action checkpoint,CancellationToken token)
    {
        var options=pass.Options;var tools=pass.Tools;
        var reader=new NativeMediaReader(options,Environment.ProcessPath!,tools.Ffmpeg,tools.Ffprobe,tools.Pdf);
        async IAsyncEnumerable<ImagePiece> Read([System.Runtime.CompilerServices.EnumeratorCancellation]CancellationToken ct)
        {await foreach(var piece in reader.Read(doc,ct))yield return new(piece.Bytes,piece.Channel);}
        var processor=new ImageMediaProcessor(pass.Sidecar,semanticJobs!,store.IsMediaCurrent);
        await processor.RunAsync(doc,pass.Profile,lease,new ImageExecution
        {
            Read=Read,State=()=>new(reader.Coverage,reader.Detail),Wait=WaitForMediaTurn,CheckBudget=ct=>SemanticUiAsync(()=>CheckResourceBudget(ct)),GraphCheckpoint=checkpoint,
            Encode=async(piece,ct)=>
            {
                var session=await SemanticUiAsync(()=>ReadyWorker(ct));var batch=await session.EmbedMedia(piece.Bytes,NativeMediaKind.Image,ct);
                if(batch.Vectors.Length!=1)throw new InvalidDataException("Cantidad de vectores de imagen incompatible.");
                return new(batch.ProfileId+"|"+NativeMediaReader.Contract(options,tools.Ffmpeg,tools.Ffprobe),batch.Vectors[0],batch.Metrics.Request.TotalMilliseconds);
            },
            Progress=activity=>SemanticUi(()=>
            {
                pass.Encoded+=activity.Encoded;pass.Reused+=activity.Reused;mediaEmbedMilliseconds+=activity.Milliseconds;
                semanticLastUse=lastSemanticActivity=DateTime.UtcNow;semanticStatus=UiText.TranslateLabel("Imagen · ")+doc.Title;UpdateNativeMediaPass(pass);UpdateStatus();
            })
        },token);return true;
    }
    List<SemanticHit> FindNativeMedia(float[] vector,string textProfile,string? root,CancellationToken token,MediaOptions options,string scope,bool audioOnly=false,float[]? textQuery=null,SearchQuery? queryPlan=null,int resultLimit=100)
    {
        if(!CurrentEngineOptions.Native||!options.NativeMultimodalEnabled||!File.Exists(NativeMediaStorePath))return [];
        var tools=FindMediaTools();if(tools is null)return [];
        // Route repair is independently supervised; an interactive lookup never hashes originals.
        var sidecar=new MultimodalStore(NativeMediaStorePath,coordinatorHealth);string profile=NativeMediaProfile(textProfile,options,tools);
        return sidecar.Search(vector,profile,root,d=>queryPlan?.Matches(d.Path,d.Stamp,d.Bytes)!=false&&InSemanticScope(d.Path,scope)&&store.IsMediaCurrent(new(d.Path,d.Title,d.Root,d.Stamp,d.Bytes,RevisionEpoch:d.RevisionEpoch)),token,audioOnly,textQuery,resultLimit);
    }
}
