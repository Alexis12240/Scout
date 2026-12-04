using Scout.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
namespace Scout;

internal sealed record LlamaArtifact(string Path,string Sha256);
internal sealed record LlamaBackendOptions(LlamaArtifact Server,LlamaArtifact Model,string Device)
{
    internal const string PinnedModelSha256="2188ac1deca4b77dffefd603c2776a9d76d9d74ec01841392982ebb840b09135";
    internal const string PinnedVulkanServerSha256="684c38646d9db7caf1245114a93f575cc0fbc16b1b82d6375c9d9ea52142b1f2";
    public IReadOnlyList<LlamaArtifact> RuntimeDependencies {get;init;}=Array.Empty<LlamaArtifact>();
    public LlamaArtifact? Projector {get;init;}
    public string ProjectorDevice {get;init;}="none";
    internal const string PinnedProjectorSha256="c4a8a52691ecef40618438928bdf9e68379b854e24166f292592353db0aab64f";
    public int NativeDimension {get;init;}=768;
    public int ContextTokens {get;init;}=4096;
    public int BatchTokens {get;init;}=4096;
    public int MaxSequences {get;init;}=16;
    public int Threads {get;init;}=4;
    internal const int MaxSupportedSequences=64;
    internal const int MaxRecommendedBatchTokens=16384;
    public TimeSpan StartupTimeout {get;init;}=TimeSpan.FromSeconds(90);
    public TimeSpan RequestTimeout {get;init;}=TimeSpan.FromSeconds(90);
    public string Quantization {get;init;}="Q8_0";
}
internal interface ILlamaServerProcess : IAsyncDisposable
{
    bool HasExited {get;}
    int? Id {get;}
    string Diagnostic=>"";
}

