using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

internal sealed record LlamaDevice(string Id,string Name,string RawLine,bool? Integrated=null);
internal sealed record LlamaModelSpec(string Sha256,int NativeDimension=768,string Quantization="Q8_0",bool SupportsMultimodal=true);

internal sealed class LlamaPinnedRuntime
{
    internal const string ArchiveName="llama-b11671-bin-win-vulkan-x64.zip";
    internal const string ArchiveSha256="53758a131e48b51b284a41cec997a89446286b90340dd30f33f7e2532d1b7195";
    internal const string CudaDirectoryName="llama-b11671-cuda";
    internal const string CudaManifestName="cuda-manifest.json";
    internal const string CudaBackendDll="ggml-cuda.dll";
    const int MaxCudaManifestBytes=65536;
    static readonly ConcurrentDictionary<string,LlamaPinnedRuntime> verifiedRuntimeCache=new(StringComparer.Ordinal);
    readonly LlamaBackendOptions template;
    readonly Func<ProcessStartInfo,CancellationToken,Task<string>> enumerate;
    readonly SemaphoreSlim enumerationGate=new(1);
    IReadOnlyList<LlamaDevice>? cachedDevices;
    bool UseWorkerInventory {get;init;}
    internal bool HasVerifiedCudaRuntime {get;init;}
    internal string ServerPath=>template.Server.Path;
    internal string ModelPath=>template.Model.Path;
    internal string ModelSha256=>template.Model.Sha256;
    internal bool SupportsMultimodalProjector {get;init;}=true;
    internal LlamaPinnedRuntime(LlamaBackendOptions template,Func<ProcessStartInfo,CancellationToken,Task<string>> enumerate){this.template=template;this.enumerate=enumerate;}

    sealed record CudaRuntimeManifest(int SchemaVersion,string? ServerFile,string? ServerSha256,IReadOnlyDictionary<string,string>? Files);

    internal static bool IsCudaDevice(LlamaDevice device)=>
        device.Id.StartsWith("CUDA",StringComparison.OrdinalIgnoreCase);

