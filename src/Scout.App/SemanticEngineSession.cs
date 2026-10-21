using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

internal sealed record SemanticEngineOptions(string Backend,string Device,string NativeDevice,string NativeRuntimePath,string NativeModelPath,string Mode)
{
    internal bool Native=>Backend.Equals("LlamaCpp",StringComparison.OrdinalIgnoreCase);
    internal string Key=>string.Join("\n",Backend,Device,NativeDevice,NativeRuntimePath,NativeModelPath,Mode);
}
internal sealed record SemanticEngineInfo(string Profile,int Dimension);
internal interface ISemanticEngineAdapter : IDisposable
{
    Action<string>? Progress {set;}
    Task<SemanticEngineInfo> Info(CancellationToken token);
    Task<float[][]> Embed(string[] texts,string kind,CancellationToken token);
    Task<EmbeddingBatch> EmbedMedia(byte[] bytes,NativeMediaKind kind,CancellationToken token)=>throw new NotSupportedException("Multimodalidad requiere llama.cpp nativo.");
    string DeviceDescription {get;}
    string Telemetry=>"Sin muestra";
    string PowerDescription=>"Pendiente";
    string LastDiagnostic=>"";
    string PythonPath=>"No aplica al motor nativo";
    int? ProcessId=>null;
    long MemoryBytes=>0;
    double LastLoadMilliseconds=>0;
    double LastEncodeMilliseconds=>0;
    int LastBatchSize=>0;
    bool LastWasCalibration=>false;
}

