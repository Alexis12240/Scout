using System;
using System.Collections.Concurrent;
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
    string Telemetry=>ScoutLocalization.Text(UiStrings.NoSample,ScoutLocalization.CurrentLanguage);
    string PowerDescription=>ScoutLocalization.Text(UiStrings.EnginePowerPending,ScoutLocalization.CurrentLanguage);
    string LastDiagnostic=>"";
    string PythonPath=>ScoutLocalization.Text(UiStrings.EnginePythonNotApplicable,ScoutLocalization.CurrentLanguage);
    int? ProcessId=>null;
    long MemoryBytes=>0;
    double LastLoadMilliseconds=>0;
    double LastEncodeMilliseconds=>0;
    string? MediaProfile=>null;
    /// <summary>The profile this engine will have, known seconds before the model finishes loading. A hint to read its
    /// index ahead, never a verification.</summary>
    Task<string> ExpectedProfile=>new TaskCompletionSource<string>().Task;
    int LastBatchSize=>0;
    bool LastWasCalibration=>false;
}

/// <summary>One immutable settings snapshot and one verified profile per task/session.</summary>
internal sealed class SemanticEngineSession : IDisposable, IAsyncDisposable
{
    readonly ISemanticEngineAdapter adapter;
    readonly InferenceCoordinator coordinator;
    readonly string dataDirectory;
    internal SemanticEngineOptions Options {get;}
    internal string NormalizedMode=>SemanticModes.Normalize(Options.Mode);
    internal string? ActiveProfile=>coordinator.Profile?.Id;
    internal Task<string> ExpectedProfile=>adapter.ExpectedProfile;
    internal string ExpectedStorePath(string profile)=>Options.Native?NativeStorePath(dataDirectory,profile):Path.Combine(dataDirectory,"semantic.sqlite");
    internal InferenceCoordinatorSnapshot Coordination=>coordinator.Snapshot;
    internal string? StorePath=>!Options.Native?Path.Combine(dataDirectory,"semantic.sqlite"):ActiveProfile is null?null:NativeStorePath(dataDirectory,ActiveProfile);
    internal string BackendDescription=>Options.Native?"llama.cpp Q8 · experimental · índice separado":"PyTorch FP32 · índice de referencia";
    internal Action<string>? Progress{set=>adapter.Progress=value;}
    internal bool RequestActive { get { var state=coordinator.Snapshot;return state.Active+state.Waiting>0; } }
    internal int? ProcessId=>adapter.ProcessId;
    internal long NativeCommitBudgetBytes=>adapter is NativeSemanticEngineAdapter native?native.CommitBudgetBytes:LlamaRuntimeContracts.NativeMemoryBudget();
    internal bool MultimodalActive=>adapter is NativeSemanticEngineAdapter native&&native.MultimodalActive;
    internal bool HasVerifiedCudaRuntime=>adapter is NativeSemanticEngineAdapter native&&native.HasVerifiedCudaRuntime;
    internal bool HasNvidiaHardware=>adapter is NativeSemanticEngineAdapter native&&native.HasNvidiaHardware;
    internal IReadOnlyList<LlamaDevice>? EnumeratedDevices=>adapter is NativeSemanticEngineAdapter native?native.EnumeratedDevices:null;
    internal string? ActiveDeviceId=>adapter is NativeSemanticEngineAdapter native?native.ActiveDeviceId:null;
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
    internal int RecommendedMaxSequences=>adapter is NativeSemanticEngineAdapter native?native.RecommendedMaxSequences:1;
    internal long CompletedBatchCount=>adapter is NativeSemanticEngineAdapter native?native.CompletedBatchCount:0;
    internal int ObserveBatchPerformance(int sequences,double elapsedMs,long memoryBytes,long memoryLimitBytes)=>
        adapter is NativeSemanticEngineAdapter native?native.ObserveBatchPerformance(sequences,elapsedMs,memoryBytes,memoryLimitBytes):1;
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
    internal static ISemanticEngineAdapter CreateAdapter(SemanticEngineOptions options,string directory,Action? onNvidiaWithoutCuda=null)
    {
        if(options.Native)
        {
            string cudaUserDir=Path.Combine(Path.GetFullPath(directory),"runtimes",LlamaPinnedRuntime.CudaDirectoryName);
            return new NativeSemanticEngineAdapter(options,cudaUserDir,onNvidiaWithoutCuda:onNvidiaWithoutCuda);
        }
        if(!options.Backend.Equals("Pytorch",StringComparison.OrdinalIgnoreCase))throw new ArgumentException("Motor semántico desconocido.");
#if SCOUT_NATIVE_ONLY
        throw new NotSupportedException("El perfil PyTorch anterior se conserva, pero esta edición utiliza llama.cpp. Elige el motor nativo en Preferencias o usa una compilación de referencia para continuar el índice FP32. No se han cambiado tus preferencias ni tus vectores.");
#else
        return new PytorchSemanticEngineAdapter(options,directory);
#endif
    }
    internal SemanticEngineSession(SemanticEngineOptions options,string dataDirectory):this(options,dataDirectory,(CoordinatorHealthSupervisor?)null){}
    internal SemanticEngineSession(SemanticEngineOptions options,string dataDirectory,CoordinatorHealthSupervisor? health,Action? onNvidiaWithoutCuda=null):this(options,dataDirectory,CreateAdapter(options,dataDirectory,onNvidiaWithoutCuda),health:health){}
    internal SemanticEngineSession(SemanticEngineOptions options,string dataDirectory,ISemanticEngineAdapter adapter,BackendOrchestrator? supervisor=null,int capacity=32,CoordinatorHealthSupervisor? health=null)
    {
        if(!options.Native&&!options.Backend.Equals("Pytorch",StringComparison.OrdinalIgnoreCase))throw new ArgumentException("Motor semántico desconocido.");
        Options=options;this.dataDirectory=Path.GetFullPath(dataDirectory);this.adapter=adapter;
        coordinator=new(new SessionRuntime(adapter),SemanticModelContract.Dimension,supervisor,capacity,health:health);
    }
    internal static string NativeStorePath(string directory,string profile)
    {
        if(string.IsNullOrWhiteSpace(profile))throw new ArgumentException("Falta el perfil nativo verificado.");
        return Path.Combine(Path.GetFullPath(directory),"semantic-native-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile))).ToLowerInvariant()+".sqlite");
    }
    internal async Task<SemanticEngineInfo> Info(CancellationToken token)
    {
        var info=await coordinator.ProfileAsync(token).ConfigureAwait(false);
        return new(info.Id,info.Dimension);
    }
    readonly object interactiveStartGate=new();
    Task<SemanticEngineInfo>? interactiveStart;
    /// <summary>Info for a typed query. Loading the model takes seconds and every keystroke cancels the
    /// previous query: the caller stops waiting, but the start goes on and the next query joins it.
    /// Retiring the session still cancels the start.</summary>
    internal Task<SemanticEngineInfo> InfoForQuery(CancellationToken token)
    {
        if(token.IsCancellationRequested)return Task.FromCanceled<SemanticEngineInfo>(token);
        Task<SemanticEngineInfo> start;
        lock(interactiveStartGate)
        {
            if(interactiveStart is null||interactiveStart.IsCompleted)
            {
                interactiveStart=Info(CancellationToken.None);
                // Every caller may have left by the time it fails; the next query starts again and reports it.
                _=interactiveStart.ContinueWith(t=>_=t.Exception,CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted,TaskScheduler.Default);
            }
            start=interactiveStart;
        }
        return start.WaitAsync(token);
    }
    internal Task<float[][]> Embed(string[] texts,string kind,CancellationToken token)
    {
        if(kind is not ("document" or "query" or "similarity" or "code")||(kind is "similarity" or "code")&&!Options.Native)
            throw new ArgumentException("Tipo de entrada semántica desconocido.");
        var inputKind=kind switch
        {
            "document"=>InferenceTextKind.Document,"query"=>InferenceTextKind.Query,
            "code"=>InferenceTextKind.Code,"similarity"=>InferenceTextKind.Similarity,
            _=>throw new ArgumentException("Tipo de entrada semántica desconocido.")
        };
        return coordinator.TextAsync(texts,inputKind,token);
    }
    internal async Task<EmbeddingBatch> EmbedMedia(byte[] bytes,NativeMediaKind kind,CancellationToken token)
    {
        if(!Enum.IsDefined(kind))throw new ArgumentOutOfRangeException(nameof(kind));
        var result=await coordinator.MediaAsync(bytes,kind==NativeMediaKind.Image?InferenceMediaKind.Image:InferenceMediaKind.Audio,token).ConfigureAwait(false);
        return new(result.ProfileId,result.Vectors,new(result.Metrics.Startup,result.Metrics.Request,
            result.Metrics.Inputs,result.Metrics.NativeDimension,result.Metrics.PromptTokens));
    }
    // Synchronous disposal starts retirement. Await DisposeAsync before admitting a
    // replacement model; the coordinator drains requests before touching its runtime.
    public void Dispose()=>coordinator.Dispose();
    public ValueTask DisposeAsync()=>coordinator.DisposeAsync();
    internal Task Completion=>coordinator.Completion;

    sealed class SessionRuntime(ISemanticEngineAdapter adapter) : IInferenceRuntime
    {
        public async Task<InferenceProfile> ProfileAsync(CancellationToken token)
        {
            var result=await adapter.Info(token).ConfigureAwait(false);
            return new(result.Profile,result.Dimension,adapter.MediaProfile);
        }
        public Task<float[][]> TextAsync(string[] texts,InferenceTextKind kind,CancellationToken token)
            =>adapter.Embed(texts,kind switch
            {
                InferenceTextKind.Document=>"document",InferenceTextKind.Query=>"query",
                InferenceTextKind.Code=>"code",InferenceTextKind.Similarity=>"similarity",
                _=>throw new ArgumentOutOfRangeException(nameof(kind))
            },token);
        public async Task<InferenceMediaBatch> MediaAsync(byte[] bytes,InferenceMediaKind kind,CancellationToken token)
        {
            var result=await adapter.EmbedMedia(bytes,kind==InferenceMediaKind.Image?NativeMediaKind.Image:NativeMediaKind.Audio,token).ConfigureAwait(false);
            return new(result.ProfileId,result.Vectors,new(result.Metrics.Startup,result.Metrics.Request,
                result.Metrics.Inputs,result.Metrics.NativeDimension,result.Metrics.PromptTokens));
        }
        // Native adapter disposal can wait for its worker to exit. It must never
        // synchronously block a WPF caller, including an idle-session retirement.
        public ValueTask DisposeAsync()=>new(Task.Run(adapter.Dispose));
    }

}

#if !SCOUT_NATIVE_ONLY
internal sealed class PytorchSemanticEngineAdapter : ISemanticEngineAdapter
{
    readonly SemanticWorker worker;
    internal PytorchSemanticEngineAdapter(SemanticEngineOptions options,string directory)
    {string mode=SemanticModes.Normalize(options.Mode);worker=new SemanticWorker(Path.Combine(directory,"semantic-runtime",".venv","Scripts","python.exe")){DevicePolicy=options.Device,Threads=mode==SemanticModes.Economy?2:4,MaximumPerformance=mode==SemanticModes.Maximum};}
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
    const int EconomyWorkerThreads=2;
    const int DefaultWorkerThreads=4;
    const int DefaultNvidiaInitialSequences=16;
    const int MaxNvidiaSequences=AimdBatchTuner.DefaultMaxSequences;
    const int FallbackMaxSequences=8;
    const int MaxConsecutiveTransientFailures=3;
    static readonly TimeSpan ProjectorOperationTimeout=TimeSpan.FromMinutes(3);
    static readonly TimeSpan TransientGpuCooldown=TimeSpan.FromMinutes(2);

