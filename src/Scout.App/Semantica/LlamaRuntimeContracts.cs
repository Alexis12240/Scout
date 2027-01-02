using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

internal enum NativeMediaKind { Image, Audio }
internal sealed record LlamaArtifact(string Path, string Sha256);
/// <summary>A file whose SHA-256 this Scout already checked, as it was at that moment.</summary>
internal sealed record LlamaVerifiedFile(string Path, string Sha256, long Length, long LastWriteUtcTicks);

internal sealed record LlamaBackendOptions(LlamaArtifact Server, LlamaArtifact Model, string Device)
{
    internal const string PinnedModelSha256 = "2188ac1deca4b77dffefd603c2776a9d76d9d74ec01841392982ebb840b09135";
    internal const string PinnedVulkanServerSha256 = "684c38646d9db7caf1245114a93f575cc0fbc16b1b82d6375c9d9ea52142b1f2";
    public IReadOnlyList<LlamaArtifact> RuntimeDependencies { get; init; } = Array.Empty<LlamaArtifact>();
    public LlamaArtifact? Projector { get; init; }
    public string ProjectorDevice { get; init; } = "none";
    internal const string PinnedProjectorSha256 = "c4a8a52691ecef40618438928bdf9e68379b854e24166f292592353db0aab64f";
    public int NativeDimension { get; init; } = 768;
    public int ContextTokens { get; init; } = 4096;
    public int BatchTokens { get; init; } = 4096;
    public int MaxSequences { get; init; } = 16;
    public int Threads { get; init; } = 4;
    internal const int MaxSupportedSequences = 64;
    internal const int MaxRecommendedBatchTokens = 16384;
    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(90);
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(90);
    public string Quantization { get; init; } = "Q8_0";
}

internal static class LlamaRuntimeContracts
{
    internal const string IpcProfileSuffix = "|ipc-b11671-v2|chunk=1600-256|title=document-name";

    internal static long NativeMemoryBudget(bool multimodalGpu = false, bool cudaBackend = false)
    {
        var value = Environment.GetEnvironmentVariable("SCOUT_NATIVE_JOB_BYTES");
        if (string.IsNullOrWhiteSpace(value))
        {
            if (cudaBackend) return (multimodalGpu ? 5L : 4L) * 1024 * 1024 * 1024;
            return (multimodalGpu ? 3L : 2L) * 1024 * 1024 * 1024;
        }
        if (!long.TryParse(value, out var bytes) || bytes < 64L * 1024 * 1024 || bytes > 8L * 1024 * 1024 * 1024)
            throw new InvalidDataException("SCOUT_NATIVE_JOB_BYTES: 64 MiB a 8 GiB.");
        return bytes;
    }

    internal static bool HasCudaBackend(LlamaBackendOptions options) =>
        options.RuntimeDependencies.Any(d => Path.GetFileName(d.Path).Equals(LlamaPinnedRuntime.CudaBackendDll, StringComparison.OrdinalIgnoreCase))
        || options.Device.StartsWith("CUDA", StringComparison.OrdinalIgnoreCase);

    internal static void ValidateOptions(LlamaBackendOptions o)
    {
        foreach (var artifact in new[] { o.Server, o.Model }.Concat(o.RuntimeDependencies).Concat(o.Projector is null ? Array.Empty<LlamaArtifact>() : [o.Projector]))
        {
            if (!Path.IsPathFullyQualified(artifact.Path) || !Regex.IsMatch(artifact.Sha256, "\\A[0-9a-fA-F]{64}\\z"))
                throw new ArgumentException("Se requieren rutas absolutas y SHA256 de artefactos fijados.");
        }
        if (!Regex.IsMatch(o.Device, "\\A(?:none|Vulkan[0-9]+|CUDA[0-9]+)\\z"))
            throw new ArgumentException("Selecciona un dispositivo enumerado explícito: none, VulkanN o CUDAN.");
        if (!Regex.IsMatch(o.ProjectorDevice, "\\A(?:none|Vulkan[0-9]+|CUDA[0-9]+)\\z"))
            throw new ArgumentException("Dispositivo de proyector inválido.");
        if (o.NativeDimension < SemanticModelContract.Dimension || o.NativeDimension > 8192 || o.ContextTokens < 32 || o.ContextTokens > 65536 || o.BatchTokens < 32 || o.BatchTokens > 65536 || o.MaxSequences < 1 || o.MaxSequences > 64 || o.Threads < 1 || o.Threads > 128)
            throw new ArgumentOutOfRangeException(nameof(o));
        if (o.StartupTimeout <= TimeSpan.Zero || o.StartupTimeout > TimeSpan.FromMinutes(10) || o.RequestTimeout <= TimeSpan.Zero || o.RequestTimeout > TimeSpan.FromMinutes(20) || !Regex.IsMatch(o.Quantization, "\\A[A-Za-z0-9_]+\\z"))
            throw new ArgumentOutOfRangeException(nameof(o));
    }

