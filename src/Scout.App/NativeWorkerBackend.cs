using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

internal interface INativeEmbeddingBackend : IEmbeddingBackend
{
    int? ProcessId { get; }
    long CommitBudgetBytes { get; }
    bool HasProjector { get; }
    Task<EmbeddingBatch> EmbedMediaAsync(byte[] bytes, NativeMediaKind kind, CancellationToken token);
}
internal sealed record NativeWorkerRequest(int Version, string Operation, LlamaBackendOptions? Options = null, string[]? Texts = null, byte[]? Media = null);
internal sealed record NativeWorkerResponse(int Version, float[][]? Vectors = null, string? Error = null, LlamaDevice[]? Devices = null);

/// <summary>Private inherited pipes, bounded frames, one request in flight. A cancelled
/// computation drains at its native boundary before another request uses the context.</summary>
internal sealed class NativeWorkerBackend : INativeEmbeddingBackend
{
    readonly LlamaBackendOptions options;
    readonly SemaphoreSlim gate = new(1);
    readonly CancellationTokenSource lifetime = new();
    Process? process; ProcessResourceJob? job; Task? diagnostics;
    TimeSpan startup; bool disposed;
    public EmbeddingProfile Profile { get; }
    public int? ProcessId => process is { HasExited: false } ? process.Id : null;
    public long CommitBudgetBytes => LlamaEmbeddingBackend.NativeMemoryBudget(HasProjector && options.Device != "none");
    public bool HasProjector => options.Projector is not null;
    internal NativeWorkerBackend(LlamaBackendOptions options)
    {
        this.options = options;
        // A new, versioned runtime contract preserves legacy databases without mixing spaces.
        var legacy = new LlamaEmbeddingBackend(options); Profile = legacy.Profile with { Id = legacy.Profile.Id + "|ipc-b11671-v1", InputPolicy = legacy.Profile.InputPolicy + "|ipc-b11671-v1" };
        legacy.DisposeAsync().GetAwaiter().GetResult();
    }
    internal static async Task<LlamaDevice[]> EnumerateDevices(LlamaBackendOptions options, CancellationToken token)
    {
        // Owned Scout worker: Scout.exe in worker mode, job-limited and killed in
        // finally; it never outlives this call, so its directory cannot block updates.
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Scout.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("--native-embedding-worker");
        using var process = Process.Start(start) ?? throw new IOException("No se pudo iniciar el inventario nativo.");
        using var job = new ProcessResourceJob(512L * 1024 * 1024, 20); job.Assign(process); var drain = Drain(process.StandardError);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            await NativeWorkerProtocol.Write(process.StandardInput.BaseStream, new NativeWorkerRequest(1, "devices", options), timeout.Token).ConfigureAwait(false);
            var response = await NativeWorkerProtocol.Read<NativeWorkerResponse>(process.StandardOutput.BaseStream, timeout.Token).ConfigureAwait(false); Validate(response);
            return response.Devices ?? throw new InvalidDataException("Inventario nativo vacío.");
        }
        finally { if (!process.HasExited) process.Kill(true); await drain.ConfigureAwait(false); }
    }
    public async Task StartAsync(CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { await Ensure(token).ConfigureAwait(false); } finally { gate.Release(); }
    }
    async Task Ensure(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this); if (process is { HasExited: false }) return;
        Stop(); var watch = Stopwatch.StartNew();
        // Owned Scout worker: it loads native runtimes beside Scout.exe and is
        // stopped with this backend, so the installation directory is intended.
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Scout.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = AppContext.BaseDirectory };
        info.ArgumentList.Add("--native-embedding-worker");
        process = Process.Start(info) ?? throw new IOException("No se pudo iniciar el worker nativo.");
        try
        {
            job = new ProcessResourceJob(CommitBudgetBytes, options.Threads <= 2 ? 20 : 50); job.Assign(process);
            diagnostics = Drain(process.StandardError);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token); deadline.CancelAfter(options.StartupTimeout);
            await NativeWorkerProtocol.Write(process.StandardInput.BaseStream, new NativeWorkerRequest(1, "initialize", options), deadline.Token).ConfigureAwait(false);
            var response = await NativeWorkerProtocol.Read<NativeWorkerResponse>(process.StandardOutput.BaseStream, deadline.Token).ConfigureAwait(false);
            Validate(response); startup = watch.Elapsed;
        }
        catch { Stop(); throw; }
    }
    public Task<EmbeddingBatch> EmbedAsync(System.Collections.Generic.IReadOnlyList<string> inputs, EmbeddingInputKind kind, CancellationToken token)
    {
        if (inputs is null || inputs.Count is < 1 or > 8 || inputs.Any(t => t is null || t.Length > 16000)) throw new ArgumentException("Lote de textos inválido.");
        return Request(new(1, "text", Texts: inputs.Select(t => EmbeddingText.Prepare(t, kind)).ToArray()), Profile.Id, inputs.Count, token);
    }
    public Task<EmbeddingBatch> EmbedMediaAsync(byte[] bytes, NativeMediaKind kind, CancellationToken token)
    {
        if (!HasProjector || bytes is null || bytes.Length is < 12 or > 16 * 1024 * 1024 || kind is not (NativeMediaKind.Image or NativeMediaKind.Audio)) throw new ArgumentException("Derivado multimedia inválido.");
        string profile = Profile.Id[..Profile.Id.IndexOf("|ipc-b11671-v1", StringComparison.Ordinal)] + "|media-v1|mmproj:" + options.Projector!.Sha256.ToLowerInvariant() + "|image-tokens=70-280|marker-only|first256-l2";
        return Request(new(1, "media", Media: bytes), profile, 1, token);
    }
    async Task<EmbeddingBatch> Request(NativeWorkerRequest request, string profile, int count, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        bool drained = false;
        try
        {
            await Ensure(token).ConfigureAwait(false); token.ThrowIfCancellationRequested();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); deadline.CancelAfter(options.RequestTimeout);
            var watch = Stopwatch.StartNew();
            // Once written, caller cancellation cannot abandon a frame and corrupt the next reply.
            await NativeWorkerProtocol.Write(process!.StandardInput.BaseStream, request, deadline.Token).ConfigureAwait(false);
            var response = await NativeWorkerProtocol.Read<NativeWorkerResponse>(process.StandardOutput.BaseStream, deadline.Token).ConfigureAwait(false);
            drained = true; Validate(response);
            if (response.Vectors is null || response.Vectors.Length != count || response.Vectors.Any(v => v.Length != 256 || v.Any(n => !float.IsFinite(n)))) throw new InvalidDataException("Respuesta nativa inválida.");
            token.ThrowIfCancellationRequested(); return new(profile, response.Vectors, new(startup, watch.Elapsed, count, options.NativeDimension, null));
        }
        catch (OperationCanceledException) when (drained && token.IsCancellationRequested && !lifetime.IsCancellationRequested) { throw; }
        catch { Stop(); throw; }
        finally { gate.Release(); }
    }
    static void Validate(NativeWorkerResponse response)
    { if (response.Version != 1) throw new InvalidDataException("Versión IPC incompatible."); if (response.Error is not null) throw new InvalidOperationException("Worker nativo: " + response.Error); }
    static async Task Drain(StreamReader reader) { char[] buffer = new char[2048]; try { while (await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false) > 0) { } } catch (IOException) { } catch (ObjectDisposedException) { } }
    void Stop()
    {
        if (process is not null) { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } process.Dispose(); process = null; }
        job?.Dispose(); job = null;
    }
    public async ValueTask DisposeAsync()
    { lifetime.Cancel(); await gate.WaitAsync().ConfigureAwait(false); try { disposed = true; Stop(); if (diagnostics is not null) await diagnostics.ConfigureAwait(false); } finally { gate.Release(); } }
}

