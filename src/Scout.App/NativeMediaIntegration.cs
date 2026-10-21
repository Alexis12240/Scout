using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

internal sealed record NativeMediaTools(MediaArtifact Ffmpeg,MediaArtifact Ffprobe,NativePdfTools? Pdf=null)
{
    internal static NativeMediaTools? Load(string modelPath)
    {
        if(!Path.IsPathFullyQualified(modelPath))return null;
        string manifest=Path.Combine(Path.GetDirectoryName(modelPath)!,"media-tools.json");
        if(!File.Exists(manifest)||new FileInfo(manifest).Length>32768)return null;
        var tools=JsonSerializer.Deserialize<NativeMediaTools>(File.ReadAllText(manifest));
        return tools is not null&&tools.Ffmpeg.IsConfigured&&tools.Ffprobe.IsConfigured?tools:null;
    }
}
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
            if(File.Exists(NativeMediaStorePath))
            {
                string? textProfile=semanticVerifiedProfile;var options=settings.Media;var tools=FindMediaTools();
                var snapshot=await Task.Run(()=>{var sidecar=new MultimodalStore(NativeMediaStorePath);return(State:sidecar.State(),Pages:textProfile is null||tools is null?default:sidecar.PdfState(NativeMediaProfile(textProfile,options,tools),PdfProcessor(options)),Timeline:textProfile is null||tools is null?default:sidecar.TimelineState(NativeMediaProfile(textProfile,options,tools)));});
                var s=snapshot.State;var p=snapshot.Pages;var t=snapshot.Timeline;
                nativeMediaStoredSummary=$"Multimedia guardada: {s.Documents:N0} archivos · {s.Units:N0} unidades visuales/texto/audio · {s.Partial:N0} coberturas parciales (vigencia y acceso se verifican al buscar)"+
                    (p.Total>0?$"\nPDF visual y semántico por páginas: {CoveragePercent(p.Completed,p.Total)} · {p.Completed:N0}/{p.Total:N0} páginas registradas · {p.Pending:N0} documentos por continuar":"")+
                    (t.Duration>0?$"\nAudio/video · línea temporal: {CoveragePercent(t.Completed,t.Duration)} · {t.Completed:F1}/{t.Duration:F1} s examinados · {t.Pending} archivos por continuar; video por frames muestreados":"");
            }
        }
        catch(Exception ex){nativeMediaStoredSummary="Multimedia: no se pudo consultar el estado guardado · "+ex.Message;}
        finally{nativeMediaSummarySampling=false;}
    }
    string NativeMediaSummary()
    {
        if(!CurrentEngineOptions.Native||!settings.Media.NativeMultimodalEnabled)return "Multimedia nativa desactivada para el motor elegido";
        SampleNativeMediaSummary();
        return nativeMediaStoredSummary+"\n"+nativeMediaReport;
    }
    NativeMediaTools? FindMediaTools()
    {
        var paths=NativeSemanticEngineAdapter.ResolveRuntimePaths(CurrentEngineOptions,AppContext.BaseDirectory);
        return NativeMediaTools.Load(paths.ModelPath);
    }
    static string CompatibleMediaTextProfile(string profile)=>profile.Contains("|ipc-b11671-v1",StringComparison.Ordinal)?profile[..profile.IndexOf("|ipc-b11671-v1",StringComparison.Ordinal)]:profile;
    static string NativeMediaProfile(string textProfile,MediaOptions options,NativeMediaTools tools)=>
        CompatibleMediaTextProfile(textProfile)+"|media-v1|mmproj:"+LlamaBackendOptions.PinnedProjectorSha256+"|image-tokens=70-280|marker-only|first256-l2|"+NativeMediaReader.Contract(options,tools.Ffmpeg,tools.Ffprobe);
    async Task IndexNativeMedia(string textProfile,CancellationToken token)
    {
        if(!CurrentEngineOptions.Native||!settings.Media.NativeMultimodalEnabled)return;
        var paths=NativeSemanticEngineAdapter.ResolveRuntimePaths(CurrentEngineOptions,AppContext.BaseDirectory);
        string projector=Path.Combine(Path.GetDirectoryName(paths.ModelPath)!,"mmproj-embeddinggemma-2-Q8_0.gguf");
        if(!File.Exists(projector)){nativeMediaReport="Medios pendientes: falta instalar el proyector multimodal emparejado";return;}
        var tools=FindMediaTools();if(tools is null){nativeMediaReport="Medios pendientes: falta el manifiesto verificado de FFmpeg/ffprobe";return;}
        var options=SpeechTools.Resolve(settings.Media,paths.ModelPath,tools.Ffmpeg);
        string profile=NativeMediaProfile(textProfile,options,tools);var sidecar=new MultimodalStore(NativeMediaStorePath);
        await Task.Run(()=>DerivedMediaRelocation.Relocate(store,NativeMediaStorePath,token),token);
        var catalog=(await Task.Run(store.MediaDocuments,token)).Where(d=>InSemanticScope(d.Path)).ToArray();
        var empty=catalog.Where(d=>d.Bytes==0).ToArray();mediaEmpty=0;
        foreach(var doc in empty)
        {
            token.ThrowIfCancellationRequested();
            if(await Task.Run(()=>semanticJobs!.ExcludeEmpty(doc,profile,()=>store.IsMediaCurrent(doc)),token))mediaEmpty++;
            if(nativeMediaWarningPath==doc.Path){nativeMediaWarning="";nativeMediaWarningPath="";}
        }
        var documents=catalog.Where(d=>d.Bytes>0).ToArray();
        pdfEncoded=pdfReused=0;int saved=0,reused=0,encoded=0,errors=0,admitted=0;var slice=System.Diagnostics.Stopwatch.StartNew();semanticTotal+=documents.Length;mediaPlanned=documents.Length;
        await Task.Run(()=>semanticJobs!.RearmImageDimensionRetries(profile),token);
        var current=await Task.Run(()=>sidecar.CurrentPaths(documents,profile,PdfProcessor(options),TimelineContract(options)),token);
        saved=mediaCurrent=current.Count;semanticDone+=current.Count;mediaProcessed=current.Count;
        string cursor=await Task.Run(()=>semanticJobs!.Cursor(profile),token);int position=Array.FindIndex(documents,d=>d.Path.Equals(cursor,StringComparison.OrdinalIgnoreCase));
        var ordered=documents.Skip(position+1).Concat(documents.Take(position+1)).ToArray();
        foreach(var doc in ordered)
        {
            await WaitForIndexTurn(token);
            if(current.Contains(doc.Path)){DerivedWorkSession.ReconcilePublished(store,doc,profile+"|"+(MediaFormats.IsAudioVideo(doc.Path)?TimelineContract(options):PdfProcessor(options)));continue;}
            if(automaticSemanticRunning&&(admitted>=8||(admitted>0&&slice.Elapsed>TimeSpan.FromSeconds(30)))){RequestAutomaticSemantics();break;}
            if(!await Task.Run(()=>store.IsMediaCurrent(doc),token)){semanticDone++;mediaProcessed++;continue;}
            var lease=await Task.Run(()=>semanticJobs!.Claim(semanticJobs.Enqueue(doc,profile,rebuildMissing:true)),token);if(lease is null){semanticDeferred++;semanticDone++;mediaProcessed++;continue;}
            await using var job=new SemanticJobSession(semanticJobs!,lease);
            await using var work=await DerivedWorkSession.BeginAsync(store,doc,profile+"|"+(MediaFormats.IsAudioVideo(doc.Path)?TimelineContract(options):PdfProcessor(options)),token);
            if(work is null){semanticDeferred++;continue;}
            admitted++;semanticStatus="Preparando multimedia · "+doc.Title;nativeMediaReport=$"Medios: {mediaProcessed}/{mediaPlanned} archivos revisados · preparando {doc.Title}";UpdateStatus();
            try
            {
                if(Path.GetExtension(doc.Path).Equals(".pdf",StringComparison.OrdinalIgnoreCase)||MediaFormats.IsAudioVideo(doc.Path))
                {
                    bool complete=MediaFormats.IsAudioVideo(doc.Path)?await IndexTimedMedia(doc,profile,tools,options,sidecar,lease,token,work.Checkpoint):await IndexPdfMedia(doc,textProfile,profile,tools,options,sidecar,lease,token,work.Checkpoint);
                    if(complete){work.Complete();saved++;mediaCurrent++;}
                    semanticDone++;mediaProcessed++;
                    await Task.Run(()=>semanticJobs!.Cursor(profile,doc.Path),token);
                    semanticJobReport=await Task.Run(()=>semanticJobs!.Report(),token);UpdateStatus();
                    continue;
                }
                var reader=new NativeMediaReader(options,Environment.ProcessPath!,tools.Ffmpeg,tools.Ffprobe,tools.Pdf);var units=new List<MediaVectorUnit>();
                await foreach(var piece in reader.Read(doc,token))
                {
                    await WaitForIndexTurn(token,()=>{job.Check();if(!store.IsMediaCurrent(doc))throw new IOException("El archivo multimedia cambió.");work.Checkpoint();});
                    job.Check();
                    semanticStatus=$"Multimedia · {doc.Title} · {piece.Channel}"+(piece.Page is int page?$" · página {page}":piece.Start is double start?$" · {start:F1} s":"");UpdateStatus();
                    string key=Convert.ToHexString(SHA256.HashData(piece.Bytes));var vector=sidecar.Cached(key,profile);
                    if(vector is null)
                    {
                        await CheckResourceBudget(token);var session=await ReadyWorker(token);var result=await session.EmbedMedia(piece.Bytes,piece.Kind,token);await CheckResourceBudget(token);
                        if(profile!=result.ProfileId+"|"+NativeMediaReader.Contract(options,tools.Ffmpeg,tools.Ffprobe))throw new InvalidDataException("Perfil multimedia inesperado.");
                        vector=result.Vectors[0];mediaEmbedMilliseconds+=result.Metrics.Request.TotalMilliseconds;encoded++;semanticLastUse=DateTime.UtcNow;
                    }
                    else reused++;
                    units.Add(new(key,piece.Channel,piece.Page,piece.Start,piece.End,vector));var checkpoint=vector;
                    semanticJobs!.Checkpoint(lease,units.Count,()=>store.IsMediaCurrent(doc),()=>sidecar.Cache(key,profile,checkpoint));
                    nativeMediaReport=$"Medios: {saved}/{documents.Length} archivos guardados · {encoded} unidades calculadas · {reused} reutilizadas · {errors} errores";lastSemanticActivity=DateTime.UtcNow;UpdateStatus();
                }
                var state=new MediaDocumentState(doc.Path,doc.Title,doc.Root,doc.Stamp,doc.Bytes,profile,reader.Coverage,reader.Detail,doc.RevisionEpoch);
                semanticJobs!.Checkpoint(lease,units.Count,()=>store.IsMediaCurrent(doc),()=>sidecar.Publish(state,units,()=>store.IsMediaCurrent(doc)),commit:true);work.Complete();saved++;mediaCurrent++;
                if(nativeMediaWarningPath==doc.Path){nativeMediaWarning="";nativeMediaWarningPath="";}
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested){semanticJobs!.Retry(lease,"Multimedia interrumpida; se conserva caché de unidades.");throw;}
            catch(SemanticResourceBudgetException){semanticJobs!.Retry(lease,"Presupuesto multimedia excedido; avance conservado.");throw;}
            catch(Exception ex) when(ex is IOException or InvalidOperationException or System.Net.Http.HttpRequestException or TimeoutException or JsonException or OperationCanceledException)
            {
                string reason=ex is OperationCanceledException?"Tiempo máximo por archivo excedido":ex.Message;
                string message=doc.Title+" · "+reason;
                semanticJobs!.Retry(lease,message,TimeSpan.FromMinutes(30));errors++;semanticErrors++;
                nativeMediaWarningPath=doc.Path;
                nativeMediaWarning="Archivo multimedia pendiente: "+message+" · los demás archivos no se bloquean; reintento automático en 30 min.";
                nativeMediaReport="Multimedia pendiente · "+message;
            }
            await Task.Run(()=>semanticJobs!.Cursor(profile,doc.Path),token);
            semanticDone++;mediaProcessed++;semanticJobReport=semanticJobs!.Report();UpdateStatus();
        }
        nativeMediaReport=$"Medios: {saved}/{documents.Length} archivos guardados · {encoded+pdfEncoded} unidades calculadas · {reused+pdfReused} reutilizadas · {errors} errores; límites y cobertura por resultado";
    }
    List<SemanticHit> FindNativeMedia(float[] vector,string textProfile,string? root,CancellationToken token,bool audioOnly=false,float[]? textQuery=null,SearchQuery? queryPlan=null)
    {
        if(!CurrentEngineOptions.Native||!settings.Media.NativeMultimodalEnabled||!File.Exists(NativeMediaStorePath))return [];
        var tools=FindMediaTools();if(tools is null)return [];
        DerivedMediaRelocation.Relocate(store,NativeMediaStorePath,token);
        var sidecar=new MultimodalStore(NativeMediaStorePath);string profile=NativeMediaProfile(textProfile,settings.Media,tools);
        return sidecar.Search(vector,profile,root,d=>queryPlan?.Matches(d.Path)!=false&&InSemanticScope(d.Path)&&store.IsMediaCurrent(new(d.Path,d.Title,d.Root,d.Stamp,d.Bytes,RevisionEpoch:d.RevisionEpoch)),token,audioOnly,textQuery);
    }
}