    internal static EmbeddingProfile BuildBaseProfile(LlamaBackendOptions options)
    {
        ValidateOptions(options);
        var runtime = options.Server.Sha256.ToLowerInvariant()
            + string.Concat(options.RuntimeDependencies.Select(d => "|" + Path.GetFileName(d.Path) + ":" + d.Sha256.ToLowerInvariant()).OrderBy(s => s, StringComparer.Ordinal));
        string runtimeHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(runtime))).ToLowerInvariant();
        string policy = $"text|document=title-text-v1|query=search-result-v1|code-query=code-retrieval-v1|first256-l2|native={options.NativeDimension}|pooling=mean|ctx={options.ContextTokens}|batch={options.BatchTokens}|http-batch=1|token-preflight=special-true-reserve8|chunk=3000-350|v2";
        return new EmbeddingProfile(
            $"llama.cpp-experimental|gguf:{options.Model.Sha256.ToLowerInvariant()}|runtime:{runtimeHash}|{options.Quantization}|{policy}",
            SemanticModelContract.Dimension,
            options.Model.Sha256.ToLowerInvariant(),
            runtimeHash,
            policy);
    }

    internal static EmbeddingProfile BuildNativeProfile(LlamaBackendOptions options)
    {
        var baseProfile = BuildBaseProfile(options);
        return baseProfile with
        {
            Id = baseProfile.Id + IpcProfileSuffix,
            InputPolicy = baseProfile.InputPolicy + IpcProfileSuffix
        };
    }

    internal static string MediaProfileId(string textProfile, string? projectorSha256 = null)
    {
        string effectiveProjector = projectorSha256 ?? LlamaBackendOptions.PinnedProjectorSha256;
        int suffix = textProfile.IndexOf("|ipc-b11671-", StringComparison.Ordinal);
        return (suffix < 0 ? textProfile : textProfile[..suffix])
            + "|media-v1|mmproj:" + effectiveProjector.ToLowerInvariant()
            + "|image-tokens=70-280|marker-only|first256-l2";
    }

    internal static async Task VerifyArtifact(LlamaArtifact artifact, CancellationToken token)
    {
        await using var stream = new FileStream(artifact.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var actual = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(artifact.Sha256)))
            throw new InvalidDataException("SHA256 no coincide: " + Path.GetFileName(artifact.Path));
    }

    const int MaximumVerifiedFiles = 256;
    static readonly ConcurrentDictionary<string, LlamaVerifiedFile> verifiedFiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Checks every file against its SHA-256, several at once, and returns what it checked. The engine is more than
    /// 1 GB: a file this process already read in full is read again only if its size or date changed, as dictation does.</summary>
    internal static async Task<LlamaVerifiedFile[]> VerifyArtifacts(IEnumerable<LlamaArtifact> artifacts, CancellationToken token, IReadOnlyList<LlamaVerifiedFile>? alreadyVerified = null)
    {
        foreach (var file in alreadyVerified ?? []) Remember(file);
        var results = new ConcurrentBag<LlamaVerifiedFile>();
        await Parallel.ForEachAsync(artifacts,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4), CancellationToken = token },
            async (artifact, cancel) =>
            {
                if (verifiedFiles.TryGetValue(VerifiedKey(artifact.Path, artifact.Sha256), out var known) && Stamp(artifact) == known) { results.Add(known); return; }
                var before = Stamp(artifact);
                await VerifyArtifact(artifact, cancel).ConfigureAwait(false);
                // A file written while it was being read is not remembered.
                if (Stamp(artifact) == before) Remember(before);
                results.Add(before);
            }).ConfigureAwait(false);
        return results.ToArray();
    }

    static string VerifiedKey(string path, string sha256) => path + "|" + sha256.ToUpperInvariant();
    static void Remember(LlamaVerifiedFile file)
    {
        if (verifiedFiles.Count >= MaximumVerifiedFiles) verifiedFiles.Clear();
        verifiedFiles[VerifiedKey(file.Path, file.Sha256)] = file;
    }
    static LlamaVerifiedFile Stamp(LlamaArtifact artifact)
    {
        var file = new FileInfo(artifact.Path);
        return new(artifact.Path, artifact.Sha256.ToUpperInvariant(), file.Length, file.LastWriteTimeUtc.Ticks);
    }
}

internal sealed class OwnedLlamaProcess : IAsyncDisposable
{
    readonly Process process;
    readonly ProcessResourceJob job;
    string diagnostic = "";
    bool stopped;

    public bool HasExited { get { try { return stopped || process.HasExited; } catch { return true; } } }
    public int? Id => HasExited ? null : process.Id;
    public string Diagnostic => Volatile.Read(ref diagnostic);
    internal Task WaitForExitAsync(CancellationToken token) => process.WaitForExitAsync(token);
    internal int ExitCode => process.ExitCode;
    /// <summary>The windows of the person go first, for the processor and for the graphics card.</summary>
    internal void Yield() => WorkerPriority.Yield(process);
    internal void Attend() => WorkerPriority.Attend(process);

    internal OwnedLlamaProcess(ProcessStartInfo info, Action<string>? output = null, long memoryBytes = 2L * 1024 * 1024 * 1024, int cpuPercent = 20)
    {
        if (memoryBytes < 64L * 1024 * 1024 || cpuPercent is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(memoryBytes));
        job = new ProcessResourceJob(memoryBytes, cpuPercent);
        process = new Process { StartInfo = info };
        try
        {
            if (!process.Start()) throw new InvalidOperationException("No se pudo iniciar llama.cpp.");
            job.Assign(process);
            process.OutputDataReceived += (_, e) => { if (e.Data is not null) output?.Invoke(e.Data); };
            process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    Volatile.Write(ref diagnostic, e.Data.Length > 500 ? e.Data[^500..] : e.Data);
                    output?.Invoke(e.Data);
                }
            };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        // Best-effort cleanup only: the original start failure is rethrown below.
        catch
        {
            try { if (!process.HasExited) process.Kill(true); } catch { }
            process.Dispose();
            job.Dispose();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (stopped) return;
        stopped = true;
        try
        {
            if (!process.HasExited) process.Kill(true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        finally
        {
            job.Dispose();
            process.Dispose();
        }
    }

    internal uint EnforcedCpuRate => job.CpuRate;
}