    internal static LlamaDevice? SelectNvidiaDevice(IReadOnlyList<LlamaDevice> devices,bool hasVerifiedCudaRuntime)
    {
        ArgumentNullException.ThrowIfNull(devices);
        if(hasVerifiedCudaRuntime)
        {
            var cuda=devices.FirstOrDefault(d=>IsCudaDevice(d)&&(d.Integrated!=true||d.Name.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase)))
                ??devices.FirstOrDefault(IsCudaDevice);
            if(cuda is not null)return cuda;
        }
        return devices.FirstOrDefault(d=>!IsCudaDevice(d)&&(d.Integrated==false||d.Name.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase)))
            ??devices.FirstOrDefault(d=>d.Name.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Resolves a runtime asset (media-tools.json, speech-tools.json, mmproj) keeping
    /// sibling lookup beside <paramref name="modelPath"/> first for isolated tests, then falling
    /// back to the runtime bundle directory and AppContext.BaseDirectory\runtime.</summary>
    internal static string? ResolveRuntimeAsset(string? modelPath,string? runtimePath,string fileName)
    {
        if(!string.IsNullOrWhiteSpace(modelPath)&&Path.IsPathFullyQualified(modelPath))
        {
            string sibling=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(modelPath))!,fileName);
            if(File.Exists(sibling))return sibling;
        }
        if(!string.IsNullOrWhiteSpace(runtimePath)&&Path.IsPathFullyQualified(runtimePath))
        {
            string serverPath=Path.GetFullPath(runtimePath);
            string serverDir=Directory.Exists(serverPath)?serverPath:Path.GetDirectoryName(serverPath)!;
            string runtimeParent=Path.GetFullPath(Path.Combine(serverDir,".."));
            string fromRuntime=Path.Combine(runtimeParent,fileName);
            if(File.Exists(fromRuntime))return fromRuntime;
        }
        if(Path.IsPathFullyQualified(AppContext.BaseDirectory))
        {
            string installed=Path.Combine(AppContext.BaseDirectory,"runtime",fileName);
            if(File.Exists(installed))return installed;
        }
        return null;
    }

    internal string ResolveAssetPath(string fileName)=>
        ResolveRuntimeAsset(ModelPath,ServerPath,fileName)
        ??Path.Combine(Path.GetDirectoryName(ModelPath)!,fileName);

    internal static async Task<LlamaPinnedRuntime> CreateAsync(string runtimePath,string modelPath,CancellationToken token,LlamaModelSpec? modelSpec=null,string? additionalCudaDirectory=null,bool includeCuda=true)
    {
        if(!Path.IsPathFullyQualified(runtimePath)||!Path.IsPathFullyQualified(modelPath))throw new ArgumentException("Selecciona rutas locales absolutas del runtime y GGUF.");
        runtimePath=Path.GetFullPath(runtimePath);modelPath=Path.GetFullPath(modelPath);
        if(Directory.Exists(runtimePath))runtimePath=Path.Combine(runtimePath,"llama-server.exe");
        string directory=Path.GetDirectoryName(runtimePath)!;
        var spec=modelSpec??new LlamaModelSpec(LlamaBackendOptions.PinnedModelSha256,768,"Q8_0",true);
        string? cacheKey=TryBuildRuntimeCacheKey(runtimePath,directory,modelPath,spec,additionalCudaDirectory,includeCuda);
        if(cacheKey is not null&&verifiedRuntimeCache.TryGetValue(cacheKey,out var cachedRuntime))
        {
            return cachedRuntime;
        }
        if(string.Equals(Path.GetFileName(directory),CudaDirectoryName,StringComparison.OrdinalIgnoreCase))
        {
            var directCuda=await TryLoadVerifiedCudaOptionsAsync(directory,modelPath,spec,token).ConfigureAwait(false)
                ??throw new InvalidDataException("Manifiesto CUDA ausente o incompleto.");
            var createdDirect=new LlamaPinnedRuntime(directCuda,EnumerateProcess){UseWorkerInventory=true,SupportsMultimodalProjector=spec.SupportsMultimodal,HasVerifiedCudaRuntime=true};
            if(cacheKey is not null)verifiedRuntimeCache[cacheKey]=createdDirect;
            return createdDirect;
        }
        string archivePath=Path.GetFullPath(Path.Combine(directory,"..",ArchiveName));
        await LlamaRuntimeContracts.VerifyArtifact(new LlamaArtifact(archivePath,ArchiveSha256),token).ConfigureAwait(false);
        var dependencies=new List<LlamaArtifact>();
        using(var archive=ZipFile.OpenRead(archivePath))foreach(var entry in archive.Entries.Where(e=>e.Name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)))
        {
            token.ThrowIfCancellationRequested();
            if(entry.FullName!=entry.Name||dependencies.Any(d=>string.Equals(Path.GetFileName(d.Path),entry.Name,StringComparison.OrdinalIgnoreCase)))throw new InvalidDataException("Distribución nativa con rutas o dependencias inesperadas.");
            using var stream=entry.Open();var hash=await SHA256.HashDataAsync(stream,token).ConfigureAwait(false);dependencies.Add(new LlamaArtifact(Path.Combine(directory,entry.Name),Convert.ToHexString(hash)));
        }
        if(dependencies.Count==0||Directory.EnumerateFiles(directory).Where(p=>p.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)).Any(file=>!dependencies.Any(d=>string.Equals(d.Path,file,StringComparison.OrdinalIgnoreCase))))throw new InvalidDataException("Runtime contiene DLLs fuera del paquete fijado.");
        var options=new LlamaBackendOptions(new LlamaArtifact(runtimePath,LlamaBackendOptions.PinnedVulkanServerSha256),new LlamaArtifact(modelPath,spec.Sha256),"none")
        {
            RuntimeDependencies=dependencies.ToArray(),
            NativeDimension=spec.NativeDimension,
            Quantization=spec.Quantization
        };
        LlamaBackendOptions? cudaOptions=null;
        if(includeCuda)
        {
            string cudaDirectory=Path.GetFullPath(Path.Combine(directory,"..",CudaDirectoryName));
            cudaOptions=await TryLoadVerifiedCudaOptionsAsync(cudaDirectory,modelPath,spec,token).ConfigureAwait(false);
            if(cudaOptions is null&&!string.IsNullOrWhiteSpace(additionalCudaDirectory)&&Path.IsPathFullyQualified(additionalCudaDirectory))
            {
                cudaOptions=await TryLoadVerifiedCudaOptionsAsync(Path.GetFullPath(additionalCudaDirectory),modelPath,spec,token).ConfigureAwait(false);
            }
        }
        // This factory builds the manifest from the verified distribution. The
        // enumerator verifies executable/DLLs before executing them, and StartCore
        // verifies every artifact (including GGUF) immediately before model launch.
        // Hashing the GGUF here too read the whole model twice on a cold start.
        var created=new LlamaPinnedRuntime(cudaOptions??options,EnumerateProcess){UseWorkerInventory=true,SupportsMultimodalProjector=spec.SupportsMultimodal,HasVerifiedCudaRuntime=cudaOptions is not null};
        if(cacheKey is not null)verifiedRuntimeCache[cacheKey]=created;
        return created;
    }

    static string? TryBuildRuntimeCacheKey(string runtimePath,string directory,string modelPath,LlamaModelSpec spec,string? additionalCudaDirectory,bool includeCuda)
    {
        try
        {
            var sb=new StringBuilder(512);
            sb.Append(runtimePath).Append('|').Append(modelPath).Append('|')
              .Append(spec.Sha256).Append('|').Append(spec.NativeDimension).Append('|')
              .Append(spec.Quantization).Append('|').Append(spec.SupportsMultimodal).Append('|')
              .Append(includeCuda).Append('|').Append(additionalCudaDirectory??"");
            AppendFileStamp(sb,"model",modelPath);
            if(string.Equals(Path.GetFileName(directory),CudaDirectoryName,StringComparison.OrdinalIgnoreCase))
            {
                AppendDirectoryStamps(sb,"direct-cuda",directory,includeManifest:true);
            }
            else
            {
                string archivePath=Path.GetFullPath(Path.Combine(directory,"..",ArchiveName));
                AppendFileStamp(sb,"archive",archivePath);
                AppendDirectoryStamps(sb,"vulkan",directory,includeManifest:false);
                if(includeCuda)
                {
                    string siblingCuda=Path.GetFullPath(Path.Combine(directory,"..",CudaDirectoryName));
                    AppendDirectoryStamps(sb,"cuda-sibling",siblingCuda,includeManifest:true);
                    if(!string.IsNullOrWhiteSpace(additionalCudaDirectory)&&Path.IsPathFullyQualified(additionalCudaDirectory))
                    {
                        AppendDirectoryStamps(sb,"cuda-extra",Path.GetFullPath(additionalCudaDirectory),includeManifest:true);
                    }
                }
            }
            return sb.ToString();
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    static void AppendFileStamp(StringBuilder sb,string label,string path)
    {
        sb.Append('\n').Append(label).Append('=');
        if(!File.Exists(path)){sb.Append("missing");return;}
        var info=new FileInfo(path);
        sb.Append(info.Length).Append(':').Append(info.LastWriteTimeUtc.Ticks).Append(':').Append((int)info.Attributes);
    }

    static void AppendDirectoryStamps(StringBuilder sb,string label,string directory,bool includeManifest)
    {
        sb.Append('\n').Append(label).Append('=');
        if(!Directory.Exists(directory)){sb.Append("missing");return;}
        var dirInfo=new DirectoryInfo(directory);
        sb.Append((int)dirInfo.Attributes);
        if(includeManifest)
        {
            AppendFileStamp(sb,label+":manifest",Path.Combine(directory,CudaManifestName));
        }
        var files=Directory.EnumerateFiles(directory)
            .Where(p=>p.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)||p.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
            .OrderBy(p=>p,StringComparer.OrdinalIgnoreCase);
        foreach(string file in files)
        {
            var info=new FileInfo(file);
            sb.Append(';').Append(info.Name).Append('=').Append(info.Length).Append(':').Append(info.LastWriteTimeUtc.Ticks).Append(':').Append((int)info.Attributes);
        }
    }

    internal static async Task<LlamaBackendOptions?> TryLoadVerifiedCudaOptionsAsync(string cudaDirectory,string modelPath,LlamaModelSpec spec,CancellationToken token)
    {
        if(!Directory.Exists(cudaDirectory))return null;
        string manifestPath=Path.Combine(cudaDirectory,CudaManifestName);
        if(!File.Exists(manifestPath))return null;
        RejectReparsePoint(cudaDirectory);
        RejectReparsePoint(manifestPath);

        byte[] manifestBytes=await ReadBoundedFileAsync(manifestPath,MaxCudaManifestBytes,token).ConfigureAwait(false);
        CudaRuntimeManifest manifest;
        try
        {
            manifest=JsonSerializer.Deserialize<CudaRuntimeManifest>(manifestBytes,new JsonSerializerOptions{MaxDepth=16})
                ??throw new InvalidDataException("Manifiesto CUDA vacío.");
        }
        catch(JsonException ex)
        {
            throw new InvalidDataException("Manifiesto CUDA inválido.",ex);
        }

        if(manifest.SchemaVersion!=1||!IsSafeSingleFileName(manifest.ServerFile)||!IsHexSha256(manifest.ServerSha256)||manifest.Files is null||manifest.Files.Count==0)
            throw new InvalidDataException("Contrato de manifiesto CUDA inválido.");

        var verifiedNames=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dependencies=new List<LlamaArtifact>(manifest.Files.Count);
        bool hasCudaBackend=false;
        foreach(var (name,sha) in manifest.Files)
        {
            token.ThrowIfCancellationRequested();
            if(!IsSafeSingleFileName(name)||!name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)||!IsHexSha256(sha)||!verifiedNames.Add(name))
                throw new InvalidDataException("Dependencia CUDA inválida en manifiesto.");
            if(name.Equals(CudaBackendDll,StringComparison.OrdinalIgnoreCase))hasCudaBackend=true;
            string fullPath=Path.Combine(cudaDirectory,name);
            RejectReparsePoint(fullPath);
            var artifact=new LlamaArtifact(fullPath,sha);
            await LlamaRuntimeContracts.VerifyArtifact(artifact,token).ConfigureAwait(false);
            dependencies.Add(artifact);
        }
        if(!hasCudaBackend)throw new InvalidDataException("El manifiesto CUDA no declara ggml-cuda.dll.");

        string serverPath=Path.Combine(cudaDirectory,manifest.ServerFile!);
        RejectReparsePoint(serverPath);
        var serverArtifact=new LlamaArtifact(serverPath,manifest.ServerSha256!);
        await LlamaRuntimeContracts.VerifyArtifact(serverArtifact,token).ConfigureAwait(false);

        foreach(string file in Directory.EnumerateFiles(cudaDirectory))
        {
            string fileName=Path.GetFileName(file);
            if(fileName.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)&&!verifiedNames.Contains(fileName))
                throw new InvalidDataException("El runtime CUDA contiene DLLs fuera del manifiesto fijado.");
            if(fileName.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&!fileName.Equals(manifest.ServerFile,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("El runtime CUDA contiene ejecutables fuera del manifiesto fijado.");
        }

        return new LlamaBackendOptions(serverArtifact,new LlamaArtifact(modelPath,spec.Sha256),"none")
        {
            RuntimeDependencies=dependencies.ToArray(),
            NativeDimension=spec.NativeDimension,
            Quantization=spec.Quantization
        };
    }

    static bool IsSafeSingleFileName(string? name)=>
        !string.IsNullOrWhiteSpace(name)&&name is not ("." or "..")&&!name.Contains('/')&&!name.Contains('\\')&&!name.Contains(':')&&!name.Any(c=>c<' ');

    static bool IsHexSha256(string? value)=>
        value is {Length:64}&&value.All(Uri.IsHexDigit);

    static void RejectReparsePoint(string path)
    {
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("El runtime CUDA no puede atravesar enlaces simbólicos.");
    }

    static async Task<byte[]> ReadBoundedFileAsync(string path,int maxBytes,CancellationToken token)
    {
        await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,4096,FileOptions.Asynchronous|FileOptions.SequentialScan);
        if(stream.Length>maxBytes)throw new InvalidDataException("Manifiesto CUDA demasiado grande.");
        var buffer=new byte[stream.Length];
        int offset=0;
        while(offset<buffer.Length)
        {
            int read=await stream.ReadAsync(buffer.AsMemory(offset),token).ConfigureAwait(false);
            if(read<=0)break;
            offset+=read;
        }
        return offset==buffer.Length?buffer:buffer[..offset];
    }

    internal LlamaBackendOptions CreateOptions(string deviceId,int threads=4)=>template with{Device=deviceId,Threads=Math.Clamp(threads,1,128)};
    internal NativeWorkerBackend CreateBackend(string deviceId,int threads=4)=>new(CreateOptions(deviceId,threads));
    // Discovery does not activate a runtime, enumerate hardware or execute a model.
    internal static bool TryFindKnownEvaluation(string appBase,out string runtimePath,out string modelPath,int maxAncestors=3)
    {
        runtimePath=modelPath="";if(!Path.IsPathFullyQualified(appBase)||maxAncestors<0||maxAncestors>3)return false;
        DirectoryInfo? directory=new(Path.GetFullPath(appBase));
        for(int level=0;directory is not null&&level<=maxAncestors;level++,directory=directory.Parent)
        {
            string root=Path.Combine(directory.FullName,".evaluation");
            string server=Path.Combine(root,"llama-b11671-vulkan","llama-server.exe"),model=Path.Combine(root,"embeddinggemma-2-Q8_0.gguf");
            if(File.Exists(Path.Combine(root,"llama-b11671-vulkan","llama.dll"))&&File.Exists(model)&&File.Exists(Path.Combine(root,ArchiveName))){runtimePath=server;modelPath=model;return true;}
        }
        return false;
    }
    internal static Func<bool>? LiveNvidiaPresent { get; set; }

    internal async Task<IReadOnlyList<LlamaDevice>> EnumerateDevicesAsync(CancellationToken token,bool forceRefresh=false)
    {
        await enumerationGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(!forceRefresh&&cachedDevices is not null)
            {
                // If a discrete NVIDIA GPU hot-plugged (e.g. Armoury Crate Eco -> Standard), refresh stale inventory.
                bool hasCachedNvidia=cachedDevices.Any(d=>d.Name.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase)||d.Id.StartsWith("CUDA",StringComparison.OrdinalIgnoreCase));
                if(hasCachedNvidia||LiveNvidiaPresent?.Invoke()!=true)return cachedDevices;
            }
            if(UseWorkerInventory){cachedDevices=await NativeWorkerBackend.EnumerateDevices(template,token).ConfigureAwait(false);return cachedDevices;}
            foreach(var artifact in new[]{template.Server}.Concat(template.RuntimeDependencies))await LlamaRuntimeContracts.VerifyArtifact(artifact,token).ConfigureAwait(false);
            // Owned Scout worker: a short device probe that needs the runtime
            // folder for its DLLs; it exits before this method returns.
            var info=new ProcessStartInfo(template.Server.Path){WorkingDirectory=Path.GetDirectoryName(template.Server.Path)!,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(var key in info.Environment.Keys.Where(k=>k.StartsWith("LLAMA_",StringComparison.OrdinalIgnoreCase)).ToArray())info.Environment.Remove(key);
            info.ArgumentList.Add("--list-devices");
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try{cachedDevices=ParseDevices(await enumerate(info,timeout.Token).ConfigureAwait(false));}
            catch(OperationCanceledException) when(!token.IsCancellationRequested){throw new TimeoutException("La enumeración nativa excedió el plazo.");}
            return cachedDevices;
        }
        finally{enumerationGate.Release();}
    }
    internal static IReadOnlyList<LlamaDevice> ParseDevices(string output)
    {
        var devices=new List<LlamaDevice>();
        foreach(var raw in output.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries))
        {
            var match=Regex.Match(raw,@"^\s*(Vulkan[0-9]+|CUDA[0-9]+):\s*(.+?)\s*$",RegexOptions.CultureInvariant);
            if(!match.Success)continue;
            string id=match.Groups[1].Value,name=Regex.Replace(match.Groups[2].Value,@"\s+\([0-9]+(?:\.[0-9]+)?\s*(?:MiB|GiB|MB|GB)\b.*$","").Trim();
            if(name.Length==0||name.Length>512||devices.Any(d=>d.Id==id))throw new InvalidDataException("Enumeración nativa inválida o duplicada.");
            devices.Add(new LlamaDevice(id,name,raw.Trim()));
        }
        return Array.AsReadOnly(devices.ToArray());
    }
    static async Task<string> EnumerateProcess(ProcessStartInfo info,CancellationToken token)
    {
        var output=new StringBuilder();object sync=new();
        await using var process=new OwnedLlamaProcess(info,line=>{lock(sync){if(output.Length<65536)output.AppendLine(line.Length>4096?line[..4096]:line);}});
        await process.WaitForExitAsync(token).ConfigureAwait(false);
        if(process.ExitCode!=0)throw new InvalidOperationException("El runtime no pudo enumerar dispositivos: "+process.Diagnostic);
        lock(sync)return output.ToString();
    }
}