// Experimental only: no settings, index access, downloads or automatic fallback.
internal sealed partial class LlamaEmbeddingBackend : INativeEmbeddingBackend
{
    readonly LlamaBackendOptions options;
    readonly SemaphoreSlim gate=new(1);
    readonly CancellationTokenSource lifetime=new();
    readonly Func<ProcessStartInfo,ILlamaServerProcess> launch;
    readonly Func<HttpMessageHandler> handlerFactory;
    readonly string apiKey=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    readonly string alias;
    ILlamaServerProcess? process;
    HttpClient? client;
    bool disposed;
    TimeSpan startup;
    Task? disposal;
    public EmbeddingProfile Profile {get;}
    public int? ProcessId=>process?.Id;
    internal static long NativeMemoryBudget(bool multimodalGpu=false,bool cudaBackend=false)
    {
        var value=Environment.GetEnvironmentVariable("SCOUT_NATIVE_JOB_BYTES");
        if(string.IsNullOrWhiteSpace(value))
        {
            if(cudaBackend)return (multimodalGpu?5L:4L)*1024*1024*1024;
            return (multimodalGpu?3L:2L)*1024*1024*1024;
        }
        if(!long.TryParse(value,out var bytes)||bytes<64L*1024*1024||bytes>8L*1024*1024*1024)throw new InvalidDataException("SCOUT_NATIVE_JOB_BYTES: 64 MiB a 8 GiB.");
        return bytes;
    }
    internal static bool HasCudaBackend(LlamaBackendOptions options)=>
        options.RuntimeDependencies.Any(d=>Path.GetFileName(d.Path).Equals(LlamaPinnedRuntime.CudaBackendDll,StringComparison.OrdinalIgnoreCase))
        ||options.Device.StartsWith("CUDA",StringComparison.OrdinalIgnoreCase);
    public long CommitBudgetBytes=>NativeMemoryBudget(options.Projector is not null&&options.Device!="none",HasCudaBackend(options));
    internal LlamaEmbeddingBackend(LlamaBackendOptions options):this(options,info=>new OwnedLlamaProcess(info,memoryBytes:NativeMemoryBudget(options.Projector is not null&&options.Device!="none",HasCudaBackend(options)),cpuPercent:options.Threads<=2?20:50),()=>new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){}
    internal LlamaEmbeddingBackend(LlamaBackendOptions options,Func<ProcessStartInfo,ILlamaServerProcess> launch,Func<HttpMessageHandler> handlerFactory)
    {
        ValidateOptions(options);this.options=options with{RuntimeDependencies=options.RuntimeDependencies.ToArray()};this.launch=launch;this.handlerFactory=handlerFactory;
        var runtime=options.Server.Sha256.ToLowerInvariant()+string.Concat(options.RuntimeDependencies.Select(d=>"|"+Path.GetFileName(d.Path)+":"+d.Sha256.ToLowerInvariant()).OrderBy(s=>s,StringComparer.Ordinal));
        string runtimeHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(runtime))).ToLowerInvariant();
        string policy=$"text|document=title-text-v1|query=search-result-v1|code-query=code-retrieval-v1|first256-l2|native={options.NativeDimension}|pooling=mean|ctx={options.ContextTokens}|batch={options.BatchTokens}|http-batch=1|token-preflight=special-true-reserve8|chunk=3000-350|v2";
        Profile=new EmbeddingProfile($"llama.cpp-experimental|gguf:{options.Model.Sha256.ToLowerInvariant()}|runtime:{runtimeHash}|{options.Quantization}|{policy}",256,options.Model.Sha256.ToLowerInvariant(),runtimeHash,policy);
        alias="scout-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Profile.Id)))[..16].ToLowerInvariant();
    }
    static void ValidateOptions(LlamaBackendOptions o)
    {
        foreach(var artifact in new[]{o.Server,o.Model}.Concat(o.RuntimeDependencies).Concat(o.Projector is null?Array.Empty<LlamaArtifact>():new[]{o.Projector}))
            if(!Path.IsPathFullyQualified(artifact.Path)||!Regex.IsMatch(artifact.Sha256,"\\A[0-9a-fA-F]{64}\\z"))throw new ArgumentException("Se requieren rutas absolutas y SHA256 de artefactos fijados.");
        if(!Regex.IsMatch(o.Device,"\\A(?:none|Vulkan[0-9]+|CUDA[0-9]+)\\z"))throw new ArgumentException("Selecciona un dispositivo enumerado explícito: none, VulkanN o CUDAN.");
        if(!Regex.IsMatch(o.ProjectorDevice,"\\A(?:none|Vulkan[0-9]+|CUDA[0-9]+)\\z"))throw new ArgumentException("Dispositivo de proyector inválido.");
        if(o.NativeDimension<256||o.NativeDimension>8192||o.ContextTokens<32||o.ContextTokens>65536||o.BatchTokens<32||o.BatchTokens>65536||o.MaxSequences<1||o.MaxSequences>64||o.Threads<1||o.Threads>128)throw new ArgumentOutOfRangeException(nameof(o));
        if(o.StartupTimeout<=TimeSpan.Zero||o.StartupTimeout>TimeSpan.FromMinutes(10)||o.RequestTimeout<=TimeSpan.Zero||o.RequestTimeout>TimeSpan.FromMinutes(20)||!Regex.IsMatch(o.Quantization,"\\A[A-Za-z0-9_]+\\z"))throw new ArgumentOutOfRangeException(nameof(o));
    }
    public async Task StartAsync(CancellationToken token)
    {
        ThrowIfDisposed();using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        await gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try{await StartCore(linked.Token).ConfigureAwait(false);}
        catch{await StopCore().ConfigureAwait(false);throw;}
        finally{gate.Release();}
    }
    async Task StartCore(CancellationToken token)
    {
        ThrowIfDisposed();if(process is {HasExited:false}&&client is not null)return;
        await StopCore().ConfigureAwait(false);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(options.StartupTimeout);
        var watch=Stopwatch.StartNew();
        try
        {
            foreach(var artifact in new[]{options.Server,options.Model}.Concat(options.RuntimeDependencies).Concat(options.Projector is null?Array.Empty<LlamaArtifact>():new[]{options.Projector}))await VerifyArtifact(artifact,deadline.Token).ConfigureAwait(false);
            int port;var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();try{port=((IPEndPoint)listener.LocalEndpoint).Port;}finally{listener.Stop();}
            var info=BuildStartInfo(port);process=launch(info);
            client=new HttpClient(handlerFactory(),true){BaseAddress=new Uri($"http://127.0.0.1:{port}/"),Timeout=Timeout.InfiniteTimeSpan,MaxResponseContentBufferSize=8*1024*1024};
            client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",apiKey);
            while(true)
            {
                deadline.Token.ThrowIfCancellationRequested();CheckProcess();
                try
                {
                    using var response=await client.GetAsync("health",deadline.Token).ConfigureAwait(false);
                    if(response.IsSuccessStatusCode){using var health=await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false),cancellationToken:deadline.Token).ConfigureAwait(false);if(health.RootElement.TryGetProperty("status",out var status)&&status.GetString()=="ok")break;}
                    else if(response.StatusCode!=HttpStatusCode.ServiceUnavailable)throw new InvalidDataException("El servidor de embeddings rechazó /health.");
                }
                catch(HttpRequestException){CheckProcess();}
                await Task.Delay(100,deadline.Token).ConfigureAwait(false);
            }
            CheckProcess();startup=watch.Elapsed;
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested){throw new TimeoutException("El servidor de embeddings excedió el tiempo de arranque.");}
    }
    internal ProcessStartInfo BuildStartInfo(int port)
    {
        // Owned Scout worker: llama-server resolves its backend DLLs from its own
        // folder and is job-bound to this backend, so it keeps that directory.
        var info=new ProcessStartInfo(options.Server.Path){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(options.Server.Path)!,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var key in info.Environment.Keys.Where(k=>k.StartsWith("LLAMA_",StringComparison.OrdinalIgnoreCase)).ToArray())info.Environment.Remove(key);
        info.Environment["LLAMA_API_KEY"]=apiKey;
        if(options.Projector is not null)info.Environment["LLAMA_MEDIA_MARKER"]="<__media__>";
        foreach(var value in new[]{"-m",options.Model.Path,"--host","127.0.0.1","--port",port.ToString(System.Globalization.CultureInfo.InvariantCulture),"--embeddings","--no-webui","--alias",alias,"--device",options.Device,"-ngl",options.Device=="none"?"0":"99","--pooling","mean","-c",options.ContextTokens.ToString(System.Globalization.CultureInfo.InvariantCulture),"-b",options.BatchTokens.ToString(System.Globalization.CultureInfo.InvariantCulture),"-ub",options.BatchTokens.ToString(System.Globalization.CultureInfo.InvariantCulture),"-np","1","--threads",options.Threads.ToString(System.Globalization.CultureInfo.InvariantCulture)})info.ArgumentList.Add(value);
        if(options.Projector is not null)
        {
            foreach(var value in new[]{"--mmproj",options.Projector.Path,"--mmproj-device",options.ProjectorDevice,"--image-min-tokens","70","--image-max-tokens","280"})info.ArgumentList.Add(value);
            if(options.ProjectorDevice=="none")info.ArgumentList.Add("--no-mmproj-offload");
        }
        return info;
    }
    internal static async Task VerifyArtifact(LlamaArtifact artifact,CancellationToken token)
    {
        await using var stream=new FileStream(artifact.Path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
        var actual=await SHA256.HashDataAsync(stream,token).ConfigureAwait(false);
        if(!CryptographicOperations.FixedTimeEquals(actual,Convert.FromHexString(artifact.Sha256)))throw new InvalidDataException("SHA256 no coincide: "+Path.GetFileName(artifact.Path));
    }
    public async Task<EmbeddingBatch> EmbedAsync(IReadOnlyList<string> inputs,EmbeddingInputKind kind,CancellationToken token)
    {
        ThrowIfDisposed();if(inputs is null||inputs.Count<1||inputs.Count>8||inputs.Any(t=>t is null||t.Length>16000))throw new ArgumentException("Se requieren de uno a ocho textos de hasta 16000 caracteres.");
        var prepared=inputs.Select(t=>EmbeddingText.Prepare(t,kind)).ToArray();
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);await gate.WaitAsync(linked.Token).ConfigureAwait(false);
        bool ready=false;
        try
        {
            await StartCore(linked.Token).ConfigureAwait(false);CheckProcess();ready=true;using var deadline=CancellationTokenSource.CreateLinkedTokenSource(linked.Token);deadline.CancelAfter(options.RequestTimeout);
            var watch=Stopwatch.StartNew();
            try
            {
                int budget=Math.Min(options.ContextTokens,options.BatchTokens)-8;
                // Preflight every input before inference. A batch of eight long texts
                // must not overrun ubatch/context or silently lose input tokens.
                foreach(string text in prepared)
                {
                    using var tokenizeContent=new StringContent(JsonSerializer.Serialize(new{content=text,add_special=true,parse_special=false}),Encoding.UTF8,"application/json");
                    using var tokenizeResponse=await client!.PostAsync("tokenize",tokenizeContent,deadline.Token).ConfigureAwait(false);tokenizeResponse.EnsureSuccessStatusCode();
                    using var tokenized=await JsonDocument.ParseAsync(await tokenizeResponse.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false),cancellationToken:deadline.Token).ConfigureAwait(false);
                    if(!tokenized.RootElement.TryGetProperty("tokens",out var ids)||ids.ValueKind!=JsonValueKind.Array||ids.GetArrayLength()<1||ids.EnumerateArray().Any(t=>t.ValueKind!=JsonValueKind.Number||!t.TryGetInt32(out int id)||id<0))throw new InvalidDataException("El tokenizador nativo devolvió una respuesta inválida.");
                    if(ids.GetArrayLength()>budget)throw new InvalidDataException($"La entrada usa {ids.GetArrayLength()} tokens; límite seguro {budget}. No se trunca contenido automáticamente.");
                    CheckProcess();
                }
                var vectors=new float[prepared.Length][];long totalTokens=0;bool hasUsage=true;
                for(int index=0;index<prepared.Length;index++)
                {
                    using var content=new StringContent(JsonSerializer.Serialize(new{input=new[]{prepared[index]},encoding_format="float",model=alias}),Encoding.UTF8,"application/json");
                    using var response=await client!.PostAsync("v1/embeddings",content,deadline.Token).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();using var document=await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false),cancellationToken:deadline.Token).ConfigureAwait(false);
                    CheckProcess();var root=document.RootElement;
                    if(!root.TryGetProperty("model",out var model)||model.GetString()!=alias)throw new InvalidDataException("La respuesta no coincide con el alias de perfil supervisado.");
                    vectors[index]=ParseVectors(root,1,options.NativeDimension)[0];
                    if(root.TryGetProperty("usage",out var usage)&&usage.TryGetProperty("prompt_tokens",out var prompt)&&prompt.TryGetInt64(out var count)&&count>=0)totalTokens=checked(totalTokens+count);else hasUsage=false;
                }
                return new EmbeddingBatch(Profile.Id,vectors,new EmbeddingMetrics(startup,watch.Elapsed,prepared.Length,options.NativeDimension,hasUsage?totalTokens:null));
            }
            catch(OperationCanceledException) when(!linked.IsCancellationRequested){throw new TimeoutException("El servidor de embeddings excedió el tiempo de solicitud.");}
        }
        // Cancelling a client HTTP request does not corrupt the server protocol.
        // Keep the verified, healthy model resident while the user continues typing.
        catch(OperationCanceledException) when(ready&&token.IsCancellationRequested&&!lifetime.IsCancellationRequested&&process is {HasExited:false}){throw;}
        catch{await StopCore().ConfigureAwait(false);throw;}
        finally{gate.Release();}
    }
    internal static float[][] ParseVectors(JsonElement root,int count,int nativeDimension)
    {
        if(!root.TryGetProperty("data",out var rows)||rows.ValueKind!=JsonValueKind.Array||rows.GetArrayLength()!=count)throw new InvalidDataException("Número de vectores incorrecto.");
        var output=new float[count][];
        foreach(var row in rows.EnumerateArray())
        {
            if(!row.TryGetProperty("index",out var item)||!item.TryGetInt32(out int index)||index<0||index>=count||output[index] is not null)throw new InvalidDataException("Índice de vector duplicado o inválido.");
            if(!row.TryGetProperty("embedding",out var values)||values.ValueKind!=JsonValueKind.Array||values.GetArrayLength()!=nativeDimension)throw new InvalidDataException("Dimensión nativa incorrecta.");
            var vector=new float[256];double norm=0;int dimension=0;
            foreach(var value in values.EnumerateArray())
            {
                if(value.ValueKind!=JsonValueKind.Number||!value.TryGetSingle(out float number)||!float.IsFinite(number))throw new InvalidDataException("Vector no finito o no numérico.");
                if(dimension<256){vector[dimension]=number;norm+=(double)number*number;}dimension++;
            }
            if(norm<=0||!double.IsFinite(norm))throw new InvalidDataException("Vector truncado nulo o inválido.");
            var length=Math.Sqrt(norm);for(int i=0;i<vector.Length;i++)vector[i]=(float)(vector[i]/length);output[index]=vector;
        }
        return output;
    }
    void CheckProcess(){if(process is null||process.HasExited)throw new InvalidOperationException("El proceso supervisado de llama.cpp terminó. "+(process?.Diagnostic??""));}
    void ThrowIfDisposed(){if(disposed)throw new ObjectDisposedException(nameof(LlamaEmbeddingBackend));}
    async Task StopCore(){client?.Dispose();client=null;var owned=process;process=null;if(owned is not null)await owned.DisposeAsync().ConfigureAwait(false);}
    public ValueTask DisposeAsync(){lock(lifetime){disposal??=DisposeCore();return new ValueTask(disposal);}}
    async Task DisposeCore(){disposed=true;lifetime.Cancel();await gate.WaitAsync().ConfigureAwait(false);try{await StopCore().ConfigureAwait(false);}finally{gate.Release();}}

    internal sealed class OwnedLlamaProcess : ILlamaServerProcess
    {
        readonly Process process;
        readonly ProcessResourceJob job;
        string diagnostic="";
        bool stopped;
        public bool HasExited {get{try{return stopped||process.HasExited;}catch{return true;}}}
        public int? Id=>HasExited?null:process.Id;
        public string Diagnostic=>Volatile.Read(ref diagnostic);
        internal Task WaitForExitAsync(CancellationToken token)=>process.WaitForExitAsync(token);
        internal int ExitCode=>process.ExitCode;
        internal OwnedLlamaProcess(ProcessStartInfo info,Action<string>? output=null,long memoryBytes=2L*1024*1024*1024,int cpuPercent=20)
        {
            if(memoryBytes<64L*1024*1024||cpuPercent is <1 or >100)throw new ArgumentOutOfRangeException(nameof(memoryBytes));
            job=new ProcessResourceJob(memoryBytes,cpuPercent);
            process=new Process{StartInfo=info};
            try{if(!process.Start())throw new InvalidOperationException("No se pudo iniciar llama.cpp.");job.Assign(process);process.OutputDataReceived+=(_,e)=>{if(e.Data is not null)output?.Invoke(e.Data);};process.ErrorDataReceived+=(_,e)=>{if(!string.IsNullOrWhiteSpace(e.Data)){Volatile.Write(ref diagnostic,e.Data.Length>500?e.Data[^500..]:e.Data);output?.Invoke(e.Data);}};process.BeginOutputReadLine();process.BeginErrorReadLine();}
            // Best-effort cleanup only: the original start failure is rethrown below.
            catch{try{if(!process.HasExited)process.Kill(true);}catch{}process.Dispose();job.Dispose();throw;}
        }
        public async ValueTask DisposeAsync()
        {
            if(stopped)return;stopped=true;
            try{if(!process.HasExited)process.Kill(true);await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);}
            finally{job.Dispose();process.Dispose();}
        }
        internal uint EnforcedCpuRate=>job.CpuRate;
    }
}
