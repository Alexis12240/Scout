using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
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
internal sealed record NativeWorkerRequest(int Version, string Operation, LlamaBackendOptions? Options = null, string[]? Texts = null, byte[]? Media = null, LlamaVerifiedFile[]? Verified = null);
internal sealed record NativeWorkerResponse(int Version, float[][]? Vectors = null, string? Error = null, LlamaDevice[]? Devices = null);

/// <summary>Private inherited pipes, bounded frames, one request in flight. A cancelled
/// computation drains at its native boundary before another request uses the context.</summary>
internal sealed class NativeWorkerBackend : INativeEmbeddingBackend
{
    internal const int MaxBatchSize = 64;
    internal const int MaximumTextCharacters = 16000;
    const long DeviceInventoryMemoryBudgetBytes = 512L * 1024 * 1024;
    const long CudaDeviceInventoryMemoryBudgetBytes = 2L * 1024 * 1024 * 1024;
    const int DeviceInventoryCpuPercent = 20;
    const int CudaDeviceInventoryCpuPercent = 80;
    const int EconomyWorkerCpuPercent = 20;
    const int NormalWorkerCpuPercent = 50;
    const int EconomyThreadThreshold = 2;
    static readonly TimeSpan DefaultDeviceInventoryTimeout = TimeSpan.FromSeconds(20);
    static readonly TimeSpan CudaDeviceInventoryTimeout = TimeSpan.FromSeconds(60);
    // The base policy keeps its historical "chunk=3000-350" text so the previous
    // runtime's store keeps its identity and stays searchable. The suffix states the
    // representation v2 actually embeds: 1600/256 boundary-aware chunks (CodeEvidence
    // for code) behind the document's real title.
    internal const string IpcProfileSuffix = LlamaRuntimeContracts.IpcProfileSuffix;
    readonly LlamaBackendOptions options;
    // Starts the worker process; a seam for checks that need a worker which never answers.
    readonly Func<ProcessStartInfo, Process?> start;
    readonly Func<int>? cpuPercentProvider;
    readonly SemaphoreSlim gate = new(1);
    readonly CancellationTokenSource lifetime = new();
    Process? process; ProcessResourceJob? job; Task? diagnostics;
    TimeSpan startup; bool disposed;
    internal int LastBatchSize { get; private set; }
    internal int LastSyncedCpuPercent { get; private set; }
    public EmbeddingProfile Profile { get; }
    public int? ProcessId => process is { HasExited: false } ? process.Id : null;
    public long CommitBudgetBytes => LlamaRuntimeContracts.NativeMemoryBudget(HasProjector && options.Device != "none", LlamaRuntimeContracts.HasCudaBackend(options));
    public bool HasProjector => options.Projector is not null;
    internal NativeWorkerBackend(LlamaBackendOptions options, Func<ProcessStartInfo, Process?>? start = null, Func<int>? cpuPercentProvider = null)
    {
        Profile = LlamaRuntimeContracts.BuildNativeProfile(options);
        this.options = options with { RuntimeDependencies = options.RuntimeDependencies.ToArray() };
        this.start = start ?? Process.Start;
        this.cpuPercentProvider = cpuPercentProvider;
    }
    // Each deadline below is the worker's own bound, not the caller's cancellation. When it
    // expires the failure is reported as TimeoutException naming the step: surfaced as an
    // OperationCanceledException it read "The operation was canceled." to the user and was
    // excluded from Auto's CPU fallback like a real cancel.
    internal static async Task<LlamaDevice[]> EnumerateDevices(LlamaBackendOptions options, CancellationToken token,
        Func<ProcessStartInfo, Process?>? start = null, TimeSpan? timeoutAfter = null)
    {
        bool isCuda = LlamaRuntimeContracts.HasCudaBackend(options);
        var limit = timeoutAfter ?? (isCuda ? CudaDeviceInventoryTimeout : DefaultDeviceInventoryTimeout);
        long memoryBudget = isCuda ? CudaDeviceInventoryMemoryBudgetBytes : DeviceInventoryMemoryBudgetBytes;
        int cpuPercent = isCuda ? CudaDeviceInventoryCpuPercent : DeviceInventoryCpuPercent;
        // Owned Scout worker: Scout.exe in worker mode, job-limited and killed in
        // finally; it never outlives this call, so its directory cannot block updates.
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Scout.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add("--native-embedding-worker");
        using var process = (start ?? Process.Start)(info) ?? throw new IOException("No se pudo iniciar el inventario nativo.");
        using var job = new ProcessResourceJob(memoryBudget, cpuPercent); job.Assign(process); var drain = Drain(process.StandardError);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(limit);
        try
        {
            var verified = await LlamaRuntimeContracts.VerifyArtifacts(NativeWorkerProtocol.LoadedFiles("devices", options), timeout.Token).ConfigureAwait(false);
            await NativeWorkerProtocol.Write(process.StandardInput.BaseStream, new NativeWorkerRequest(1, "devices", options, Verified: verified), timeout.Token).ConfigureAwait(false);
            var response = await NativeWorkerProtocol.Read<NativeWorkerResponse>(process.StandardOutput.BaseStream, timeout.Token).ConfigureAwait(false); Validate(response);
            return response.Devices ?? throw new InvalidDataException("Inventario nativo vacío.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException($"El inventario de dispositivos del motor nativo no respondió en {limit.TotalSeconds:0.#} s.");
        }
        finally { if (!process.HasExited) process.Kill(true); await drain.ConfigureAwait(false); }
    }
    public async Task StartAsync(CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { await Ensure(token).ConfigureAwait(false); } finally { gate.Release(); }
    }
    /// <summary>How long a start took, and whether somebody was waiting for it. Whoever measures listens here.</summary>
    internal static Action<TimeSpan, bool>? Started;
    async Task Ensure(CancellationToken token, bool interactiveQuery = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this); if (process is { HasExited: false }) return;
        Stop(); var watch = Stopwatch.StartNew();
        // Owned Scout worker: it loads native runtimes beside Scout.exe and is
        // stopped with this backend, so the installation directory is intended.
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Scout.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = AppContext.BaseDirectory };
        info.ArgumentList.Add("--native-embedding-worker");
        process = start(info) ?? throw new IOException("No se pudo iniciar el worker nativo.");
        try
        {
            int initialCpu = interactiveQuery ? 100 : ResolveTargetCpuPercent();
            job = new ProcessResourceJob(CommitBudgetBytes, initialCpu); job.Assign(process);
            LastSyncedCpuPercent = initialCpu;
            WorkerPriority.Yield(process);
            diagnostics = Drain(process.StandardError);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token); deadline.CancelAfter(options.StartupTimeout);
            // The files are checked here while the worker process boots, so the next start does not read them again.
            var verified = await LlamaRuntimeContracts.VerifyArtifacts(NativeWorkerProtocol.LoadedFiles("initialize", options), deadline.Token).ConfigureAwait(false);
            await NativeWorkerProtocol.Write(process.StandardInput.BaseStream, new NativeWorkerRequest(1, "initialize", options, Verified: verified), deadline.Token).ConfigureAwait(false);
            var response = await NativeWorkerProtocol.Read<NativeWorkerResponse>(process.StandardOutput.BaseStream, deadline.Token).ConfigureAwait(false);
            Validate(response); startup = watch.Elapsed;
            Started?.Invoke(startup, interactiveQuery);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && !lifetime.IsCancellationRequested)
        {
            Stop();
            throw new TimeoutException($"El motor nativo no terminó de arrancar en {options.StartupTimeout.TotalSeconds:0.#} s.");
        }
        catch { Stop(); throw; }
    }
    public Task<EmbeddingBatch> EmbedAsync(IReadOnlyList<string> inputs, EmbeddingInputKind kind, CancellationToken token)
    {
        if (inputs is null || inputs.Count is < 1 or > MaxBatchSize || inputs.Any(t => t is null || t.Length > MaximumTextCharacters)) throw new ArgumentException("Lote de textos inválido.");
        var prepared = inputs.Select(t => EmbeddingText.Prepare(t, kind)).ToArray();
        bool interactiveQuery = kind is EmbeddingInputKind.SearchQuery or EmbeddingInputKind.CodeQuery or EmbeddingInputKind.MultimodalQuery;
        return RequestBinary((stream, ct) => NativeWorkerProtocol.WriteTextRequestAsync(stream, prepared, ct), Profile.Id, prepared.Length, token, interactiveQuery);
    }
    public Task<EmbeddingBatch> EmbedMediaAsync(byte[] bytes, NativeMediaKind kind, CancellationToken token)
    {
        if (!HasProjector || bytes is null || bytes.Length is < 12 or > 16 * 1024 * 1024 || kind is not (NativeMediaKind.Image or NativeMediaKind.Audio)) throw new ArgumentException("Derivado multimedia inválido.");
        string profile = LlamaRuntimeContracts.MediaProfileId(Profile.Id, options.Projector!.Sha256);
        return RequestBinary((stream, ct) => NativeWorkerProtocol.WriteMediaRequestAsync(stream, bytes, ct), profile, 1, token);
    }
    int ResolveTargetCpuPercent()
    {
        int defaultPercent = options.Threads <= EconomyThreadThreshold ? EconomyWorkerCpuPercent : NormalWorkerCpuPercent;
        int target = cpuPercentProvider?.Invoke() ?? defaultPercent;
        if (options.Threads <= EconomyThreadThreshold)
        {
            target = Math.Min(target, EconomyWorkerCpuPercent);
        }
        return Math.Clamp(target, 1, 100);
    }
    void SyncJobCpuPercent(bool interactiveQuery = false)
    {
        if (job is null) return;
        int target = interactiveQuery ? 100 : ResolveTargetCpuPercent();
        if (target != job.CurrentCpuPercent)
        {
            job.SetCpuPercent(target);
        }
        LastSyncedCpuPercent = target;
    }
    async Task<EmbeddingBatch> RequestBinary(Func<Stream, CancellationToken, Task> writeRequest, string profile, int count, CancellationToken token, bool interactiveQuery = false)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        bool drained = false;
        try
        {
            await Ensure(token, interactiveQuery).ConfigureAwait(false); token.ThrowIfCancellationRequested();
            SyncJobCpuPercent(interactiveQuery);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); deadline.CancelAfter(options.RequestTimeout);
            var watch = Stopwatch.StartNew();
            // Once written, caller cancellation cannot abandon a frame and corrupt the next reply.
            await writeRequest(process!.StandardInput.BaseStream, deadline.Token).ConfigureAwait(false);
            var frame = await NativeWorkerProtocol.ReadFrameAsync(process.StandardOutput.BaseStream, deadline.Token).ConfigureAwait(false);
            drained = true;
            var (vectors, maxSubBatchSize) = NativeWorkerProtocol.ReadVectorsResponse(frame, count);
            LastBatchSize = maxSubBatchSize;
            token.ThrowIfCancellationRequested();
            return new(profile, vectors, new(startup, watch.Elapsed, count, options.NativeDimension, null));
        }
        catch (OperationCanceledException) when (drained && token.IsCancellationRequested && !lifetime.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && !lifetime.IsCancellationRequested)
        {
            Stop();
            throw new TimeoutException($"El motor nativo no respondió a la petición en {options.RequestTimeout.TotalSeconds:0.#} s.");
        }
        catch { Stop(); throw; }
        finally
        {
            if (interactiveQuery && job is not null)
            {
                try { SyncJobCpuPercent(interactiveQuery: false); } catch { }
            }
            gate.Release();
        }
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

