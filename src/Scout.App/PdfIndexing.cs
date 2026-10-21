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
    readonly SemaphoreSlim pdfTextGate=new(1);
    readonly CancellationTokenSource pdfTextLifetime=new();
    bool pdfTextBusy;
    int pdfEncoded,pdfReused;
    string pdfTextStatus="Texto PDF por páginas: pendiente de comprobar";
    async Task<PdfTextProgress> ExtractPdfTextBatch(IndexedDocument doc,int count,CancellationToken token)
    {
        await pdfTextGate.WaitAsync(token);
        string temporary=Path.Combine(Path.GetTempPath(),"Scout-pdf-text-"+Guid.NewGuid().ToString("N"));
        try
        {
            var pages=await Task.Run(()=>new PdfPageTextStore(store.PdfTextPath),token);
            var progress=await Task.Run(()=>pages.Progress(doc),token);
            if(progress.Total>0&&progress.Completed>=progress.Total)return progress;
            if(!await Task.Run(()=>store.IsMediaCurrent(doc),token))throw new IOException("El PDF cambió antes de extraer el lote.");
            Directory.CreateDirectory(temporary);string request=Path.Combine(temporary,"request.json"),response=Path.Combine(temporary,"response.json");
            await File.WriteAllTextAsync(request,JsonSerializer.Serialize(new PdfPageTextWorker.Request(doc.Path,doc.Stamp,doc.Bytes,progress.Completed+1,Math.Clamp(count,1,100))),token);
            pdfTextStatus=$"Texto PDF · {doc.Title} · desde página {progress.Completed+1}";
            await NativeMediaReader.Run(Environment.ProcessPath!,new[]{"--pdf-text-worker",request,response},temporary,token);
            if(new FileInfo(response).Length>32*1024*1024)throw new IOException("El lote de texto PDF superó el presupuesto de salida.");
            var batch=JsonSerializer.Deserialize<PdfTextBatch>(await File.ReadAllTextAsync(response,token))??throw new InvalidDataException("Lote PDF inválido.");
            await Task.Run(()=>pages.Commit(doc,progress.Completed,batch,()=>store.IsMediaCurrent(doc)),token);
            var state=await Task.Run(pages.State,token);
            pdfTextStatus=$"Texto PDF por páginas: {CoveragePercent(state.Pages,state.Total)} · {state.Pages:N0}/{state.Total:N0} páginas registradas · {state.Pending:N0} documentos incompletos"+(state.Unknown>0?$" · {state.Unknown:N0} totales aún desconocidos":"")+" · totales de PDF abiertos hasta ahora";
            return new(progress.Completed+batch.Pages.Count,batch.TotalPages);
        }
        finally{pdfTextGate.Release();try{if(Directory.Exists(temporary))Directory.Delete(temporary,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    async Task RunPdfTextMaintenance()
    {
        if(ManualInitialization||exiting||paused||pdfTextBusy||!indexReady||queryBusy||foregroundSearches>0)return;
        pdfTextBusy=true;var token=pdfTextLifetime.Token;
        try
        {
            var pages=await Task.Run(()=>new PdfPageTextStore(store.PdfTextPath),token);
            await Task.Run(()=>DerivedMediaRelocation.Relocate(store,NativeMediaStorePath,token),token);
            var catalog=await Task.Run(()=>store.MediaDocuments().Where(d=>Path.GetExtension(d.Path).Equals(".pdf",StringComparison.OrdinalIgnoreCase)).ToArray(),token);
            var doc=await Task.Run(()=>pages.Next(catalog),token);
            if(doc is null)return;
            try{await ExtractPdfTextBatch(doc,20,token);}
            catch(Exception ex) when(ex is IOException or InvalidOperationException or TimeoutException or JsonException)
            {await Task.Run(()=>pages.Fail(doc,ex.Message),token);pdfTextStatus=$"Texto PDF pendiente · {doc.Title}: {ex.Message}";}
        }
        catch(OperationCanceledException){}
        catch(Exception ex){pdfTextStatus="No se pudo continuar texto PDF: "+ex.Message;}
        finally{pdfTextBusy=false;}
    }
    async Task<bool> IndexPdfMedia(IndexedDocument doc,string textProfile,string profile,NativeMediaTools tools,MediaOptions options,MultimodalStore sidecar,SemanticJobLease lease,CancellationToken token,Action? graphCheckpoint=null)
    {
        string processor=PdfProcessor(options);
        var progress=await Task.Run(()=>sidecar.PdfProgress(doc,profile,processor),token);
        var textPages=await Task.Run(()=>new PdfPageTextStore(store.PdfTextPath),token);
        var text=await Task.Run(()=>textPages.Progress(doc),token);
        int target=progress.Completed+Math.Min(options.MaxPages,4);
        while(text.Total==0||text.Completed<Math.Min(target,text.Total))text=await ExtractPdfTextBatch(doc,20,token);
        int total=text.Total;
        // Small turns keep large books from occupying a complete automatic pass.
        var readerOptions=JsonSerializer.Deserialize<MediaOptions>(JsonSerializer.Serialize(options))!;readerOptions.MaxPages=Math.Min(options.MaxPages,4);
        var reader=new NativeMediaReader(readerOptions,Environment.ProcessPath!,tools.Ffmpeg,tools.Ffprobe,tools.Pdf);
        await foreach(var piece in reader.Read(doc,token,progress.Completed,total))
        {
            await WaitForIndexTurn(token,()=>{semanticJobs!.Renew(lease);graphCheckpoint?.Invoke();});
            if(!await Task.Run(()=>store.IsMediaCurrent(doc),token))throw new IOException("El PDF cambió durante el lote.");
            int page=piece.Page??throw new InvalidDataException("Falta página del PDF.");
            semanticStatus=$"PDF · {doc.Title} · página {page:N0}/{total:N0}";UpdateStatus();
            var units=new List<MediaVectorUnit>();string key=Convert.ToHexString(SHA256.HashData(piece.Bytes));
            var vector=await Task.Run(()=>sidecar.CachedPublished(key,profile,doc),token);
            if(vector is null)
            {
                await CheckResourceBudget(token);var session=await ReadyWorker(token);var result=await session.EmbedMedia(piece.Bytes,piece.Kind,token);await CheckResourceBudget(token);
                if(profile!=result.ProfileId+"|"+NativeMediaReader.Contract(options,tools.Ffmpeg,tools.Ffprobe))throw new InvalidDataException("Perfil visual PDF incompatible.");
                vector=result.Vectors[0];mediaEmbedMilliseconds+=result.Metrics.Request.TotalMilliseconds;pdfEncoded++;semanticLastUse=DateTime.UtcNow;await Task.Run(()=>sidecar.Cache(key,profile,vector),token);
            }
            else pdfReused++;
            units.Add(new(key,"pdf_visual",page,null,null,vector));
            var pageText=(await Task.Run(()=>textPages.Read(doc,page,1),token)).Pages.Single();
            var ocr=options.PdfSelectiveOcrEnabled&&pageText.NeedsOcr?await ReadPdfPageOcr(doc,page,piece.Bytes,pageText.Text,textPages,options,token):null;
            var texts=new[]{(Text:pageText.Text,Channel:"pdf_text"),(Text:ocr?.Text??"",Channel:"pdf_ocr")};
            foreach(var channel in texts)
            foreach(string chunk in SemanticMath.Chunks(channel.Text))
            {
                token.ThrowIfCancellationRequested();if(string.IsNullOrWhiteSpace(chunk))continue;await WaitForIndexTurn(token,()=>{semanticJobs!.Renew(lease);graphCheckpoint?.Invoke();});
                string input="title: "+doc.Title+" | text: "+chunk;
                string textKey="pdf-text:"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(textProfile+"\n"+input)));
                var textVector=await Task.Run(()=>sidecar.Cached(textKey,profile),token);
                if(textVector is null)
                {
                    await CheckResourceBudget(token);var session=await ReadyWorker(token);long started=System.Diagnostics.Stopwatch.GetTimestamp();textVector=(await session.Embed(new[]{input},"document",token))[0];mediaEmbedMilliseconds+=System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;await CheckResourceBudget(token);
                    if(session.ActiveProfile!=textProfile)throw new InvalidDataException("Perfil textual PDF incompatible.");
                    pdfEncoded++;semanticLastUse=DateTime.UtcNow;await Task.Run(()=>sidecar.Cache(textKey,profile,textVector),token);
                }
                else pdfReused++;
                var region=channel.Channel=="pdf_ocr"?ocr?.Evidence.FirstOrDefault()?.Region:null;
                units.Add(new(textKey,channel.Channel,page,null,null,textVector,region));
            }
            var state=new MediaDocumentState(doc.Path,doc.Title,doc.Root,doc.Stamp,doc.Bytes,profile,page==total?"complete":"partial",$"{page:N0}/{total:N0} páginas visuales y de texto semántico · continuación automática por página",doc.RevisionEpoch);
            await Task.Run(()=>semanticJobs!.Checkpoint(lease,page,()=>store.IsMediaCurrent(doc),()=>sidecar.PublishPdfPage(state,page,total,units,()=>store.IsMediaCurrent(doc),processor),commit:page==total),token);
            progress=new(page,total);semanticStatus=$"PDF · {doc.Title} · {Percentage(page,total)} páginas guardadas";UpdateStatus();
        }
        if(progress.Completed<total){semanticJobs!.Yield(lease);RequestAutomaticSemantics();return false;}
        return true;
    }
}
