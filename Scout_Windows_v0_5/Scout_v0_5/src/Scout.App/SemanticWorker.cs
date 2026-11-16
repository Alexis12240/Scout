using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
namespace Scout;
internal sealed class SemanticWorker : IDisposable
{
    internal const string Model="google/embeddinggemma-2";
    internal const string Revision="914f7f89142e33e77833254d9c9b90c3cef7303b";
    internal const int Dimension=256;
    readonly SemaphoreSlim gate=new(1);
    readonly string python;
    Process? process;
    internal sealed record Reply(bool Ok,string? Error,string? Model,string? Revision,int Dimension,string? Profile,float[][]? Vectors);
    internal SemanticWorker(string python){this.python=python;}
    void Start()
    {
        if(process is {HasExited:false})return;
        if(!File.Exists(python))throw new InvalidOperationException("Instala primero el módulo opcional con INSTALAR_SEMANTICA.cmd.");
        var script=Path.Combine(AppContext.BaseDirectory,"semantic","embedding_worker.py");
        var info=new ProcessStartInfo(python){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        info.ArgumentList.Add("-u");info.ArgumentList.Add(script);info.Environment["PYTHONUTF8"]="1";info.Environment["HF_HUB_DISABLE_TELEMETRY"]="1";info.Environment["TOKENIZERS_PARALLELISM"]="false";
        process=Process.Start(info)??throw new InvalidOperationException("No se pudo iniciar el proceso de embeddings.");
        process.ErrorDataReceived+=(_,_)=>{};process.BeginErrorReadLine();
    }
    async Task<Reply> Request(object request,CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            Start();await process!.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request));await process.StandardInput.FlushAsync();
            var line=await process.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(TimeSpan.FromMinutes(20),token);
            if(line is null)throw new InvalidOperationException("El proceso de embeddings terminó. Comprueba el instalador opcional y sus dependencias.");
            var reply=JsonSerializer.Deserialize<Reply>(line,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new InvalidOperationException("Respuesta de embeddings inválida.");
            if(!reply.Ok)throw new InvalidOperationException(reply.Error??"Error de embeddings.");
            if(reply.Model!=Model||reply.Revision!=Revision||reply.Dimension!=Dimension)throw new InvalidOperationException("El backend no coincide con el modelo/revisión/dimensión del índice.");
            return reply;
        }
        catch(OperationCanceledException){Stop();throw;}
        catch(TimeoutException){Stop();throw;}
        finally{gate.Release();}
    }
    internal Task<Reply> Info(CancellationToken token)=>Request(new{op="info",id=Guid.NewGuid().ToString()},token);
    internal async Task<float[][]> Embed(string[] texts,string kind,CancellationToken token)
    {var r=await Request(new{op="embed",id=Guid.NewGuid().ToString(),texts,kind},token);if(r.Vectors is null||r.Vectors.Length!=texts.Length)throw new InvalidOperationException("Faltan vectores en la respuesta.");return r.Vectors;}
    void Stop(){try{if(process is {HasExited:false})process.Kill(true);}catch{}process?.Dispose();process=null;}
    public void Dispose()=>Stop();
}
