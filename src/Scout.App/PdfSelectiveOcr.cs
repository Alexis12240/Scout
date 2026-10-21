using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    static string PdfProcessor(MediaOptions options)=>options.PdfSelectiveOcrEnabled?"pdf-pages-selective-ocr-v2:"+options.OcrLanguage:"";
    async Task<PdfPageOcr> ReadPdfPageOcr(IndexedDocument doc,int page,byte[] image,string nativeText,PdfPageTextStore pages,MediaOptions options,CancellationToken token)
    {
        string contract=PdfProcessor(options);var cached=await Task.Run(()=>pages.ReadOcr(doc,page,contract),token);if(cached is not null)return cached;
        await WaitForIndexTurn(token);
        string work=Path.Combine(Path.GetTempPath(),"Scout-pdf-ocr-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(work);
        try
        {
            string png=Path.Combine(work,"page.png"),request=Path.Combine(work,"request.json"),response=Path.Combine(work,"response.json");await File.WriteAllBytesAsync(png,image,token);var f=new FileInfo(png);
            var local=JsonSerializer.Deserialize<MediaOptions>(JsonSerializer.Serialize(options))!;local.OcrEnabled=true;
            string nonce=Guid.NewGuid().ToString("N");await File.WriteAllTextAsync(request,JsonSerializer.Serialize(new MediaOcrWorker.Request(1,nonce,png,f.Length,f.LastWriteTimeUtc.Ticks,local)),token);
            semanticStatus=$"OCR selectivo · {doc.Title} · página {page}";UpdateStatus();
            await NativeMediaReader.Run(Environment.ProcessPath!,new[]{"--media-ocr-worker",request,response},work,token);
            if(new FileInfo(response).Length>32*1024*1024)throw new IOException("Respuesta OCR excesiva.");
            var result=JsonSerializer.Deserialize<MediaOcrWorker.Response>(await File.ReadAllTextAsync(response,token))??throw new InvalidDataException("Respuesta OCR ausente.");
            if(result.Protocol!=1||result.Nonce!=nonce||result.Size!=f.Length||result.Stamp!=f.LastWriteTimeUtc.Ticks||!result.Extraction.ExtractorProfile.StartsWith("windows-ocr-v1",StringComparison.Ordinal)||result.Extraction.BodyVersion!=local.Version(png)||result.Extraction.Text.Length>ContentReader.MaxTextChars||result.Extraction.Coverage is ExtractionCoverage.Skipped or ExtractionCoverage.Unsupported)throw new IOException("OCR pendiente: "+result.Extraction.Reason);
            var extraction=result.Extraction;var output=new StringBuilder();var evidence=new List<MediaEvidence>();int offset=0;
            string Normalize(string value)=>string.Join(" ",value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
            string digital=Normalize(nativeText);
            foreach(string line in extraction.Text.Split('\n'))
            {
                string normalized=Normalize(line);
                if(normalized.Length>0&&!digital.Contains(normalized,StringComparison.Ordinal))
                {
                    int destination=output.Length;output.Append(line).Append('\n');
                    foreach(var word in extraction.Media??[])if(word.StartUtf16>=offset&&word.StartUtf16+word.LengthUtf16<=offset+line.Length)
                        evidence.Add(word with{Channel="pdf_ocr",Page=page,StartUtf16=destination+word.StartUtf16-offset});
                }
                offset+=line.Length+1;
            }
            var ocr=new PdfPageOcr(output.ToString(),evidence,contract);await Task.Run(()=>pages.SaveOcr(doc,page,ocr,()=>store.IsMediaCurrent(doc)),token);return ocr;
        }
        finally{try{Directory.Delete(work,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
}