    readonly SemanticEngineOptions options;readonly SemanticPowerGate power=new();
    readonly Func<CancellationToken,Task<LlamaPinnedRuntime>> createRuntime;
    readonly Func<LlamaBackendOptions,IEmbeddingBackend> createBackend;
    readonly AimdBatchTuner batchTuner;
    readonly Action? onNvidiaWithoutCuda;
    LlamaPinnedRuntime? runtime;IReadOnlyList<LlamaDevice>? devices;IEmbeddingBackend? backend;string? deviceId,profile;bool startupReported,forceCpuAfterFailure,hasNvidiaHardware;
    long completedBatchCount;
    internal int NvidiaMaxSequences {get;}
    internal bool HasVerifiedCudaRuntime=>runtime?.HasVerifiedCudaRuntime==true;
    internal bool HasNvidiaHardware{get{lock(lifecycle)return hasNvidiaHardware;}}
    internal IReadOnlyList<LlamaDevice>? EnumeratedDevices{get{lock(lifecycle)return devices;}}
    internal int RecommendedMaxSequences { get { lock(lifecycle) return IsLowConcurrencyTarget(deviceId)?FallbackMaxSequences:batchTuner.CurrentMaxSequences; } }
    internal long CompletedBatchCount=>Interlocked.Read(ref completedBatchCount);
    internal int ObserveBatchPerformance(int sequences,double elapsedMs,long memoryBytes,long memoryLimitBytes)
    {
        lock(lifecycle)
        {
            if(IsLowConcurrencyTarget(deviceId))return FallbackMaxSequences;
            return batchTuner.ObserveBatch(sequences,elapsedMs,memoryBytes,memoryLimitBytes);
        }
    }
    /// <summary>The device the engine runs on ("Vulkan1", "none"), chosen by the device policy
    /// (power source, preference, verified fallbacks); speech follows it.</summary>
    internal string? ActiveDeviceId{get{lock(lifecycle)return deviceId;}}
    readonly HashSet<string> initializedDevices=new(StringComparer.Ordinal),failedDevices=new(StringComparer.Ordinal);
    readonly Dictionary<string,int> transientFailures=new(StringComparer.Ordinal);
    readonly Dictionary<string,DateTimeOffset> deviceCooldowns=new(StringComparer.Ordinal);
    readonly object lifecycle=new();bool disposed;bool mediaRequested;DateTimeOffset lastMediaRequestAt=DateTimeOffset.MinValue;
    static readonly TimeSpan ProjectorIdleHold=TimeSpan.FromMinutes(2);
    public Action<string>? Progress{private get;set;}
    internal Func<bool?> ReadOnBattery{get;set;}=SemanticPower.OnBattery;
    internal Func<DateTimeOffset> Clock{get;set;}=()=>DateTimeOffset.UtcNow;
    public string DeviceDescription{get;private set;}="Nativo experimental · sin iniciar";
    public string Telemetry{get;private set;}="Sin muestra nativa";
    public string PowerDescription{get;private set;}="Pendiente";
    public string LastDiagnostic{get;private set;}="";
    public string? MediaProfile=>profile is null?null:CompatibleMediaProfile(profile);
    readonly TaskCompletionSource<string> expectedProfile=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<string> ExpectedProfile=>expectedProfile.Task;
    static string CompatibleMediaProfile(string textProfile)=>LlamaRuntimeContracts.MediaProfileId(textProfile,LlamaBackendOptions.PinnedProjectorSha256);
    public int? ProcessId=>(backend as INativeEmbeddingBackend)?.ProcessId;
    internal long CommitBudgetBytes=>(backend as INativeEmbeddingBackend)?.CommitBudgetBytes??LlamaRuntimeContracts.NativeMemoryBudget();
    internal bool MultimodalActive=>(backend as INativeEmbeddingBackend)?.HasProjector==true;
    public long MemoryBytes{get{try{if(ProcessId is not int pid)return 0;using var process=Process.GetProcessById(pid);return process.WorkingSet64;}catch{return 0;}}}
    public double LastLoadMilliseconds{get;private set;}
    public double LastEncodeMilliseconds{get;private set;}
    public int LastBatchSize{get;private set;}
    internal NativeSemanticEngineAdapter(SemanticEngineOptions options,string? additionalCudaDirectory=null,int nvidiaMaxSequences=DefaultNvidiaInitialSequences,Action? onNvidiaWithoutCuda=null)
        :this(options,token=>CreateRuntime(options,additionalCudaDirectory,token),o=>new NativeWorkerBackend(o,cpuPercentProvider:()=>ResourceGovernor.Process.RecommendedWorkerCpuPercent),nvidiaMaxSequences,onNvidiaWithoutCuda){}
    internal NativeSemanticEngineAdapter(SemanticEngineOptions options,Func<CancellationToken,Task<LlamaPinnedRuntime>> runtimeFactory,Func<LlamaBackendOptions,IEmbeddingBackend> backendFactory,int nvidiaMaxSequences=DefaultNvidiaInitialSequences,Action? onNvidiaWithoutCuda=null)
    {
        this.options=options;createRuntime=runtimeFactory;createBackend=backendFactory;this.onNvidiaWithoutCuda=onNvidiaWithoutCuda;
        NvidiaMaxSequences=Math.Clamp(nvidiaMaxSequences,FallbackMaxSequences,MaxNvidiaSequences);
        batchTuner=new AimdBatchTuner(FallbackMaxSequences,NvidiaMaxSequences,MaxNvidiaSequences);
    }
    static async Task<LlamaPinnedRuntime> CreateRuntime(SemanticEngineOptions options,string? additionalCudaDirectory,CancellationToken token)
    {
        var paths=ResolveRuntimePaths(options,AppContext.BaseDirectory);
        var modelSpec=await ResolveModelSpecAsync(paths.ModelPath,token).ConfigureAwait(false);
        return await LlamaPinnedRuntime.CreateAsync(paths.RuntimePath,paths.ModelPath,token,modelSpec,additionalCudaDirectory).ConfigureAwait(false);
    }
    internal static bool IsMultimodalCompatibleModelPath(string modelPath,ModelStore? store=null)
    {
        if(string.IsNullOrWhiteSpace(modelPath)||!Path.IsPathFullyQualified(modelPath))return true;
        string full=Path.GetFullPath(modelPath);
        store??=new ModelStore(ScoutSettings.ModelsDirectory);
        if(ModelCatalog.FindByStorePath(ModelCatalog.Embedding,full,store) is {} catalogModel)
            return catalogModel.SupportsMultimodal;
        string fileName=Path.GetFileName(full);
        if(fileName.Equals(ModelCatalog.BundledEmbedding.File,StringComparison.OrdinalIgnoreCase))return true;
        return ModelCatalog.All.Any(m=>m.Kind==ModelCatalog.Embedding&&m.SupportsMultimodal&&m.File.Equals(fileName,StringComparison.OrdinalIgnoreCase));
    }
    static readonly ConcurrentDictionary<string,(long Length,long LastWriteUtcTicks,LlamaModelSpec Spec)> customModelSpecCache=new(StringComparer.OrdinalIgnoreCase);
    static async Task<LlamaModelSpec> ResolveModelSpecAsync(string modelPath,CancellationToken token)
    {
        if(!Path.IsPathFullyQualified(modelPath))
            return new LlamaModelSpec(LlamaBackendOptions.PinnedModelSha256,768,"Q8_0",true);
        string full=Path.GetFullPath(modelPath);
        var store=new ModelStore(ScoutSettings.ModelsDirectory);
        if(ModelCatalog.FindByStorePath(ModelCatalog.Embedding,full,store) is {} catalogModel)
        {
            // Strict SHA-256 pinning for downloadable catalog GGUF models.
            int dim=catalogModel.NativeDimension>=SemanticModelContract.Dimension?catalogModel.NativeDimension:768;
            string quant=string.IsNullOrWhiteSpace(catalogModel.Quantization)?"Q8_0":catalogModel.Quantization;
            return new LlamaModelSpec(catalogModel.Sha256,dim,quant,catalogModel.SupportsMultimodal);
        }
        if(Path.GetFileName(full).Equals(ModelCatalog.BundledEmbedding.File,StringComparison.OrdinalIgnoreCase))
        {
            // Strict SHA-256 pinning for the bundled default EmbeddingGemma 2 Q8_0 model.
            return new LlamaModelSpec(LlamaBackendOptions.PinnedModelSha256,768,"Q8_0",true);
        }
        // User-selected local GGUF: validate GGUF v2/v3 header + embedding dimension and bind its SHA-256.
        FileInfo? fileInfo=File.Exists(full)?new FileInfo(full):null;
        if(fileInfo is not null&&customModelSpecCache.TryGetValue(full,out var cachedSpec)
            &&cachedSpec.Length==fileInfo.Length&&cachedSpec.LastWriteUtcTicks==fileInfo.LastWriteTimeUtc.Ticks)
        {
            return cachedSpec.Spec;
        }
        var info=GgufInspector.Inspect(full);
        string sha256=await GgufInspector.ComputeSha256Async(full,token).ConfigureAwait(false);
        LlamaModelSpec resolved;
        if(ModelCatalog.FindBySha256(ModelCatalog.Embedding,sha256) is {} matched)
        {
            int dim=matched.NativeDimension>=SemanticModelContract.Dimension?matched.NativeDimension:info.NativeDimension;
            string quant=string.IsNullOrWhiteSpace(matched.Quantization)?info.Quantization:matched.Quantization;
            resolved=new LlamaModelSpec(matched.Sha256,dim,quant,matched.SupportsMultimodal);
        }
        else
        {
            resolved=new LlamaModelSpec(sha256,info.NativeDimension,info.Quantization,false);
        }
        if(fileInfo is not null)
        {
            customModelSpecCache[full]=(fileInfo.Length,fileInfo.LastWriteTimeUtc.Ticks,resolved);
        }
        return resolved;
    }
    internal static (string RuntimePath,string ModelPath) ResolveRuntimePaths(SemanticEngineOptions options,string appBase)
    {
        string server=options.NativeRuntimePath,model=options.NativeModelPath;
        if(string.IsNullOrWhiteSpace(server)||string.IsNullOrWhiteSpace(model))
        {
            bool found=RuntimeAssetPaths.TryFindInstalled(appBase,out var foundServer,out var foundModel);
            if(!found)found=LlamaPinnedRuntime.TryFindKnownEvaluation(appBase,out foundServer,out foundModel);
            if(found){if(string.IsNullOrWhiteSpace(server))server=foundServer;if(string.IsNullOrWhiteSpace(model))model=foundModel;}
        }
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
        int threads=SemanticModes.Normalize(options.Mode)==SemanticModes.Economy?EconomyWorkerThreads:DefaultWorkerThreads;
        // The actual adapter defines its full pinned profile. It excludes device
        // ID, so switching AC/battery preserves this native index's identity.
        if(profile is null){using var template=new BackendProfileProbe(createBackend(runtime.CreateOptions("none",threads)));profile=template.Backend.Profile.Id;}
        expectedProfile.TrySetResult(profile);
        DateTimeOffset now=Clock();
        bool onBattery=power.Resolve(ReadOnBattery(),now);var preference=SemanticDevicePolicy.ParsePreference(options.NativeDevice);
        bool integratedAuto=options.NativeDevice.Trim().Equals(NativeDevices.AutoIntegrated,StringComparison.OrdinalIgnoreCase);
        bool conservativeBattery=preference==SemanticDevicePreference.Auto&&!integratedAuto&&onBattery;
        if(preference!=SemanticDevicePreference.Cpu&&!forceCpuAfterFailure&&!conservativeBattery)
        {
            bool forceRefresh=false;
            lock(lifecycle)
            {
                if(devices is not null&&preference==SemanticDevicePreference.Nvidia
                    &&!devices.Any(d=>d.Name.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase)||d.Id.StartsWith("CUDA",StringComparison.OrdinalIgnoreCase)))
                {
                    forceRefresh=true;
                }
            }
            var probed=await runtime.EnumerateDevicesAsync(token,forceRefresh).ConfigureAwait(false);
            lock(lifecycle)devices=probed;
        }
        LlamaDevice[] available;
        bool gpuCoolingDown;
        lock(lifecycle)
        {
            var allDevices=devices??Array.Empty<LlamaDevice>();
            var expired=deviceCooldowns.Where(kv=>now>=kv.Value).Select(kv=>kv.Key).ToArray();
            foreach(string key in expired)deviceCooldowns.Remove(key);
            available=allDevices.Where(d=>!failedDevices.Contains(d.Id)&&!deviceCooldowns.ContainsKey(d.Id)).ToArray();
            gpuCoolingDown=!forceCpuAfterFailure&&available.Length==0&&allDevices.Any(d=>deviceCooldowns.ContainsKey(d.Id));
        }
        LlamaDevice? Find(SemanticAdapterKind kind)=>available.FirstOrDefault(d=>Classify(d)==kind);
        bool detectedNvidia=(devices??Array.Empty<LlamaDevice>()).Any(d=>Classify(d)==SemanticAdapterKind.Nvidia);
        if(detectedNvidia)lock(lifecycle)hasNvidiaHardware=true;
        if(detectedNvidia&&!runtime.HasVerifiedCudaRuntime&&preference is SemanticDevicePreference.Auto or SemanticDevicePreference.Nvidia)
        {
            onNvidiaWithoutCuda?.Invoke();
        }
        LlamaDevice? FindNvidia()=>LlamaPinnedRuntime.SelectNvidiaDevice(available,runtime.HasVerifiedCudaRuntime) is {} preferred&&Classify(preferred)==SemanticAdapterKind.Nvidia?preferred:Find(SemanticAdapterKind.Nvidia);
        // Enumeration proposes a candidate, never a validated capability. Only
        // successful initialization below admits it to the policy's proven set.
        var candidate=forceCpuAfterFailure||preference==SemanticDevicePreference.Cpu||conservativeBattery?null:preference switch
        {
            SemanticDevicePreference.Auto=>onBattery?Find(SemanticAdapterKind.Integrated):FindNvidia()??(integratedAuto?Find(SemanticAdapterKind.Integrated):null),
            SemanticDevicePreference.Nvidia=>FindNvidia(),
            SemanticDevicePreference.Integrated=>Find(SemanticAdapterKind.Integrated),
            _=>null
        };
        if(candidate is null&&(preference is SemanticDevicePreference.Nvidia or SemanticDevicePreference.Integrated))
            throw new InvalidOperationException("El dispositivo nativo solicitado no aparece en el inventario del runtime. No se ha utilizado CPU como sustituto.");
        string target=candidate?.Id??"none";
        try{await EnsureDevice(target,candidate?.Name??"CPU · llama.cpp",threads,token).ConfigureAwait(false);}
        catch(Exception ex) when(preference==SemanticDevicePreference.Auto&&target!="none"&&CanFallback(ex,token))
        {Invalidate(target,ex,structural:true);await EnsureDevice("none","CPU · llama.cpp",threads,token).ConfigureAwait(false);}
        catch(Exception ex) when(target!="none"&&CanFallback(ex,token))
        {throw new InvalidOperationException("No se pudo inicializar el dispositivo nativo solicitado. No se ha sustituido por CPU: "+ex.Message,ex);}
        var capabilities=new List<SemanticDeviceCapability>{new("none","CPU · llama.cpp",SemanticAdapterKind.Cpu,SemanticBackend.LlamaCppCpu,profile,initializedDevices.Contains("none"))};
        bool permanentGpuFallback;
        bool cpuFallbackActive;
        lock(lifecycle)
        {
            foreach(var device in devices??Array.Empty<LlamaDevice>())if(Classify(device) is SemanticAdapterKind adapter)capabilities.Add(new(device.Id,device.Name,adapter,SemanticBackend.LlamaCppVulkan,profile,initializedDevices.Contains(device.Id)&&!failedDevices.Contains(device.Id)&&!deviceCooldowns.ContainsKey(device.Id)));
            gpuCoolingDown=!forceCpuAfterFailure&&deviceCooldowns.Count>0&&target=="none";
            permanentGpuFallback=forceCpuAfterFailure||(target=="none"&&!gpuCoolingDown&&failedDevices.Count>0);
            cpuFallbackActive=permanentGpuFallback||gpuCoolingDown;
        }
        var selection=SemanticDevicePolicy.Select(new(cpuFallbackActive||conservativeBattery?"CPU":options.NativeDevice,onBattery,profile),capabilities);
        PowerDescription=(permanentGpuFallback?"Auto · fallo de GPU: CPU como alternativa estable para esta sesión. ":gpuCoolingDown?"Auto · fallo de GPU temporal: CPU mientras se recupera el dispositivo. ":conservativeBattery?"Auto en batería: CPU por política conservadora, sin solicitar inventario de GPU. La integrada requiere elegir Auto con integrada o Integrada; no se ha demostrado ahorro energético. ":selection.Reason)+" Calidad nativa experimental; no equivale a FP32.";
    }
    bool IsLowConcurrencyTarget(string? target)
    {
        if(SemanticModes.Normalize(options.Mode)==SemanticModes.Economy||target is null or "none")return true;
        var device=devices?.FirstOrDefault(d=>d.Id==target);
        return device is null||Classify(device)!=SemanticAdapterKind.Nvidia;
    }
    int MaxSequencesForTarget(string target)
    {
        if(SemanticModes.Normalize(options.Mode)==SemanticModes.Economy||target=="none")return FallbackMaxSequences;
        var device=devices?.FirstOrDefault(d=>d.Id==target);
        return device is not null&&Classify(device)==SemanticAdapterKind.Nvidia?MaxNvidiaSequences:FallbackMaxSequences;
    }
    async Task EnsureDevice(string target,string name,int threads,CancellationToken token)
    {
        IEmbeddingBackend? previous;bool reuse;
        lock(lifecycle){ObjectDisposedException.ThrowIf(disposed,this);previous=backend;reuse=deviceId==target&&previous is not null;if(!reuse)backend=null;}
        if(reuse){await previous!.StartAsync(token).ConfigureAwait(false);return;}
        if(previous is not null)await previous.DisposeAsync().ConfigureAwait(false);
        Progress?.Invoke("Preparando llama.cpp experimental · "+name);DeviceDescription="Nativo experimental · preparando "+name;
        var nativeOptions=runtime!.CreateOptions(target,threads) with { MaxSequences = MaxSequencesForTarget(target) };
        if(mediaRequested)
        {
            if(!runtime.SupportsMultimodalProjector)
                throw new NotSupportedException("El modelo semántico GGUF activo no es compatible con el proyector multimodal EmbeddingGemma 2.");
            nativeOptions=nativeOptions with{Projector=new LlamaArtifact(runtime.ResolveAssetPath("mmproj-embeddinggemma-2-Q8_0.gguf"),LlamaBackendOptions.PinnedProjectorSha256),ProjectorDevice=target,StartupTimeout=ProjectorOperationTimeout,RequestTimeout=ProjectorOperationTimeout};
        }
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
        if(token.IsCancellationRequested||error is OperationCanceledException or InvalidDataException or ArgumentException or ObjectDisposedException or NotSupportedException or UnauthorizedAccessException)return false;
        return error is TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception or IOException;
    }
    static bool IsStructuralFailure(Exception error)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            if (current is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or FileNotFoundException)
            {
                return true;
            }
        }
        return false;
    }
    void ClearDeviceFailures(string? target)
    {
        if (target is null or "none") return;
        lock (lifecycle)
        {
            transientFailures.Remove(target);
            deviceCooldowns.Remove(target);
        }
    }
    void Invalidate(string target,Exception error,bool structural)
    {
        bool permanent;
        int failures;
        lock(lifecycle)
        {
            initializedDevices.Remove(target);
            failures=transientFailures.GetValueOrDefault(target)+1;
            transientFailures[target]=failures;
            permanent=structural||IsStructuralFailure(error)||failures>=MaxConsecutiveTransientFailures;
            if(permanent)
            {
                failedDevices.Add(target);
                deviceCooldowns.Remove(target);
                var allDevices=devices??Array.Empty<LlamaDevice>();
                if(allDevices.All(d=>failedDevices.Contains(d.Id)))forceCpuAfterFailure=true;
            }
            else
            {
                deviceCooldowns[target]=Clock()+TransientGpuCooldown;
            }
        }
        LastDiagnostic=permanent
            ?"Fallo de "+target+": "+error.Message+" · Se reintentará el mismo lote en CPU, con el mismo perfil."
            :$"Fallo transitorio de {target} ({failures}/{MaxConsecutiveTransientFailures}): {error.Message} · Se usará CPU temporalmente y se reintentará GPU tras {TransientGpuCooldown.TotalMinutes:0} min.";
    }
    async Task<EmbeddingBatch> RequestBatch(string[] texts,string kind,CancellationToken token)
    {
        string? activeTarget=deviceId;
        var result=await backend!.EmbedAsync(texts,kind switch{"document"=>EmbeddingInputKind.Document,"similarity"=>EmbeddingInputKind.MultimodalQuery,"code"=>EmbeddingInputKind.CodeQuery,_=>EmbeddingInputKind.SearchQuery},token).ConfigureAwait(false);
        if(result.ProfileId!=profile)throw new InvalidDataException("La respuesta nativa no coincide con el perfil de esta sesión.");
        ClearDeviceFailures(activeTarget);
        return result;
    }
    async Task<EmbeddingBatch> RequestWithFallback(string[] texts,string kind,CancellationToken token)
    {
        try{return await RequestBatch(texts,kind,token).ConfigureAwait(false);}
        catch(Exception ex) when(SemanticDevicePolicy.ParsePreference(options.NativeDevice)==SemanticDevicePreference.Auto&&deviceId is not (null or "none")&&CanFallback(ex,token))
        {
            Invalidate(deviceId!,ex,structural:false);await Ensure(token).ConfigureAwait(false);
            return await RequestBatch(texts,kind,token).ConfigureAwait(false);
        }
    }
    public async Task<SemanticEngineInfo> Info(CancellationToken token){try{await Ensure(token).ConfigureAwait(false);return new(backend!.Profile.Id,backend.Profile.Dimension);}catch(Exception ex){LastDiagnostic=ex.Message;throw;}}
    public async Task<EmbeddingBatch> EmbedMedia(byte[] bytes,NativeMediaKind kind,CancellationToken token)
    {
        lock(lifecycle){lastMediaRequestAt=Clock();}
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
        string? activeTarget=deviceId;
        try
        {
            result=await native.EmbedMediaAsync(bytes,kind,token).ConfigureAwait(false);
            ClearDeviceFailures(activeTarget);
        }
        catch(Exception ex) when(SemanticDevicePolicy.ParsePreference(options.NativeDevice)==SemanticDevicePreference.Auto&&deviceId is not (null or "none")&&CanFallback(ex,token))
        {
            Invalidate(deviceId!,ex,structural:false);await Ensure(token).ConfigureAwait(false);
            result=await ((INativeEmbeddingBackend)backend!).EmbedMediaAsync(bytes,kind,token).ConfigureAwait(false);
        }
        lock(lifecycle){lastMediaRequestAt=Clock();}
        LastEncodeMilliseconds=result.Metrics.Request.TotalMilliseconds;LastBatchSize=1;
        Telemetry=$"EmbeddingGemma 2 · {kind} directo · {LastEncodeMilliseconds:F0} ms · índice {SemanticModelContract.Dimension} dimensiones";
        return result;
    }
    internal async Task ReleaseMediaProjectorAsync(CancellationToken token=default)
    {
        IEmbeddingBackend? previous;
        lock(lifecycle)
        {
            if(!mediaRequested)return;
            mediaRequested=false;
            previous=backend;
            backend=null;
            deviceId=null;
            startupReported=false;
        }
        if(previous is not null)await previous.DisposeAsync().AsTask().WaitAsync(token).ConfigureAwait(false);
    }
    public async Task<float[][]> Embed(string[] texts,string kind,CancellationToken token)
    {
        try
        {
            bool releaseProjector;
            lock(lifecycle){releaseProjector=mediaRequested&&Clock()-lastMediaRequestAt>=ProjectorIdleHold;}
            if(releaseProjector)await ReleaseMediaProjectorAsync(token).ConfigureAwait(false);
            await Ensure(token).ConfigureAwait(false);var result=await RequestWithFallback(texts,kind,token).ConfigureAwait(false);
            LastLoadMilliseconds=startupReported?0:result.Metrics.Startup.TotalMilliseconds;startupReported=true;LastEncodeMilliseconds=result.Metrics.Request.TotalMilliseconds;
            LastBatchSize=backend is NativeWorkerBackend worker?Math.Max(1,worker.LastBatchSize):1;
            Interlocked.Increment(ref completedBatchCount);
            Telemetry=$"llama.cpp experimental · {result.Metrics.Inputs} textos (lote {LastBatchSize}) · {result.Metrics.Request.TotalMilliseconds:F0} ms · dimensión nativa {result.Metrics.NativeDimension}, índice {SemanticModelContract.Dimension}";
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