/// <summary>One immutable settings snapshot and one verified profile per task/session.</summary>
internal sealed class SemanticEngineSession : IDisposable
{
    readonly ISemanticEngineAdapter adapter;
    readonly BackendOrchestrator orchestrator=BackendOrchestrator.Process;
    readonly CancellationTokenSource lifetime=new();
    readonly string dataDirectory;
    bool disposed;
    internal SemanticEngineOptions Options {get;}
    internal string? ActiveProfile {get;private set;}
    internal string? StorePath=>!Options.Native?Path.Combine(dataDirectory,"semantic.sqlite"):ActiveProfile is null?null:NativeStorePath(dataDirectory,ActiveProfile);
    internal string BackendDescription=>Options.Native?"llama.cpp Q8 · experimental · índice separado":"PyTorch FP32 · índice de referencia";
    internal Action<string>? Progress{set=>adapter.Progress=value;}
    internal bool RequestActive{get;private set;}
    internal int? ProcessId=>adapter.ProcessId;
    internal long NativeCommitBudgetBytes=>adapter is NativeSemanticEngineAdapter native?native.CommitBudgetBytes:LlamaEmbeddingBackend.NativeMemoryBudget();
    internal bool MultimodalActive=>adapter is NativeSemanticEngineAdapter native&&native.MultimodalActive;
    internal long MemoryBytes=>adapter.MemoryBytes;
    internal string PythonPath=>adapter.PythonPath;
    internal string DeviceDescription=>adapter.DeviceDescription;
    internal string PowerDescription=>adapter.PowerDescription;
    internal string Telemetry=>adapter.Telemetry;
    internal string LastDiagnostic=>adapter.LastDiagnostic;
    internal double LastLoadMilliseconds=>adapter.LastLoadMilliseconds;
    internal double LastEncodeMilliseconds=>adapter.LastEncodeMilliseconds;
    internal int LastBatchSize=>adapter.LastBatchSize;
    internal bool LastWasCalibration=>adapter.LastWasCalibration;
    internal static bool ReferenceAvailable
    {
        get
        {
#if SCOUT_NATIVE_ONLY
            return false;
#else
            return true;
#endif
        }
    }
    static ISemanticEngineAdapter CreateAdapter(SemanticEngineOptions options,string directory)
    {
        if(options.Native)return new NativeSemanticEngineAdapter(options);
        if(!options.Backend.Equals("Pytorch",StringComparison.OrdinalIgnoreCase))throw new ArgumentException("Motor semántico desconocido.");
#if SCOUT_NATIVE_ONLY
        throw new NotSupportedException("El perfil PyTorch anterior se conserva, pero esta edición utiliza llama.cpp. Elige el motor nativo en Preferencias o usa una compilación de referencia para continuar el índice FP32. No se han cambiado tus preferencias ni tus vectores.");
#else
        return new PytorchSemanticEngineAdapter(options,directory);
#endif
    }
    internal SemanticEngineSession(SemanticEngineOptions options,string dataDirectory):this(options,dataDirectory,CreateAdapter(options,dataDirectory)){}
    internal SemanticEngineSession(SemanticEngineOptions options,string dataDirectory,ISemanticEngineAdapter adapter)
    {
        if(!options.Native&&!options.Backend.Equals("Pytorch",StringComparison.OrdinalIgnoreCase))throw new ArgumentException("Motor semántico desconocido.");
        Options=options;this.dataDirectory=Path.GetFullPath(dataDirectory);this.adapter=adapter;
    }
    internal static string NativeStorePath(string directory,string profile)
    {
        if(string.IsNullOrWhiteSpace(profile))throw new ArgumentException("Falta el perfil nativo verificado.");
        return Path.Combine(Path.GetFullPath(directory),"semantic-native-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile))).ToLowerInvariant()+".sqlite");
    }
    void Verify(SemanticEngineInfo info)
    {
        if(info.Dimension!=SemanticModelContract.Dimension||string.IsNullOrWhiteSpace(info.Profile))throw new InvalidDataException("Perfil o dimensión del motor inválidos.");
        if(ActiveProfile is not null&&ActiveProfile!=info.Profile)throw new InvalidDataException("El perfil del motor cambió durante la sesión; no se mezclarán vectores.");
        ActiveProfile=info.Profile;
    }
    internal async Task<SemanticEngineInfo> Info(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed,this);using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);using var admission=await orchestrator.AcquireAsync(BackendWorkKind.Query,linked.Token).ConfigureAwait(false);
        try{RequestActive=true;var info=await adapter.Info(linked.Token).ConfigureAwait(false);Verify(info);return info;}
        finally{RequestActive=false;}
    }
    internal async Task<float[][]> Embed(string[] texts,string kind,CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed,this);if(kind is not ("document" or "query" or "similarity")||kind=="similarity"&&!Options.Native)throw new ArgumentException("Tipo de entrada semántica desconocido.");
        if(texts.Length is <1 or >8)throw new ArgumentException("El lote debe contener entre uno y ocho textos.");
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);using var admission=await orchestrator.AcquireAsync(kind=="document"?BackendWorkKind.Text:BackendWorkKind.Query,linked.Token).ConfigureAwait(false);
        try
        {
            RequestActive=true;if(ActiveProfile is null)Verify(await adapter.Info(linked.Token).ConfigureAwait(false));
            var vectors=await adapter.Embed(texts,kind,linked.Token).ConfigureAwait(false);
            if(vectors.Length!=texts.Length||vectors.Any(v=>v.Length!=SemanticModelContract.Dimension||v.Any(n=>!float.IsFinite(n))||v.All(n=>n==0)))throw new InvalidDataException("El motor devolvió vectores inválidos.");
            return vectors;
        }
        finally{RequestActive=false;}
    }
    public void Dispose(){if(disposed)return;disposed=true;lifetime.Cancel();adapter.Dispose();}
    internal async Task<EmbeddingBatch> EmbedMedia(byte[] bytes,NativeMediaKind kind,CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);using var admission=await orchestrator.AcquireAsync(BackendWorkKind.Media,linked.Token).ConfigureAwait(false);
        try{RequestActive=true;if(ActiveProfile is null)Verify(await adapter.Info(linked.Token).ConfigureAwait(false));return await adapter.EmbedMedia(bytes,kind,linked.Token).ConfigureAwait(false);}
        finally{RequestActive=false;}
    }
}