internal static class NativeWorkerProtocol
{
    const int MaximumFrame = 24 * 1024 * 1024;
    internal static async Task Write<T>(Stream stream, T value, CancellationToken token)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value); if (bytes.Length > MaximumFrame) throw new InvalidDataException("Mensaje IPC demasiado grande.");
        byte[] header = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        await stream.WriteAsync(header, token).ConfigureAwait(false); await stream.WriteAsync(bytes, token).ConfigureAwait(false); await stream.FlushAsync(token).ConfigureAwait(false);
    }
    internal static async Task<T> Read<T>(Stream stream, CancellationToken token)
    {
        byte[] header = new byte[4]; await stream.ReadExactlyAsync(header, token).ConfigureAwait(false); int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 1 or > MaximumFrame) throw new InvalidDataException("Longitud IPC inválida.");
        byte[] bytes = new byte[length]; await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(bytes, new JsonSerializerOptions { MaxDepth = 32 }) ?? throw new InvalidDataException("Mensaje IPC vacío.");
    }
    internal static int? TryRun(string[] args)
    {
        if (!args.Contains("--native-embedding-worker")) return null;
        try { return Task.Run(Run).GetAwaiter().GetResult(); } catch (Exception error) { Console.Error.WriteLine(error.GetType().Name + ": " + error.Message); return 3; }
    }
    static async Task<int> Run()
    {
        using var input = Console.OpenStandardInput(); using var output = Console.OpenStandardOutput();
        var init = await Read<NativeWorkerRequest>(input, CancellationToken.None);
        if (init.Version != 1 || init.Operation is not ("initialize" or "devices") || init.Options is null) return 2;
        var options = init.Options;
        // Independently authenticate the libraries and weights immediately before loading.
        foreach (var artifact in (init.Operation == "devices" ? Array.Empty<LlamaArtifact>() : new[] { options.Model }).Concat(options.RuntimeDependencies).Concat(options.Projector is null ? Array.Empty<LlamaArtifact>() : [options.Projector]))
            await LlamaEmbeddingBackend.VerifyArtifact(artifact, CancellationToken.None);
        if (init.Operation == "devices")
        {
            await Write(output, new NativeWorkerResponse(1, Devices: NativeLlamaApi.Devices(Path.GetDirectoryName(options.Server.Path)!)), CancellationToken.None); return 0;
        }
        using var native = new NativeLlamaApi(options); await Write(output, new NativeWorkerResponse(1), CancellationToken.None);
        while (true)
        {
            NativeWorkerRequest request;
            try { request = await Read<NativeWorkerRequest>(input, CancellationToken.None); } catch (EndOfStreamException) { return 0; }
            try
            {
                if (request.Version != 1) throw new InvalidDataException("Versión IPC incompatible.");
                float[][] vectors = request.Operation switch
                {
                    "text" when request.Texts is { Length: >= 1 and <= 8 } texts && texts.All(t => t is not null && t.Length <= 16000) => texts.Select(native.Embed).ToArray(),
                    "media" when request.Media is { Length: >= 12 and <= 16 * 1024 * 1024 } bytes => [native.EmbedMedia(bytes)],
                    _ => throw new InvalidDataException("Operación IPC inválida.")
                };
                await Write(output, new NativeWorkerResponse(1, vectors), CancellationToken.None);
            }
            catch (Exception error) { await Write(output, new NativeWorkerResponse(1, Error: error.GetType().Name), CancellationToken.None); }
        }
    }
}
