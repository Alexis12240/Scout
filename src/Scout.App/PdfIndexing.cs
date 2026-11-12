using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    readonly CancellationTokenSource pdfTextLifetime=new();
    PdfTextCoordinator? pdfTextCoordinator;
    readonly object pdfTextGate=new();
    PdfTextCoordinator PdfText{get{lock(pdfTextGate)return pdfTextCoordinator??=new(store,new PdfTextProcessReader(),mediaDatabase:NativeMediaStorePath);}}
    int pdfEncoded,pdfReused;
    string pdfTextStatus=UiText.TranslateLabel("Texto PDF por páginas: pendiente de comprobar");
    async Task UpdatePdfTextCoverage()
    {
        var state=await Task.Run(()=>PdfText.Coverage());
        SemanticUi(()=>pdfTextStatus=UiText.Format($"Texto PDF por páginas: {CoveragePercent(state.Pages,state.Total)} · {state.Pages:N0}/{state.Total:N0} páginas registradas · {state.Pending:N0} documentos incompletos")+(state.Unknown>0?UiText.Format($" · {state.Unknown:N0} totales aún desconocidos"):"")+UiText.TranslateLabel(" · totales de PDF abiertos hasta ahora"));
    }
    async Task<PdfTextProgress> ExtractPdfTextBatch(IndexedDocument doc,int count,CancellationToken token)
    {
        SemanticUi(()=>pdfTextStatus=UiText.Format($"Texto PDF · {doc.Title}"));
        var progress=await Task.Run(()=>PdfText.ExtractAsync(doc,count,token),token);await UpdatePdfTextCoverage();return progress;
    }
    Task RunPdfTextMaintenance()=>backendActivities.RunAsync(RunPdfTextMaintenanceCore);
    async Task RunPdfTextMaintenanceCore()
    {
        try
        {
            await backgroundMaintenance.RunAsync(BackgroundMaintenanceKind.PdfText,CaptureMaintenanceContext(),async ct=>
            {
                var advanced=await Catalog.ContinuePdfTextAsync(settings.Roots.ToArray(),ct);
                await UpdatePdfTextCoverage();return advanced;
            },pdfTextLifetime.Token);
        }
        catch(BackgroundMaintenanceScopeChangedException){}
        catch(OperationCanceledException) when(pdfTextLifetime.IsCancellationRequested||catalogConfigurationChanging){}
        catch(Exception ex){pdfTextStatus=UiText.TranslateLabel("Texto PDF pendiente: ")+ex.GetType().Name;}
    }
    async Task<bool> IndexPdfMedia(IndexedDocument doc,string textProfile,string profile,NativeMediaTools tools,MediaOptions options,MultimodalStore sidecar,SemanticJobLease lease,CancellationToken token,Action? graphCheckpoint=null)
    {
        var pages=new PdfPageTextStore(store.PdfTextPath);
        var processor=new PdfMediaProcessor(sidecar,pages,semanticJobs!,store.IsMediaCurrent);
        async IAsyncEnumerable<PdfVisualPage> Read(int first,int total,int count,[System.Runtime.CompilerServices.EnumeratorCancellation]CancellationToken ct)
        {
            var local=JsonSerializer.Deserialize<MediaOptions>(JsonSerializer.Serialize(options))!;local.MaxPages=count;
            var reader=new NativeMediaReader(local,Environment.ProcessPath!,tools.Ffmpeg,tools.Ffprobe,tools.Pdf);
            await foreach(var piece in reader.Read(doc,ct,first,total))
                yield return new(piece.Page??throw new InvalidDataException("Falta página del PDF."),piece.Bytes);
        }
        var result=await processor.RunAsync(doc,textProfile,profile,options,lease,new PdfMediaExecution
        {
            Read=Read,EnsureText=(count,ct)=>ExtractPdfTextBatch(doc,count,ct),
            Wait=WaitForMediaTurn,CheckBudget=ct=>SemanticUiAsync(()=>CheckResourceBudget(ct)),GraphCheckpoint=graphCheckpoint,
            Ocr=(page,image,captured,ct)=>RunPdfPageOcr(doc,page,image,captured,ct),
            EncodeVisual=async(page,ct)=>
            {
                var session=await SemanticUiAsync(()=>ReadyWorker(ct));var batch=await session.EmbedMedia(page.Bytes,NativeMediaKind.Image,ct);
                if(batch.Vectors.Length!=1)throw new InvalidDataException("Cantidad de vectores visual PDF incompatible.");
                return new(batch.ProfileId+"|"+NativeMediaReader.Contract(options,tools.Ffmpeg,tools.Ffprobe),batch.Vectors[0],batch.Metrics.Request.TotalMilliseconds);
            },
            EncodeText=async(input,ct)=>
            {
                var session=await SemanticUiAsync(()=>ReadyWorker(ct));long started=System.Diagnostics.Stopwatch.GetTimestamp();
                var vectors=await session.Embed(new[]{input},"document",ct);
                if(vectors.Length!=1)throw new InvalidDataException("Cantidad de vectores de texto PDF incompatible.");
                return new(session.ActiveProfile??"",vectors[0],System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            },
            Progress=activity=>SemanticUi(()=>
            {
                pdfEncoded+=activity.Encoded;pdfReused+=activity.Reused;mediaEmbedMilliseconds+=activity.Milliseconds;
                if(activity.Encoded+activity.Reused>0)semanticLastUse=DateTime.UtcNow;
                string stage=activity.Stage switch{"visual"=>UiText.TranslateLabel("imagen"),"ocr"=>UiText.TranslateLabel("OCR selectivo"),"pdf_text"=>UiText.TranslateLabel("texto"),"pdf_ocr"=>UiText.TranslateLabel("texto reconocido"),_=>UiText.TranslateLabel("página")};
                semanticStatus=activity.Stage=="published"?UiText.Format($"PDF · {doc.Title} · {Percentage(activity.Page,activity.Total)} páginas guardadas"):UiText.Format($"PDF · {doc.Title} · página {activity.Page:N0}/{activity.Total:N0} · {stage}");
                UpdateStatus();
            })
        },token);
        if(!result.Complete&&result.Completed==result.Total)SemanticUi(()=>{semanticStatus=UiText.Format($"PDF · {doc.Title} · páginas disponibles · OCR pendiente de reintento");UpdateStatus();});
        return result.Complete;
    }
}
