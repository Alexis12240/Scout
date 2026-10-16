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
    internal Action<string>? Progress {get;set;}
    internal int? ProcessId=>process is {HasExited:false}?process.Id:null;
    internal string PythonPath=>python;
    internal long MemoryBytes{get{try{return process is {HasExited:false}?process.WorkingSet64:0;}catch{return 0;}}}
    internal bool RequestActive {get;private set;}
    internal int Threads {get;set;}=2;
    internal string DevicePolicy {get;set;}="Auto";
    internal bool MaximumPerformance {get;set;}
    internal string Telemetry {get;private set;}="Sin muestra";
    internal string DeviceDescription {get;private set;}="Sin comprobar";
    internal string LastDiagnostic {get;private set;}="";
    internal double LastLoadMilliseconds {get;private set;}
    internal double LastEncodeMilliseconds {get;private set;}
    internal int LastBatchSize {get;private set;}
    internal bool LastWasCalibration {get;private set;}
    Process? process;
    internal sealed record Reply(bool Ok,string? Error,string? Model,string? Revision,int Dimension,string? Profile,float[][]? Vectors,string? Device,string? Gpu_Name,string? Device_Note,string? Id,double Gpu_Allocated_Mb,double Gpu_Reserved_Mb,double Gpu_Peak_Mb,double Load_Ms=0,double Encode_Ms=0,int Batch_Size=0,string? Tuning=null,bool Tuning_Performed=false);
    internal SemanticWorker(string python){this.python=python;}
    void Start()
    {
        if(process is {HasExited:false})return;
        if(!File.Exists(python))throw new InvalidOperationException("Instala primero el módulo opcional con INSTALAR_SEMANTICA.cmd.");
        var script=Path.Combine(AppContext.BaseDirectory,"semantic","embedding_worker.py");
        var info=new ProcessStartInfo(python){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        info.ArgumentList.Add("-u");info.ArgumentList.Add(script);info.Environment["SCOUT_DEVICE"]=DevicePolicy.ToLowerInvariant();info.Environment["SCOUT_OWNER_PID"]=Environment.ProcessId.ToString();info.Environment["SCOUT_THREADS"]=Threads.ToString();info.Environment["PYTHONUTF8"]="1";info.Environment["HF_HUB_DISABLE_TELEMETRY"]="1";info.Environment["TOKENIZERS_PARALLELISM"]="false";
        info.Environment["SCOUT_PERFORMANCE"]=MaximumPerformance?"maximum":"standard";
        process=Process.Start(info)??throw new InvalidOperationException("No se pudo iniciar el proceso de embeddings.");
        process.ErrorDataReceived+=(_,e)=>{if(!string.IsNullOrWhiteSpace(e.Data))LastDiagnostic=e.Data.Length>300?e.Data[^300..]:e.Data;};process.BeginErrorReadLine();
    }
    async Task<Reply> Request(object request,CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            using var expected=JsonSerializer.SerializeToDocument(request);var expectedId=expected.RootElement.GetProperty("id").GetString();
            RequestActive=true;Start();await process!.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request));await process.StandardInput.FlushAsync();
            string? line;
            while(true){line=await process.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(TimeSpan.FromMinutes(20),token);if(line is null)break;using var document=JsonDocument.Parse(line);if(document.RootElement.TryGetProperty("event",out var evt)){Progress?.Invoke(evt.GetString()??"");continue;}break;}
            if(line is null)throw new InvalidOperationException("El proceso de embeddings terminó. Comprueba el instalador opcional y sus dependencias.");
            var reply=JsonSerializer.Deserialize<Reply>(line,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new InvalidOperationException("Respuesta de embeddings inválida.");
            if(reply.Id!=expectedId)throw new InvalidOperationException("El worker respondió a otra solicitud; se reiniciará para reintentar.");
            if(!reply.Ok)throw new InvalidOperationException(reply.Error??"Error de embeddings.");
            if(reply.Model!=Model||reply.Revision!=Revision||reply.Dimension!=Dimension)throw new InvalidOperationException("El backend no coincide con el modelo/revisión/dimensión del índice.");
            DeviceDescription=(reply.Device??"desconocido")+" · "+(reply.Gpu_Name??reply.Device_Note??"");
            Telemetry=reply.Device=="cuda"?$"PyTorch GPU: {reply.Gpu_Allocated_Mb:F0} MB asignados · {reply.Gpu_Reserved_Mb:F0} MB reservados · pico {reply.Gpu_Peak_Mb:F0} MB. Presupuesto del asignador: 80% de VRAM; no incluye otros procesos.":"CPU · sin asignaciones CUDA de este worker";
            if(MaximumPerformance)Telemetry+="\n"+(reply.Device=="cuda"?reply.Tuning??"Pendiente de calibración":"Máximo rendimiento en CPU: lote limitado a cuatro textos; sin calibración CUDA.");
            LastLoadMilliseconds=reply.Load_Ms;LastEncodeMilliseconds=reply.Encode_Ms;LastBatchSize=reply.Batch_Size;
            LastWasCalibration=reply.Tuning_Performed;
            return reply;
        }
        catch(OperationCanceledException){Stop();throw;}
        catch(TimeoutException){Stop();throw;}
        catch(Exception){Stop();throw;}
        finally{RequestActive=false;gate.Release();}
    }
    internal Task<Reply> Info(CancellationToken token)=>Request(new{op="info",id=Guid.NewGuid().ToString()},token);
    internal async Task<float[][]> Embed(string[] texts,string kind,CancellationToken token)
    {var r=await Request(new{op="embed",id=Guid.NewGuid().ToString(),texts,kind},token);if(r.Vectors is null||r.Vectors.Length!=texts.Length)throw new InvalidOperationException("Faltan vectores en la respuesta.");return r.Vectors;}
    void Stop(){try{if(process is {HasExited:false})process.Kill(true);}catch{}process?.Dispose();process=null;}
    public void Dispose()=>Stop();
}
