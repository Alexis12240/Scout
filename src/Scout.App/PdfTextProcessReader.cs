using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

// Native IPC adapter only; the coordinator owns ordering, revision and SQL.
internal sealed class PdfTextProcessReader:IPdfTextBatchReader
{
    public async Task<PdfTextBatch> ReadAsync(PdfPageTextWorker.Request request,CancellationToken token)
    {
        string work=Path.Combine(Path.GetTempPath(),"Scout-pdf-text-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(work);
        try
        {
            string input=Path.Combine(work,"request.json"),output=Path.Combine(work,"response.json");
            await File.WriteAllTextAsync(input,JsonSerializer.Serialize(request),token);
            await NativeMediaReader.Run(Environment.ProcessPath!,new[]{"--pdf-text-worker",input,output},work,token);
            if(new FileInfo(output).Length>32*1024*1024)throw new IOException("El lote de texto PDF superó el presupuesto de salida.");
            return JsonSerializer.Deserialize<PdfTextBatch>(await File.ReadAllTextAsync(output,token))??throw new InvalidDataException("Lote PDF inválido.");
        }
        finally{try{Directory.Delete(work,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
}
