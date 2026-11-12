using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    static string PdfProcessor(MediaOptions options)=>PdfMediaProcessor.Contract(options);
    async Task<ContentExtraction> RunPdfPageOcr(IndexedDocument doc,int page,byte[] image,MediaOptions options,CancellationToken token)
    {
        await WaitForIndexTurn(token);
        string work=Path.Combine(Path.GetTempPath(),"Scout-pdf-ocr-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(work);
        try
        {
            string png=Path.Combine(work,"page.png"),request=Path.Combine(work,"request.json"),response=Path.Combine(work,"response.json");await File.WriteAllBytesAsync(png,image,token);var f=new FileInfo(png);
            var local=JsonSerializer.Deserialize<MediaOptions>(JsonSerializer.Serialize(options))!;local.OcrEnabled=true;
            string nonce=Guid.NewGuid().ToString("N");await File.WriteAllTextAsync(request,JsonSerializer.Serialize(new MediaOcrWorker.Request(1,nonce,png,f.Length,f.LastWriteTimeUtc.Ticks,local)),token);
            SemanticUi(()=>{semanticStatus=UiText.Format($"OCR selectivo · {doc.Title} · página {page}");UpdateStatus();});
            await NativeMediaReader.Run(Environment.ProcessPath!,new[]{"--media-ocr-worker",request,response},work,token);
            if(new FileInfo(response).Length>32*1024*1024)throw new IOException("Respuesta OCR excesiva.");
            var result=JsonSerializer.Deserialize<MediaOcrWorker.Response>(await File.ReadAllTextAsync(response,token))??throw new InvalidDataException("Respuesta OCR ausente.");
            if(result.Protocol!=1||result.Nonce!=nonce||result.Size!=f.Length||result.Stamp!=f.LastWriteTimeUtc.Ticks||!result.Extraction.ExtractorProfile.StartsWith("windows-ocr-v1",StringComparison.Ordinal)||result.Extraction.BodyVersion!=local.Version(png)||result.Extraction.Text.Length>ContentReader.MaxTextChars)throw new IOException("OCR pendiente: "+result.Extraction.Reason);
            return result.Extraction;
        }
        finally{try{Directory.Delete(work,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
}
