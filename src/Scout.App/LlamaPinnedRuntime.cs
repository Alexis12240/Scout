using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
namespace Scout;

internal sealed record LlamaDevice(string Id,string Name,string RawLine,bool? Integrated=null);
internal sealed record LlamaModelSpec(string Sha256,int NativeDimension=768,string Quantization="Q8_0",bool SupportsMultimodal=true);

internal sealed class LlamaPinnedRuntime
{
    internal const string ArchiveName="llama-b11671-bin-win-vulkan-x64.zip";
    internal const string ArchiveSha256="53758a131e48b51b284a41cec997a89446286b90340dd30f33f7e2532d1b7195";
    readonly LlamaBackendOptions template;
    readonly Func<ProcessStartInfo,CancellationToken,Task<string>> enumerate;
    readonly SemaphoreSlim enumerationGate=new(1);
    IReadOnlyList<LlamaDevice>? cachedDevices;
    bool UseWorkerInventory {get;init;}
    internal string ServerPath=>template.Server.Path;
    internal string ModelPath=>template.Model.Path;
    internal string ModelSha256=>template.Model.Sha256;
    internal bool SupportsMultimodalProjector {get;init;}=true;
    internal LlamaPinnedRuntime(LlamaBackendOptions template,Func<ProcessStartInfo,CancellationToken,Task<string>> enumerate){this.template=template;this.enumerate=enumerate;}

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

    internal static async Task<LlamaPinnedRuntime> CreateAsync(string runtimePath,string modelPath,CancellationToken token,LlamaModelSpec? modelSpec=null)
    {
        if(!Path.IsPathFullyQualified(runtimePath)||!Path.IsPathFullyQualified(modelPath))throw new ArgumentException("Selecciona rutas locales absolutas del runtime y GGUF.");
        runtimePath=Path.GetFullPath(runtimePath);modelPath=Path.GetFullPath(modelPath);
        if(Directory.Exists(runtimePath))runtimePath=Path.Combine(runtimePath,"llama-server.exe");
        string directory=Path.GetDirectoryName(runtimePath)!;
        string archivePath=Path.GetFullPath(Path.Combine(directory,"..",ArchiveName));
        await LlamaEmbeddingBackend.VerifyArtifact(new LlamaArtifact(archivePath,ArchiveSha256),token).ConfigureAwait(false);
        var dependencies=new List<LlamaArtifact>();
        using(var archive=ZipFile.OpenRead(archivePath))foreach(var entry in archive.Entries.Where(e=>e.Name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)))
        {
            token.ThrowIfCancellationRequested();
            if(entry.FullName!=entry.Name||dependencies.Any(d=>string.Equals(Path.GetFileName(d.Path),entry.Name,StringComparison.OrdinalIgnoreCase)))throw new InvalidDataException("Distribución nativa con rutas o dependencias inesperadas.");
            using var stream=entry.Open();var hash=await SHA256.HashDataAsync(stream,token).ConfigureAwait(false);dependencies.Add(new LlamaArtifact(Path.Combine(directory,entry.Name),Convert.ToHexString(hash)));
        }
        if(dependencies.Count==0||Directory.EnumerateFiles(directory).Where(p=>p.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)).Any(file=>!dependencies.Any(d=>string.Equals(d.Path,file,StringComparison.OrdinalIgnoreCase))))throw new InvalidDataException("Runtime contiene DLLs fuera del paquete fijado.");
        var spec=modelSpec??new LlamaModelSpec(LlamaBackendOptions.PinnedModelSha256,768,"Q8_0",true);
        var options=new LlamaBackendOptions(new LlamaArtifact(runtimePath,LlamaBackendOptions.PinnedVulkanServerSha256),new LlamaArtifact(modelPath,spec.Sha256),"none")
        {
            RuntimeDependencies=dependencies.ToArray(),
            NativeDimension=spec.NativeDimension,
            Quantization=spec.Quantization
        };
        // This factory builds the manifest from the verified distribution. The
        // enumerator verifies executable/DLLs before executing them, and StartCore
        // verifies every artifact (including GGUF) immediately before model launch.
        // Hashing the GGUF here too read the whole model twice on a cold start.
        return new LlamaPinnedRuntime(options,EnumerateProcess){UseWorkerInventory=true,SupportsMultimodalProjector=spec.SupportsMultimodal};
    }

    internal LlamaBackendOptions CreateOptions(string deviceId,int threads=4)=>template with{Device=deviceId,Threads=Math.Clamp(threads,1,128)};
    internal LlamaEmbeddingBackend CreateBackend(string deviceId,int threads=4)=>new(CreateOptions(deviceId,threads));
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
    internal async Task<IReadOnlyList<LlamaDevice>> EnumerateDevicesAsync(CancellationToken token)
    {
        await enumerationGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(cachedDevices is not null)return cachedDevices;
            if(UseWorkerInventory){cachedDevices=await NativeWorkerBackend.EnumerateDevices(template,token).ConfigureAwait(false);return cachedDevices;}
            foreach(var artifact in new[]{template.Server}.Concat(template.RuntimeDependencies))await LlamaEmbeddingBackend.VerifyArtifact(artifact,token).ConfigureAwait(false);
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
        await using var process=new LlamaEmbeddingBackend.OwnedLlamaProcess(info,line=>{lock(sync){if(output.Length<65536)output.AppendLine(line.Length>4096?line[..4096]:line);}});
        await process.WaitForExitAsync(token).ConfigureAwait(false);
        if(process.ExitCode!=0)throw new InvalidOperationException("El runtime no pudo enumerar dispositivos: "+process.Diagnostic);
        lock(sync)return output.ToString();
    }
}