#if !SCOUT_NATIVE_ONLY
internal sealed class PytorchSemanticEngineAdapter : ISemanticEngineAdapter
{
    readonly SemanticWorker worker;
    internal PytorchSemanticEngineAdapter(SemanticEngineOptions options,string directory)
    {worker=new SemanticWorker(Path.Combine(directory,"semantic-runtime",".venv","Scripts","python.exe")){DevicePolicy=options.Device,Threads=options.Mode=="Economico"?2:4,MaximumPerformance=options.Mode=="Máximo rendimiento"};}
    public Action<string>? Progress{set=>worker.Progress=value;}
    public async Task<SemanticEngineInfo> Info(CancellationToken token){var info=await worker.Info(token);return new(info.Profile??"",info.Dimension);}
    public Task<float[][]> Embed(string[] texts,string kind,CancellationToken token)=>worker.Embed(texts,kind,token);
    public string DeviceDescription=>worker.DeviceDescription;
    public string Telemetry=>worker.Telemetry;
    public string PowerDescription=>worker.PowerDescription;
    public string LastDiagnostic=>worker.LastDiagnostic;
    public string PythonPath=>worker.PythonPath;
    public int? ProcessId=>worker.ProcessId;
    public long MemoryBytes=>worker.MemoryBytes;
    public double LastLoadMilliseconds=>worker.LastLoadMilliseconds;
    public double LastEncodeMilliseconds=>worker.LastEncodeMilliseconds;
    public int LastBatchSize=>worker.LastBatchSize;
    public bool LastWasCalibration=>worker.LastWasCalibration;
    public void Dispose()=>worker.Dispose();
}
#endif