/// <summary>Puts a worker behind the windows of the person, for the processor and for the graphics card. It takes the same
/// share when nobody else wants it; with a frame waiting to be drawn, the frame goes first.</summary>
internal static class WorkerPriority
{
    const int BelowNormal = 1, Normal = 2; // D3DKMT_SCHEDULINGPRIORITYCLASS

    [DllImport("gdi32.dll", ExactSpelling = true)] static extern int D3DKMTSetProcessSchedulingPriorityClass(IntPtr process, int priority);

    /// <summary>Best effort: without it the worker answers just the same.</summary>
    internal static void Yield(Process process) => Set(process, ProcessPriorityClass.BelowNormal, BelowNormal);

    /// <summary>While somebody waits for its answer, like any other program.</summary>
    internal static void Attend(Process process) => Set(process, ProcessPriorityClass.Normal, Normal);

    static void Set(Process process, ProcessPriorityClass processor, int graphics)
    {
        try
        {
            process.PriorityClass = processor;
            _ = D3DKMTSetProcessSchedulingPriorityClass(process.Handle, graphics);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException or EntryPointNotFoundException) { }
    }
}

internal static class NativeWorkerProtocol
{
    const int MaximumFrame = 24 * 1024 * 1024;
    const int EmbeddingDimension = 256;
    const int MaximumTextCharacters = 16000;
    const int MaximumTextUtf8Bytes = MaximumTextCharacters * 4;
    const int MaximumMediaBytes = 16 * 1024 * 1024;
    const byte JsonFrameTag = (byte)'{';
    const byte BinaryRequestTag = 0x02;
    const byte BinaryResponseTag = 0x03;
    const byte BinaryOpText = 1;
    const byte BinaryOpMedia = 2;
    const byte BinaryStatusOk = 0;
    const byte BinaryStatusError = 1;

