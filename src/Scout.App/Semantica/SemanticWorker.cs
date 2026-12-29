using Scout.Core;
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
    readonly object processLifecycle=new();
    bool disposed;
    readonly string python;
    readonly SemanticPowerGate powerGate=new();
    bool? startedOnBattery;
    internal Func<bool?> ReadOnBattery {get;set;}=SemanticPower.OnBattery;
    internal Func<DateTimeOffset> Clock {get;set;}=()=>DateTimeOffset.UtcNow;
    internal string PowerDescription {get;private set;}="Alimentación pendiente";
    internal Action<string>? Progress {get;set;}
    internal int? ProcessId{get{var owned=process;try{return owned is {HasExited:false}?owned.Id:null;}catch{return null;}}}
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
    ProcessResourceJob? resourceJob;
    string? sessionProfile;
    internal sealed record Reply(bool Ok,string? Error,string? Model,string? Revision,int Dimension,string? Profile,float[][]? Vectors,string? Device,string? Gpu_Name,string? Device_Note,string? Id,double Gpu_Allocated_Mb,double Gpu_Reserved_Mb,double Gpu_Peak_Mb,double Load_Ms=0,double Encode_Ms=0,int Batch_Size=0,string? Tuning=null,bool Tuning_Performed=false);
    internal SemanticWorker(string python){this.python=python;}
    void Start(bool onBattery)
    {
        lock(processLifecycle)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            if(process is {HasExited:false})return;
            if(!File.Exists(python))throw new InvalidOperationException("Instala primero el módulo opcional con INSTALAR_SEMANTICA.cmd.");
            var script=Path.Combine(AppContext.BaseDirectory,"semantic","embedding_worker.py");
            if(!File.Exists(script))throw new InvalidOperationException("El motor Python de referencia no está incluido en esta versión. Selecciona llama.cpp o usa la edición de referencia; se conserva el índice anterior.");
            // Owned Scout worker: reference build only, bound to the resource job
            // and stopped with this engine; it inherits Scout's directory unchanged.
            var info=new ProcessStartInfo(python){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
            info.ArgumentList.Add("-u");info.ArgumentList.Add(script);info.Environment["SCOUT_DEVICE"]=DevicePolicy.ToLowerInvariant();info.Environment["SCOUT_OWNER_PID"]=Environment.ProcessId.ToString();info.Environment["SCOUT_THREADS"]=Threads.ToString();info.Environment["PYTHONUTF8"]="1";info.Environment["HF_HUB_DISABLE_TELEMETRY"]="1";info.Environment["TOKENIZERS_PARALLELISM"]="false";
            info.Environment["SCOUT_PERFORMANCE"]=MaximumPerformance?"maximum":"standard";
            info.Environment["SCOUT_ON_BATTERY"]=onBattery?"1":"0";
            Stop();
            resourceJob=new ProcessResourceJob(4L*1024*1024*1024,Threads<=2?20:50);
            try{process=Process.Start(info)??throw new InvalidOperationException("No se pudo iniciar el proceso de embeddings.");resourceJob.Assign(process);}
            catch{Stop();throw;}
            startedOnBattery=onBattery;
            process.ErrorDataReceived+=(_,e)=>{if(!string.IsNullOrWhiteSpace(e.Data))LastDiagnostic=e.Data.Length>300?e.Data[^300..]:e.Data;};process.BeginErrorReadLine();
        }
    }
    async Task<Reply> Request(object request,CancellationToken token)
    {
        await gate.WaitAsync(token);
        Task<Reply>? pendingReply=null;bool query=false;
        try
        {
            using var expected=JsonSerializer.SerializeToDocument(request);var expectedId=expected.RootElement.GetProperty("id").GetString();
            query=expected.RootElement.TryGetProperty("kind",out var kind)&&kind.GetString()=="query";
            RequestActive=true;
            var onBattery=powerGate.Resolve(ReadOnBattery(),Clock());
            bool automatic=DevicePolicy.Equals("Auto",StringComparison.OrdinalIgnoreCase);
            // The request semaphore is held: previous work has completed, so no
            // in-flight batch is discarded to change the power policy.
            await Task.Run(()=>
            {
                if(automatic&&process is {HasExited:false}&&startedOnBattery!=onBattery)Stop();
                Start(onBattery);
            },token).ConfigureAwait(false);
            PowerDescription=automatic?(onBattery?"Auto · batería / ahorro: CPU":"Auto · corriente: NVIDIA si CUDA está disponible"):$"Dispositivo manual: {DevicePolicy}";
            await process!.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request));await process.StandardInput.FlushAsync();
            pendingReply=ReadReply(process,expectedId);
            // Keep one non-cancelled reader: abandoning a partial JSON line would
            // misalign the next request. Cancellation waits only for a bounded drain.
            _=pendingReply.ContinueWith(task=>{_ = task.Exception;},TaskContinuationOptions.OnlyOnFaulted);
            var reply=await pendingReply.WaitAsync(TimeSpan.FromMinutes(20),token);
            sessionProfile=reply.Profile;
            DeviceDescription=(reply.Device??"desconocido")+" · "+(reply.Gpu_Name??reply.Device_Note??"");
            Telemetry=reply.Device=="cuda"?$"PyTorch GPU: {reply.Gpu_Allocated_Mb:F0} MB asignados · {reply.Gpu_Reserved_Mb:F0} MB reservados · pico {reply.Gpu_Peak_Mb:F0} MB. Presupuesto del asignador: 80% de VRAM; no incluye otros procesos.":"CPU · sin asignaciones CUDA de este worker";
            if(MaximumPerformance)Telemetry+="\n"+(reply.Device=="cuda"?reply.Tuning??"Pendiente de calibración":"Máximo rendimiento en CPU: lote limitado a cuatro textos; sin calibración CUDA.");
            LastLoadMilliseconds=reply.Load_Ms;LastEncodeMilliseconds=reply.Encode_Ms;LastBatchSize=reply.Batch_Size;
            LastWasCalibration=reply.Tuning_Performed;
            return reply;
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested&&query&&pendingReply is not null)
        {
            try{await pendingReply.WaitAsync(TimeSpan.FromSeconds(5));}
            catch{Stop();}
            throw;
        }
        catch(OperationCanceledException){Stop();throw;}
        catch(TimeoutException){Stop();throw;}
        catch(Exception){Stop();throw;}
        finally{RequestActive=false;gate.Release();}
    }
    async Task<Reply> ReadReply(Process owned,string? expectedId)
    {
        while(true)
        {
            var line=await owned.StandardOutput.ReadLineAsync().ConfigureAwait(false);
            if(line is null)throw new InvalidOperationException("El proceso de embeddings terminó.");
            using var document=JsonDocument.Parse(line);
            if(document.RootElement.TryGetProperty("event",out var evt)){Progress?.Invoke(evt.GetString()??"");continue;}
            var reply=JsonSerializer.Deserialize<Reply>(line,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new InvalidOperationException("Respuesta de embeddings inválida.");
            if(reply.Id!=expectedId||!reply.Ok||reply.Model!=Model||reply.Revision!=Revision||reply.Dimension!=Dimension||string.IsNullOrWhiteSpace(reply.Profile)||(sessionProfile is not null&&reply.Profile!=sessionProfile))
                throw new InvalidOperationException(reply.Error??"Respuesta de worker incompatible con la solicitud o su perfil.");
            return reply;
        }
    }
    internal Task<Reply> Info(CancellationToken token)=>Request(new{op="info",id=Guid.NewGuid().ToString()},token);
    internal async Task<float[][]> Embed(string[] texts,string kind,CancellationToken token)
    {var r=await Request(new{op="embed",id=Guid.NewGuid().ToString(),texts,kind},token);if(r.Vectors is null||r.Vectors.Length!=texts.Length)throw new InvalidOperationException("Faltan vectores en la respuesta.");return r.Vectors;}
    // Kill may race a worker that is already exiting; stopping stays best effort.
    void Stop(){lock(processLifecycle){try{if(process is {HasExited:false})process.Kill(true);}catch{}process?.Dispose();process=null;resourceJob?.Dispose();resourceJob=null;}}
    public void Dispose(){lock(processLifecycle){disposed=true;Stop();}}
}