internal sealed class NativeSemanticEngineAdapter : ISemanticEngineAdapter
{
    readonly SemanticEngineOptions options;readonly SemanticPowerGate power=new();
    readonly Func<CancellationToken,Task<LlamaPinnedRuntime>> createRuntime;
    readonly Func<LlamaBackendOptions,IEmbeddingBackend> createBackend;
    LlamaPinnedRuntime? runtime;IReadOnlyList<LlamaDevice>? devices;IEmbeddingBackend? backend;string? deviceId,profile;bool startupReported,forceCpuAfterFailure;
    readonly HashSet<string> initializedDevices=new(StringComparer.Ordinal),failedDevices=new(StringComparer.Ordinal);
    readonly object lifecycle=new();bool disposed;bool mediaRequested;
    public Action<string>? Progress{private get;set;}
    internal Func<bool?> ReadOnBattery{get;set;}=SemanticPower.OnBattery;
    internal Func<DateTimeOffset> Clock{get;set;}=()=>DateTimeOffset.UtcNow;
    public string DeviceDescription{get;private set;}="Nativo experimental · sin iniciar";
    public string Telemetry{get;private set;}="Sin muestra nativa";
    public string PowerDescription{get;private set;}="Pendiente";
    public string LastDiagnostic{get;private set;}="";
    public int? ProcessId=>(backend as INativeEmbeddingBackend)?.ProcessId;
    internal long CommitBudgetBytes=>(backend as INativeEmbeddingBackend)?.CommitBudgetBytes??LlamaEmbeddingBackend.NativeMemoryBudget();
    internal bool MultimodalActive=>(backend as INativeEmbeddingBackend)?.HasProjector==true;
    public long MemoryBytes{get{try{if(ProcessId is not int pid)return 0;using var process=Process.GetProcessById(pid);return process.WorkingSet64;}catch{return 0;}}}
    public double LastLoadMilliseconds{get;private set;}
    public double LastEncodeMilliseconds{get;private set;}
    public int LastBatchSize{get;private set;}
    internal NativeSemanticEngineAdapter(SemanticEngineOptions options):this(options,token=>CreateRuntime(options,token),o=>new NativeWorkerBackend(o)){}
    internal NativeSemanticEngineAdapter(SemanticEngineOptions options,Func<CancellationToken,Task<LlamaPinnedRuntime>> runtimeFactory,Func<LlamaBackendOptions,IEmbeddingBackend> backendFactory)
    {this.options=options;createRuntime=runtimeFactory;createBackend=backendFactory;}
    static Task<LlamaPinnedRuntime> CreateRuntime(SemanticEngineOptions options,CancellationToken token)
    {
        var paths=ResolveRuntimePaths(options,AppContext.BaseDirectory);
        return LlamaPinnedRuntime.CreateAsync(paths.RuntimePath,paths.ModelPath,token);
    }
    internal static (string RuntimePath,string ModelPath) ResolveRuntimePaths(SemanticEngineOptions options,string appBase)
    {
        string server=options.NativeRuntimePath,model=options.NativeModelPath;
        if((string.IsNullOrWhiteSpace(server)||string.IsNullOrWhiteSpace(model))&&LlamaPinnedRuntime.TryFindKnownEvaluation(appBase,out var foundServer,out var foundModel))
        {if(string.IsNullOrWhiteSpace(server))server=foundServer;if(string.IsNullOrWhiteSpace(model))model=foundModel;}
        return(server,model);
    }
    static SemanticAdapterKind? Classify(LlamaDevice device)
    {
        if(device.Integrated is bool integrated)return integrated?SemanticAdapterKind.Integrated:SemanticAdapterKind.Nvidia;
        if(device.Name.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase))return SemanticAdapterKind.Nvidia;
        // This is the tested integrated adapter, not every AMD GPU.
        if(device.Name.Equals("AMD Radeon(TM) Graphics",StringComparison.OrdinalIgnoreCase))return SemanticAdapterKind.Integrated;
        return null;
    }
    async Task Ensure(CancellationToken token)
    {
        runtime??=await createRuntime(token).ConfigureAwait(false);
        int threads=options.Mode=="Economico"?2:4;
        // The actual adapter defines its full pinned profile. It excludes device
        // ID, so switching AC/battery preserves this native index's identity.
        if(profile is null){using var template=new BackendProfileProbe(createBackend(runtime.CreateOptions("none",threads)));profile=template.Backend.Profile.Id;}
        bool onBattery=power.Resolve(ReadOnBattery(),Clock());var preference=SemanticDevicePolicy.ParsePreference(options.NativeDevice);
        bool integratedAuto=options.NativeDevice.Trim().Equals("Auto con integrada",StringComparison.OrdinalIgnoreCase);
        bool conservativeBattery=preference==SemanticDevicePreference.Auto&&!integratedAuto&&onBattery;
        if(preference!=SemanticDevicePreference.Cpu&&!forceCpuAfterFailure&&!conservativeBattery)
        {
            devices??=await runtime.EnumerateDevicesAsync(token).ConfigureAwait(false);
        }
        var available=(devices??Array.Empty<LlamaDevice>()).Where(d=>!failedDevices.Contains(d.Id)).ToArray();
        LlamaDevice? Find(SemanticAdapterKind kind)=>available.FirstOrDefault(d=>Classify(d)==kind);
        // Enumeration proposes a candidate, never a validated capability. Only
        // successful initialization below admits it to the policy's proven set.
        var candidate=forceCpuAfterFailure||preference==SemanticDevicePreference.Cpu||conservativeBattery?null:preference switch
        {
            SemanticDevicePreference.Auto=>onBattery?Find(SemanticAdapterKind.Integrated):Find(SemanticAdapterKind.Nvidia)??(integratedAuto?Find(SemanticAdapterKind.Integrated):null),
            SemanticDevicePreference.Nvidia=>Find(SemanticAdapterKind.Nvidia),
            SemanticDevicePreference.Integrated=>Find(SemanticAdapterKind.Integrated),
            _=>null
        };
        if(candidate is null&&(preference is SemanticDevicePreference.Nvidia or SemanticDevicePreference.Integrated))
            throw new InvalidOperationException("El dispositivo nativo solicitado no aparece en el inventario del runtime. No se ha utilizado CPU como sustituto.");
        string target=candidate?.Id??"none";
        try{await EnsureDevice(target,candidate?.Name??"CPU · llama.cpp",threads,token).ConfigureAwait(false);}
        catch(Exception ex) when(preference==SemanticDevicePreference.Auto&&target!="none"&&CanFallback(ex,token))
        {Invalidate(target,ex);await EnsureDevice("none","CPU · llama.cpp",threads,token).ConfigureAwait(false);}
        catch(Exception ex) when(target!="none"&&CanFallback(ex,token))
        {throw new InvalidOperationException("No se pudo inicializar el dispositivo nativo solicitado. No se ha sustituido por CPU: "+ex.Message,ex);}
        var capabilities=new List<SemanticDeviceCapability>{new("none","CPU · llama.cpp",SemanticAdapterKind.Cpu,SemanticBackend.LlamaCppCpu,profile,initializedDevices.Contains("none"))};
        foreach(var device in devices??Array.Empty<LlamaDevice>())if(Classify(device) is SemanticAdapterKind adapter)capabilities.Add(new(device.Id,device.Name,adapter,SemanticBackend.LlamaCppVulkan,profile,initializedDevices.Contains(device.Id)&&!failedDevices.Contains(device.Id)));
        var selection=SemanticDevicePolicy.Select(new(forceCpuAfterFailure||conservativeBattery?"CPU":options.NativeDevice,onBattery,profile),capabilities);
        PowerDescription=(forceCpuAfterFailure?"Auto · fallo de GPU: CPU como alternativa estable para esta sesión. ":conservativeBattery?"Auto en batería: CPU por política conservadora, sin solicitar inventario de GPU. La integrada requiere elegir Auto con integrada o Integrada; no se ha demostrado ahorro energético. ":selection.Reason)+" Calidad nativa experimental; no equivale a FP32.";
    }
    async Task EnsureDevice(string target,string name,int threads,CancellationToken token)
    {
        IEmbeddingBackend? previous;bool reuse;
        lock(lifecycle){ObjectDisposedException.ThrowIf(disposed,this);previous=backend;reuse=deviceId==target&&previous is not null;if(!reuse)backend=null;}
        if(reuse){await previous!.StartAsync(token).ConfigureAwait(false);return;}
        if(previous is not null)await previous.DisposeAsync().ConfigureAwait(false);
        Progress?.Invoke("Preparando llama.cpp experimental · "+name);DeviceDescription="Nativo experimental · preparando "+name;
        var nativeOptions=runtime!.CreateOptions(target,threads);
        if(mediaRequested)nativeOptions=nativeOptions with{Projector=new LlamaArtifact(Path.Combine(Path.GetDirectoryName(runtime.ModelPath)!,"mmproj-embeddinggemma-2-Q8_0.gguf"),LlamaBackendOptions.PinnedProjectorSha256),ProjectorDevice=target,StartupTimeout=TimeSpan.FromMinutes(3),RequestTimeout=TimeSpan.FromMinutes(3)};
        var candidate=createBackend(nativeOptions);
        if(candidate.Profile.Id!=profile){await candidate.DisposeAsync().ConfigureAwait(false);throw new InvalidDataException("Perfil nativo distinto al cambiar dispositivo.");}
        try
        {
            await candidate.StartAsync(token).ConfigureAwait(false);token.ThrowIfCancellationRequested();
            lock(lifecycle){ObjectDisposedException.ThrowIf(disposed,this);backend=candidate;deviceId=target;initializedDevices.Add(target);startupReported=false;DeviceDescription="llama.cpp · "+name+" · experimental";}
        }
        catch{await candidate.DisposeAsync().ConfigureAwait(false);throw;}
    }
    static bool CanFallback(Exception error,CancellationToken token)
    {
        if(token.IsCancellationRequested||error is OperationCanceledException or InvalidDataException or ArgumentException or ObjectDisposedException)return false;
        if(error is System.Net.Http.HttpRequestException request)return request.StatusCode is null||(int)request.StatusCode.Value is >=500 and <=599;
        return error is TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception or IOException;
    }
    void Invalidate(string target,Exception error)
    {
        failedDevices.Add(target);initializedDevices.Remove(target);forceCpuAfterFailure=true;LastDiagnostic="Fallo de "+target+": "+error.Message+" · Se reintentará el mismo lote en CPU, con el mismo perfil.";
    }
    async Task<EmbeddingBatch> RequestBatch(string[] texts,string kind,CancellationToken token)
    {
        var result=await backend!.EmbedAsync(texts,kind switch{"document"=>EmbeddingInputKind.Document,"similarity"=>EmbeddingInputKind.MultimodalQuery,"code"=>EmbeddingInputKind.CodeQuery,_=>EmbeddingInputKind.SearchQuery},token).ConfigureAwait(false);
        if(result.ProfileId!=profile)throw new InvalidDataException("La respuesta nativa no coincide con el perfil de esta sesión.");
        return result;
    }
    async Task<EmbeddingBatch> RequestWithFallback(string[] texts,string kind,CancellationToken token)
    {
        try{return await RequestBatch(texts,kind,token).ConfigureAwait(false);}
        catch(Exception ex) when(SemanticDevicePolicy.ParsePreference(options.NativeDevice)==SemanticDevicePreference.Auto&&deviceId is not (null or "none")&&CanFallback(ex,token))
        {
            Invalidate(deviceId!,ex);await Ensure(token).ConfigureAwait(false);
            return await RequestBatch(texts,kind,token).ConfigureAwait(false);
        }
    }
    public async Task<SemanticEngineInfo> Info(CancellationToken token){try{await Ensure(token).ConfigureAwait(false);return new(backend!.Profile.Id,backend.Profile.Dimension);}catch(Exception ex){LastDiagnostic=ex.Message;throw;}}
    public async Task<EmbeddingBatch> EmbedMedia(byte[] bytes,NativeMediaKind kind,CancellationToken token)
    {
        if(!mediaRequested)
        {
            // Retire the text-only process before admitting the larger model.
            mediaRequested=true;IEmbeddingBackend? previous;
            lock(lifecycle){previous=backend;backend=null;deviceId=null;}
            if(previous is not null)await previous.DisposeAsync().ConfigureAwait(false);
        }
        await Ensure(token).ConfigureAwait(false);
        if(backend is not INativeEmbeddingBackend native)throw new NotSupportedException("El adaptador no admite medios.");
        EmbeddingBatch result;
        try{result=await native.EmbedMediaAsync(bytes,kind,token).ConfigureAwait(false);}
        catch(Exception ex) when(SemanticDevicePolicy.ParsePreference(options.NativeDevice)==SemanticDevicePreference.Auto&&deviceId is not (null or "none")&&CanFallback(ex,token))
        {
            Invalidate(deviceId!,ex);await Ensure(token).ConfigureAwait(false);
            result=await ((INativeEmbeddingBackend)backend!).EmbedMediaAsync(bytes,kind,token).ConfigureAwait(false);
        }
        LastEncodeMilliseconds=result.Metrics.Request.TotalMilliseconds;LastBatchSize=1;
        Telemetry=$"EmbeddingGemma 2 · {kind} directo · {LastEncodeMilliseconds:F0} ms · índice 256 dimensiones";
        return result;
    }
    public async Task<float[][]> Embed(string[] texts,string kind,CancellationToken token)
    {
        try
        {
            await Ensure(token).ConfigureAwait(false);var result=await RequestWithFallback(texts,kind,token).ConfigureAwait(false);
            LastLoadMilliseconds=startupReported?0:result.Metrics.Startup.TotalMilliseconds;startupReported=true;LastEncodeMilliseconds=result.Metrics.Request.TotalMilliseconds;
            // The pinned v2 backend submits one text per HTTP/native microlot;
            // Metrics.Inputs is the outer checkpoint batch, not the microlot.
            LastBatchSize=1;
            Telemetry=$"llama.cpp experimental · {result.Metrics.Inputs} textos · {result.Metrics.Request.TotalMilliseconds:F0} ms · dimensión nativa {result.Metrics.NativeDimension}, índice {SemanticModelContract.Dimension}";
            return result.Vectors;
        }
        catch(Exception ex){LastDiagnostic=ex.Message;throw;}
    }
    public void Dispose(){IEmbeddingBackend? current;lock(lifecycle){if(disposed)return;disposed=true;current=backend;backend=null;}if(current is not null)current.DisposeAsync().AsTask().GetAwaiter().GetResult();}
    sealed class BackendProfileProbe:IDisposable
    {
        internal readonly IEmbeddingBackend Backend;internal BackendProfileProbe(IEmbeddingBackend backend){Backend=backend;}
        public void Dispose()=>Backend.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