    internal static async Task Write<T>(Stream stream, T value, CancellationToken token)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value); if (bytes.Length > MaximumFrame) throw new InvalidDataException("Mensaje IPC demasiado grande.");
        byte[] header = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        await stream.WriteAsync(header, token).ConfigureAwait(false); await stream.WriteAsync(bytes, token).ConfigureAwait(false); await stream.FlushAsync(token).ConfigureAwait(false);
    }
    internal static async Task<byte[]> ReadFrameAsync(Stream stream, CancellationToken token)
    {
        byte[] header = new byte[4]; await stream.ReadExactlyAsync(header, token).ConfigureAwait(false); int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 1 or > MaximumFrame) throw new InvalidDataException("Longitud IPC inválida.");
        byte[] bytes = new byte[length]; await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return bytes;
    }
    internal static async Task<T> Read<T>(Stream stream, CancellationToken token)
    {
        byte[] bytes = await ReadFrameAsync(stream, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(bytes, new JsonSerializerOptions { MaxDepth = 32 }) ?? throw new InvalidDataException("Mensaje IPC vacío.");
    }
    internal static async Task WriteTextRequestAsync(Stream stream, IReadOnlyList<string> texts, CancellationToken token)
    {
        if (texts is null || texts.Count is < 1 or > NativeWorkerBackend.MaxBatchSize) throw new ArgumentException("Lote de textos inválido.");
        long payloadSizeLong = 2 + 4;
        for (int i = 0; i < texts.Count; i++)
        {
            string text = texts[i] ?? throw new ArgumentException("Texto nulo en lote.");
            if (text.Length > MaximumTextCharacters) throw new ArgumentException("Texto excede el límite.");
            payloadSizeLong += 4 + Encoding.UTF8.GetByteCount(text);
        }
        if (payloadSizeLong > MaximumFrame) throw new InvalidDataException("Mensaje IPC demasiado grande.");
        int payloadSize = (int)payloadSizeLong;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(4 + payloadSize);
        try
        {
            Span<byte> span = buffer.AsSpan(0, 4 + payloadSize);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(0, 4), payloadSize);
            span[4] = BinaryRequestTag;
            span[5] = BinaryOpText;
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(6, 4), texts.Count);
            int offset = 10;
            for (int i = 0; i < texts.Count; i++)
            {
                int written = Encoding.UTF8.GetBytes(texts[i], span.Slice(offset + 4));
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(offset, 4), written);
                offset += 4 + written;
            }
            await stream.WriteAsync(buffer.AsMemory(0, 4 + payloadSize), token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
    internal static async Task WriteMediaRequestAsync(Stream stream, byte[] media, CancellationToken token)
    {
        if (media is null || media.Length is < 12 or > MaximumMediaBytes) throw new ArgumentException("Derivado multimedia inválido.");
        int payloadSize = 6 + media.Length;
        if (payloadSize > MaximumFrame) throw new InvalidDataException("Mensaje IPC demasiado grande.");
        byte[] header = new byte[10];
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0, 4), payloadSize);
        header[4] = BinaryRequestTag;
        header[5] = BinaryOpMedia;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(6, 4), media.Length);
        await stream.WriteAsync(header, token).ConfigureAwait(false);
        await stream.WriteAsync(media, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }
    internal static (byte Op, string[]? Texts, byte[]? Media) ReadBinaryRequest(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 6 || frame[0] != BinaryRequestTag) throw new InvalidDataException("Cabecera binaria IPC inválida.");
        byte op = frame[1];
        if (op == BinaryOpText)
        {
            int count = BinaryPrimitives.ReadInt32LittleEndian(frame.Slice(2, 4));
            if (count is < 1 or > NativeWorkerBackend.MaxBatchSize) throw new InvalidDataException("Cantidad de textos IPC inválida.");
            var texts = new string[count];
            int offset = 6;
            for (int i = 0; i < count; i++)
            {
                if (offset + 4 > frame.Length) throw new InvalidDataException("Marco de texto IPC truncado.");
                int byteLength = BinaryPrimitives.ReadInt32LittleEndian(frame.Slice(offset, 4));
                offset += 4;
                if (byteLength < 0 || byteLength > MaximumTextUtf8Bytes || offset + byteLength > frame.Length) throw new InvalidDataException("Longitud de texto IPC inválida.");
                string text = Encoding.UTF8.GetString(frame.Slice(offset, byteLength));
                if (text.Length > MaximumTextCharacters) throw new InvalidDataException("Texto IPC excede caracteres permitidos.");
                texts[i] = text;
                offset += byteLength;
            }
            if (offset != frame.Length) throw new InvalidDataException("Marco de texto IPC con bytes sobrantes.");
            return (op, texts, null);
        }
        if (op == BinaryOpMedia)
        {
            int mediaLength = BinaryPrimitives.ReadInt32LittleEndian(frame.Slice(2, 4));
            if (mediaLength is < 12 or > MaximumMediaBytes || 6 + mediaLength != frame.Length) throw new InvalidDataException("Longitud multimedia IPC inválida.");
            return (op, null, frame.Slice(6, mediaLength).ToArray());
        }
        throw new InvalidDataException("Operación binaria IPC inválida.");
    }
    internal static async Task WriteBinaryVectorsResponseAsync(Stream stream, float[][] vectors, int maxSubBatchSize, CancellationToken token)
    {
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Se requiere arquitectura little-endian.");
        if (vectors is null || vectors.Length is < 1 or > NativeWorkerBackend.MaxBatchSize) throw new InvalidDataException("Respuesta de vectores vacía.");
        if (maxSubBatchSize < 1 || maxSubBatchSize > vectors.Length) throw new InvalidDataException("Tamaño de sublote inválido.");
        int vectorBytes = EmbeddingDimension * sizeof(float);
        int payloadSize = 14 + checked(vectors.Length * vectorBytes);
        if (payloadSize > MaximumFrame) throw new InvalidDataException("Respuesta IPC demasiado grande.");
        byte[] buffer = ArrayPool<byte>.Shared.Rent(4 + payloadSize);
        try
        {
            Span<byte> span = buffer.AsSpan(0, 4 + payloadSize);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(0, 4), payloadSize);
            span[4] = BinaryResponseTag;
            span[5] = BinaryStatusOk;
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(6, 4), vectors.Length);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(10, 4), EmbeddingDimension);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(14, 4), maxSubBatchSize);
            int offset = 18;
            for (int i = 0; i < vectors.Length; i++)
            {
                float[] vector = vectors[i];
                if (vector is null || vector.Length != EmbeddingDimension || vector.Any(v => !float.IsFinite(v))) throw new InvalidDataException("Vector nativo inválido.");
                MemoryMarshal.AsBytes(vector.AsSpan()).CopyTo(span.Slice(offset, vectorBytes));
                offset += vectorBytes;
            }
            await stream.WriteAsync(buffer.AsMemory(0, 4 + payloadSize), token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
    internal static async Task WriteBinaryErrorResponseAsync(Stream stream, string errorType, CancellationToken token)
    {
        byte[] errorBytes = Encoding.UTF8.GetBytes(errorType);
        int payloadSize = 6 + errorBytes.Length;
        if (payloadSize > MaximumFrame) throw new InvalidDataException("Error IPC demasiado grande.");
        byte[] buffer = new byte[4 + payloadSize];
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0, 4), payloadSize);
        buffer[4] = BinaryResponseTag;
        buffer[5] = BinaryStatusError;
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(6, 4), errorBytes.Length);
        errorBytes.CopyTo(buffer.AsSpan(10));
        await stream.WriteAsync(buffer, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }
    internal static (float[][] Vectors, int MaxSubBatchSize) ReadVectorsResponse(ReadOnlySpan<byte> frame, int expectedCount)
    {
        if (frame.Length == 0) throw new InvalidDataException("Mensaje IPC vacío.");
        if (frame[0] == JsonFrameTag)
        {
            var json = JsonSerializer.Deserialize<NativeWorkerResponse>(frame, new JsonSerializerOptions { MaxDepth = 32 }) ?? throw new InvalidDataException("Mensaje IPC vacío.");
            if (json.Version != 1) throw new InvalidDataException("Versión IPC incompatible.");
            if (json.Error is not null) throw new InvalidOperationException("Worker nativo: " + json.Error);
            if (json.Vectors is null || json.Vectors.Length != expectedCount || json.Vectors.Any(v => v is null || v.Length != EmbeddingDimension || v.Any(n => !float.IsFinite(n))))
                throw new InvalidDataException("Respuesta nativa inválida.");
            return (json.Vectors, 1);
        }
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Se requiere arquitectura little-endian.");
        if (frame.Length < 6 || frame[0] != BinaryResponseTag) throw new InvalidDataException("Respuesta binaria IPC inválida.");
        byte status = frame[1];
        if (status == BinaryStatusError)
        {
            int errLen = BinaryPrimitives.ReadInt32LittleEndian(frame.Slice(2, 4));
            if (errLen < 0 || 6 + errLen != frame.Length) throw new InvalidDataException("Marco de error IPC inválido.");
            string err = Encoding.UTF8.GetString(frame.Slice(6, errLen));
            throw new InvalidOperationException("Worker nativo: " + err);
        }
        if (status != BinaryStatusOk || frame.Length < 14) throw new InvalidDataException("Estado binario IPC inválido.");
        int count = BinaryPrimitives.ReadInt32LittleEndian(frame.Slice(2, 4));
        int dimension = BinaryPrimitives.ReadInt32LittleEndian(frame.Slice(6, 4));
        int maxSubBatchSize = BinaryPrimitives.ReadInt32LittleEndian(frame.Slice(10, 4));
        if (count != expectedCount || dimension != EmbeddingDimension || maxSubBatchSize < 1 || maxSubBatchSize > count)
            throw new InvalidDataException("Respuesta nativa inválida.");
        int vectorBytes = checked(dimension * sizeof(float));
        if (14 + checked(count * vectorBytes) != frame.Length) throw new InvalidDataException("Longitud de vectores IPC inválida.");
        var vectors = new float[count][];
        int offset = 14;
        for (int i = 0; i < count; i++)
        {
            var vector = new float[dimension];
            MemoryMarshal.Cast<byte, float>(frame.Slice(offset, vectorBytes)).CopyTo(vector);
            if (vector.Any(n => !float.IsFinite(n))) throw new InvalidDataException("Respuesta nativa inválida.");
            vectors[i] = vector;
            offset += vectorBytes;
        }
        return (vectors, maxSubBatchSize);
    }
    internal static int? TryRun(string[] args)
    {
        if (!args.Contains("--native-embedding-worker")) return null;
        try { return Task.Run(Run).GetAwaiter().GetResult(); } catch (Exception error) { Console.Error.WriteLine(error.GetType().Name + ": " + error.Message); return 3; }
    }
    /// <summary>The libraries, and for a model start the weights, that the worker loads.</summary>
    internal static IEnumerable<LlamaArtifact> LoadedFiles(string operation, LlamaBackendOptions options) =>
        (operation == "devices" ? Array.Empty<LlamaArtifact>() : new[] { options.Model }).Concat(options.RuntimeDependencies).Concat(options.Projector is null ? Array.Empty<LlamaArtifact>() : [options.Projector]);
    static async Task<int> Run()
    {
        using var input = Console.OpenStandardInput(); using var output = Console.OpenStandardOutput();
        var init = await Read<NativeWorkerRequest>(input, CancellationToken.None);
        if (init.Version != 1 || init.Operation is not ("initialize" or "devices") || init.Options is null) return 2;
        var options = init.Options;
        // Immediately before loading: any file that is no longer the one Scout checked is read and checked again here.
        await LlamaRuntimeContracts.VerifyArtifacts(LoadedFiles(init.Operation, options), CancellationToken.None, init.Verified);
        if (init.Operation == "devices")
        {
            await Write(output, new NativeWorkerResponse(1, Devices: NativeLlamaApi.Devices(Path.GetDirectoryName(options.Server.Path)!)), CancellationToken.None); return 0;
        }
        using var native = new NativeLlamaApi(options); await Write(output, new NativeWorkerResponse(1), CancellationToken.None);
        while (true)
        {
            byte[] frame;
            try { frame = await ReadFrameAsync(input, CancellationToken.None); } catch (EndOfStreamException) { return 0; }
            if (frame[0] == BinaryRequestTag)
            {
                try
                {
                    var (op, texts, media) = ReadBinaryRequest(frame);
                    float[][] vectors;
                    int maxSubBatchSize;
                    if (op == BinaryOpText)
                    {
                        vectors = native.EmbedBatch(texts!, out maxSubBatchSize);
                    }
                    else
                    {
                        vectors = [native.EmbedMedia(media!)];
                        maxSubBatchSize = 1;
                    }
                    await WriteBinaryVectorsResponseAsync(output, vectors, maxSubBatchSize, CancellationToken.None);
                }
                catch (Exception error)
                {
                    await WriteBinaryErrorResponseAsync(output, error.GetType().Name, CancellationToken.None);
                }
            }
            else if (frame[0] == JsonFrameTag)
            {
                try
                {
                    var request = JsonSerializer.Deserialize<NativeWorkerRequest>(frame, new JsonSerializerOptions { MaxDepth = 32 }) ?? throw new InvalidDataException("Mensaje IPC vacío.");
                    if (request.Version != 1) throw new InvalidDataException("Versión IPC incompatible.");
                    float[][] vectors = request.Operation switch
                    {
                        "text" when request.Texts is { Length: >= 1 and <= NativeWorkerBackend.MaxBatchSize } texts && texts.All(t => t is not null && t.Length <= MaximumTextCharacters) => native.EmbedBatch(texts),
                        "media" when request.Media is { Length: >= 12 and <= MaximumMediaBytes } bytes => [native.EmbedMedia(bytes)],
                        _ => throw new InvalidDataException("Operación IPC inválida.")
                    };
                    await Write(output, new NativeWorkerResponse(1, vectors), CancellationToken.None);
                }
                catch (Exception error) { await Write(output, new NativeWorkerResponse(1, Error: error.GetType().Name), CancellationToken.None); }
            }
            else
            {
                await WriteBinaryErrorResponseAsync(output, nameof(InvalidDataException), CancellationToken.None);
            }
        }
    }
}
