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
    StatusText pdfTextStatus=UiStrings.PDFPageTextPending;
    DateTime pdfCoverageUpdatedAt=DateTime.MinValue;
    async Task UpdatePdfTextCoverage()
    {
        if(DateTime.UtcNow-pdfCoverageUpdatedAt<TimeSpan.FromSeconds(2))return;
        pdfCoverageUpdatedAt=DateTime.UtcNow;
        var state=await Task.Run(()=>PdfText.Coverage()).ConfigureAwait(false);
        RecordSemanticProgress(()=>pdfTextStatus=UiText.Get(UiStrings.PDFPageTextRecorded,CoveragePercent(state.Pages,state.Total),state.Pages,state.Total,state.Pending)+(state.Unknown>0?UiText.Get(UiStrings.TotalsStillUnknown,state.Unknown):"")+UiText.Get(UiStrings.TotalsPDFsOpenedSo));
    }
    async Task<PdfTextProgress> ExtractPdfTextBatch(IndexedDocument doc,int count,CancellationToken token)
    {
        RecordSemanticProgress(()=>pdfTextStatus=UiText.Get(UiStrings.PDFText,doc.Title));
        var progress=await Task.Run(()=>PdfText.ExtractAsync(doc,count,token),token).ConfigureAwait(false);await UpdatePdfTextCoverage().ConfigureAwait(false);return progress;
    }
    internal async Task<int> ExtractInitialPdfTextBurstAsync(int maxDocuments,CancellationToken token)
    {
        var results=await Task.Run(()=>PdfText.ExtractInitialTextBurstAsync(maxDocuments,PdfTextCoordinator.InitialPageBurst,token),token).ConfigureAwait(false);
        await UpdatePdfTextCoverage().ConfigureAwait(false);
        return results.Count(r=>r.State=="published");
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
        catch(Exception ex){pdfTextStatus=UiText.Get(UiStrings.PDFTextPending)+ex.GetType().Name;}
    }
    async Task<bool> IndexPdfMedia(NativeMediaPass pass,IndexedDocument doc,SemanticJobLease? lease,CancellationToken token,Action? graphCheckpoint=null)
    {
        var tools=pass.Tools;var options=pass.Options;var sidecar=pass.Sidecar;string textProfile=pass.TextProfile,profile=pass.Profile;
        var visualWorker=pass.GetVisualWorker();var ocrWorker=pass.GetOcrWorker();
        var pages=new PdfPageTextStore(store.PdfTextPath);
        var processor=new PdfMediaProcessor(sidecar,pages,jobs:null,store.IsMediaCurrent);
        async IAsyncEnumerable<PdfVisualPage> Read(int first,int total,int count,[System.Runtime.CompilerServices.EnumeratorCancellation]CancellationToken ct)
        {
            var local=JsonSerializer.Deserialize<MediaOptions>(JsonSerializer.Serialize(options))!;local.MaxPages=count;
            var reader=new NativeMediaReader(local,Environment.ProcessPath!,tools.Ffmpeg,tools.Ffprobe,tools.Pdf,visualWorker);
            await foreach(var piece in reader.Read(doc,ct,first,total))
                yield return new(piece.Page??throw new InvalidDataException("Falta página del PDF."),piece.Bytes);
        }
        var result=await processor.RunAsync(doc,textProfile,profile,options,lease,new PdfMediaExecution
        {
            Read=Read,EnsureText=(count,ct)=>ExtractPdfTextBatch(doc,count,ct),
            Wait=WaitForMediaTurn,CheckBudget=CheckResourceBudget,GraphCheckpoint=graphCheckpoint,
            Ocr=(page,image,captured,ct)=>RunPdfPageOcr(doc,page,image,captured,ct,ocrWorker),
            EncodeVisual=async(page,ct)=>
            {
                var session=await ReadyWorker(ct).ConfigureAwait(false);var batch=await session.EmbedMedia(page.Bytes,NativeMediaKind.Image,ct).ConfigureAwait(false);
                if(batch.Vectors.Length!=1)throw new InvalidDataException("Cantidad de vectores visual PDF incompatible.");
                return new(batch.ProfileId+"|"+NativeMediaReader.Contract(options,tools.Ffmpeg,tools.Ffprobe),batch.Vectors[0],batch.Metrics.Request.TotalMilliseconds);
            },
            EncodeText=async(input,ct)=>
            {
                var session=await ReadyWorker(ct).ConfigureAwait(false);long started=System.Diagnostics.Stopwatch.GetTimestamp();
                var vectors=await session.Embed(new[]{input},"document",ct).ConfigureAwait(false);
                if(vectors.Length!=1)throw new InvalidDataException("Cantidad de vectores de texto PDF incompatible.");
                return new(session.ActiveProfile??"",vectors[0],System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            },
            EncodeBatchMax=16,
            EncodeTextBatch=async(inputs,ct)=>
            {
                int coordinatorBatchLimit=InferenceCoordinator.MaximumTextBatchSize;
                var session=await ReadyWorker(ct).ConfigureAwait(false);long started=System.Diagnostics.Stopwatch.GetTimestamp();
                var all=new List<float[]>(inputs.Count);
                for(int offset=0;offset<inputs.Count;offset+=coordinatorBatchLimit)
                {
                    ct.ThrowIfCancellationRequested();
                    int count=Math.Min(coordinatorBatchLimit,inputs.Count-offset);
                    var slice=inputs.Skip(offset).Take(count).ToArray();
                    var vectors=await session.Embed(slice,"document",ct);
                    if(vectors.Length!=count)throw new InvalidDataException("Cantidad de vectores de texto PDF incompatible.");
                    all.AddRange(vectors);
                }
                return new(session.ActiveProfile??"",all,System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            },
            Progress=activity=>RecordSemanticProgressAndStatus(()=>
            {
                pdfEncoded+=activity.Encoded;pdfReused+=activity.Reused;mediaEmbedMilliseconds+=activity.Milliseconds;
                if(activity.Encoded+activity.Reused>0)semanticLastUse=DateTime.UtcNow;
                string stage=activity.Stage switch{"visual"=>UiText.Get(UiStrings.ImageLowercase),"ocr"=>UiText.Get(UiStrings.SelectiveOCR),"pdf_text"=>UiText.Get(UiStrings.TextLowercase),"pdf_ocr"=>UiText.Get(UiStrings.RecognizedText),_=>UiText.Get(UiStrings.PageLowercase)};
                semanticStatus=activity.Stage=="published"?UiText.Get(UiStrings.PDFPagesSaved,doc.Title,Percentage(activity.Page,activity.Total)):UiText.Get(UiStrings.PDFPage,doc.Title,activity.Page,activity.Total,stage);
            })
        },token).ConfigureAwait(false);
        if(!result.Complete&&result.Completed==result.Total)RecordSemanticProgressAndStatus(()=>{semanticStatus=UiText.Get(UiStrings.PDFPagesAvailableOCR,doc.Title);});
        return result.Complete;
    }
}
