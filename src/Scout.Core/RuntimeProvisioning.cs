using System.Formats.Tar;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace Scout.Core;

public enum RuntimeProvisionState
{
    NotNeeded = 0,
    Pending = 1,
    Downloading = 2,
    Installing = 3,
    Ready = 4,
    Failed = 5
}

public sealed record RuntimeArchiveSpec(
    string Id,
    string File,
    string Url,
    string Sha256,
    long Bytes,
    string License);

public sealed record RuntimeProvisionSnapshot(
    RuntimeProvisionState State,
    long BytesDone,
    long BytesTotal,
    string? ErrorMessage)
{
    public bool IsActive => State is RuntimeProvisionState.Downloading or RuntimeProvisionState.Installing;
}

/// <summary>Reproducible, SHA-256 pinned provisioning for optional native runtimes (NVIDIA CUDA
/// backend for llama.cpp and PDFium in-memory renderer). Reuses <see cref="ModelStore"/> for
/// HTTP Range resume and streaming SHA-256 verification before atomic staging.</summary>
public sealed class RuntimeProvisioner
{
    const int MaxArchiveEntries = 2048;
    const long MaxUnpackedCudaBytes = 2L * 1024 * 1024 * 1024;
    const long MaxUnpackedPdfiumBytes = 64L * 1024 * 1024;

    public static readonly RuntimeArchiveSpec DefaultCudaServerArchive = new(
        "runtime-llama-cuda-12.4",
        "llama-b11671-bin-win-cuda-12.4-x64.zip",
        "https://github.com/ggml-org/llama.cpp/releases/download/b11671/llama-b11671-bin-win-cuda-12.4-x64.zip",
        "8a8d32e22524e50db07e31f7aed9cd0e125eee96831b3850157b41de4e0887c5",
        266594165L,
        "MIT");

    public static readonly RuntimeArchiveSpec DefaultCudaToolkitArchive = new(
        "runtime-cudart-12.4",
        "cudart-llama-bin-win-cuda-12.4-x64.zip",
        "https://github.com/ggml-org/llama.cpp/releases/download/b11671/cudart-llama-bin-win-cuda-12.4-x64.zip",
        "8c79a9b226de4b3cacfd1f83d24f962d0773be79f1e7b75c6af4ded7e32ae1d6",
        391443627L,
        "NVIDIA CUDA EULA / llama.cpp MIT");

    public static readonly RuntimeArchiveSpec DefaultPdfiumArchive = new(
        "runtime-pdfium-win-x64",
        "pdfium-win-x64.tgz",
        "https://github.com/bblanchon/pdfium-binaries/releases/download/chromium/8193/pdfium-win-x64.tgz",
        "7af887b8d1644395b5b2f536c67e58c8901e6cd5d3ae78b6d1aa94e6cb92017f",
        4052362L,
        "BSD-3-Clause / Apache-2.0");

    readonly RuntimeArchiveSpec cudaServerArchive;
    readonly RuntimeArchiveSpec cudaToolkitArchive;
    readonly RuntimeArchiveSpec pdfiumArchive;
    readonly object gate = new();
    readonly TimeSpan retryCooldown;
    readonly Func<DateTimeOffset> clock;

    Task? cudaTask;
    Task? pdfiumTask;
    DateTimeOffset lastCudaFailure = DateTimeOffset.MinValue;
    DateTimeOffset lastPdfiumFailure = DateTimeOffset.MinValue;
    RuntimeProvisionSnapshot cudaStatus = new(RuntimeProvisionState.NotNeeded, 0, 0, null);
    RuntimeProvisionSnapshot pdfiumStatus = new(RuntimeProvisionState.NotNeeded, 0, 0, null);

    public string RuntimesDirectory { get; }
    public string CudaDirectory => Path.Combine(RuntimesDirectory, RuntimePackageNames.CudaDirectory);
    public string PdfiumDirectory => Path.Combine(RuntimesDirectory, "pdfium");

    public RuntimeProvisioner(
        string runtimesDirectory,
        RuntimeArchiveSpec? cudaServerArchive = null,
        RuntimeArchiveSpec? cudaToolkitArchive = null,
        RuntimeArchiveSpec? pdfiumArchive = null,
        TimeSpan? retryCooldown = null,
        Func<DateTimeOffset>? clock = null)
    {
        if (string.IsNullOrWhiteSpace(runtimesDirectory) || !Path.IsPathFullyQualified(runtimesDirectory))
        {
            throw new ArgumentException("Se requiere ruta absoluta de runtimes.", nameof(runtimesDirectory));
        }

        RuntimesDirectory = Path.GetFullPath(runtimesDirectory);
        this.cudaServerArchive = cudaServerArchive ?? DefaultCudaServerArchive;
        this.cudaToolkitArchive = cudaToolkitArchive ?? DefaultCudaToolkitArchive;
        this.pdfiumArchive = pdfiumArchive ?? DefaultPdfiumArchive;
        this.retryCooldown = retryCooldown ?? TimeSpan.FromMinutes(10);
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public RuntimeProvisionSnapshot CudaStatus
    {
        get { lock (gate) return IsCudaInstalled() ? new(RuntimeProvisionState.Ready, CudaTotalBytes, CudaTotalBytes, null) : cudaStatus; }
    }

    public RuntimeProvisionSnapshot PdfiumStatus
    {
        get { lock (gate) return IsPdfiumInstalled() ? new(RuntimeProvisionState.Ready, pdfiumArchive.Bytes, pdfiumArchive.Bytes, null) : pdfiumStatus; }
    }

    public long CudaTotalBytes => cudaServerArchive.Bytes + cudaToolkitArchive.Bytes;

    public bool IsCudaInstalled()
    {
        string dir = CudaDirectory;
        return !IsReparse(dir)
            && File.Exists(Path.Combine(dir, RuntimePackageNames.CudaManifestFile))
            && File.Exists(Path.Combine(dir, "llama-server.exe"))
            && File.Exists(Path.Combine(dir, RuntimePackageNames.CudaBackendDll));
    }

    public bool IsPdfiumInstalled()
    {
        string dir = PdfiumDirectory;
        return !IsReparse(dir)
            && File.Exists(Path.Combine(dir, RuntimePackageNames.PdfiumManifestFile))
            && File.Exists(Path.Combine(dir, RuntimePackageNames.PdfiumDll));
    }

    public async Task<bool> EnsureCudaAsync(HttpClient client, IProgress<RuntimeProvisionSnapshot>? progress = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (IsCudaInstalled())
        {
            UpdateCudaStatus(new(RuntimeProvisionState.Ready, CudaTotalBytes, CudaTotalBytes, null), progress);
            return true;
        }

        string downloadDir = Path.Combine(RuntimesDirectory, ".downloads");
        var store = new ModelStore(downloadDir);
        var serverModel = ToCatalogModel(cudaServerArchive);
        var toolkitModel = ToCatalogModel(cudaToolkitArchive);

        long total = CudaTotalBytes;
        UpdateCudaStatus(new(RuntimeProvisionState.Downloading, store.PartialBytes(toolkitModel) + store.PartialBytes(serverModel), total, null), progress);

        try
        {
            if (!store.Installed(toolkitModel))
            {
                var p1 = new Progress<(long Done, long Total)>(x =>
                    UpdateCudaStatus(new(RuntimeProvisionState.Downloading, x.Done, total, null), progress));
                await store.DownloadAsync(toolkitModel, client, p1, token).ConfigureAwait(false);
            }

            if (!store.Installed(serverModel))
            {
                long offset = cudaToolkitArchive.Bytes;
                var p2 = new Progress<(long Done, long Total)>(x =>
                    UpdateCudaStatus(new(RuntimeProvisionState.Downloading, offset + x.Done, total, null), progress));
                await store.DownloadAsync(serverModel, client, p2, token).ConfigureAwait(false);
            }

            UpdateCudaStatus(new(RuntimeProvisionState.Installing, total, total, null), progress);
            await Task.Run(() => InstallCudaFromArchives(
                store.PathOf(serverModel),
                store.PathOf(toolkitModel),
                CudaDirectory,
                token), token).ConfigureAwait(false);

            store.Remove(serverModel);
            store.Remove(toolkitModel);
            UpdateCudaStatus(new(RuntimeProvisionState.Ready, total, total, null), progress);
            return true;
        }
        catch (OperationCanceledException)
        {
            UpdateCudaStatus(new(RuntimeProvisionState.Pending, 0, total, null), progress);
            throw;
        }
        catch (Exception ex)
        {
            lock (gate) lastCudaFailure = clock();
            UpdateCudaStatus(new(RuntimeProvisionState.Failed, 0, total, ex.Message), progress);
            throw;
        }
    }

    public async Task<bool> EnsurePdfiumAsync(HttpClient client, IProgress<RuntimeProvisionSnapshot>? progress = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (IsPdfiumInstalled())
        {
            UpdatePdfiumStatus(new(RuntimeProvisionState.Ready, pdfiumArchive.Bytes, pdfiumArchive.Bytes, null), progress);
            return true;
        }

        string downloadDir = Path.Combine(RuntimesDirectory, ".downloads");
        var store = new ModelStore(downloadDir);
        var model = ToCatalogModel(pdfiumArchive);
        long total = pdfiumArchive.Bytes;
        UpdatePdfiumStatus(new(RuntimeProvisionState.Downloading, store.PartialBytes(model), total, null), progress);

        try
        {
            if (!store.Installed(model))
            {
                var p = new Progress<(long Done, long Total)>(x =>
                    UpdatePdfiumStatus(new(RuntimeProvisionState.Downloading, x.Done, total, null), progress));
                await store.DownloadAsync(model, client, p, token).ConfigureAwait(false);
            }

            UpdatePdfiumStatus(new(RuntimeProvisionState.Installing, total, total, null), progress);
            await Task.Run(() => InstallPdfiumFromArchive(store.PathOf(model), PdfiumDirectory, token), token).ConfigureAwait(false);
            store.Remove(model);
            UpdatePdfiumStatus(new(RuntimeProvisionState.Ready, total, total, null), progress);
            return true;
        }
        catch (OperationCanceledException)
        {
            UpdatePdfiumStatus(new(RuntimeProvisionState.Pending, 0, total, null), progress);
            throw;
        }
        catch (Exception ex)
        {
            lock (gate) lastPdfiumFailure = clock();
            UpdatePdfiumStatus(new(RuntimeProvisionState.Failed, 0, total, ex.Message), progress);
            throw;
        }
    }

    public bool TryStartCudaBackground(HttpClient client, Action<bool>? onCompleted = null, Action<Exception>? onError = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        lock (gate)
        {
            if (IsCudaInstalled()) return false;
            if (cudaTask is { IsCompleted: false }) return false;
            if (lastCudaFailure != DateTimeOffset.MinValue && clock() - lastCudaFailure < retryCooldown) return false;

            cudaTask = Task.Run(async () =>
            {
                try
                {
                    bool installed = await EnsureCudaAsync(client, null, token).ConfigureAwait(false);
                    onCompleted?.Invoke(installed);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { onError?.Invoke(ex); }
            }, token);
            return true;
        }
    }

    public bool TryStartPdfiumBackground(HttpClient client, Action<bool>? onCompleted = null, Action<Exception>? onError = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        lock (gate)
        {
            if (IsPdfiumInstalled()) return false;
            if (pdfiumTask is { IsCompleted: false }) return false;
            if (lastPdfiumFailure != DateTimeOffset.MinValue && clock() - lastPdfiumFailure < retryCooldown) return false;

            pdfiumTask = Task.Run(async () =>
            {
                try
                {
                    bool installed = await EnsurePdfiumAsync(client, null, token).ConfigureAwait(false);
                    onCompleted?.Invoke(installed);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { onError?.Invoke(ex); }
            }, token);
            return true;
        }
    }

    public static void InstallCudaFromArchives(string serverZipPath, string toolkitZipPath, string targetDirectory, CancellationToken token = default)
    {
        if (!Path.IsPathFullyQualified(serverZipPath) || !Path.IsPathFullyQualified(toolkitZipPath) || !Path.IsPathFullyQualified(targetDirectory))
        {
            throw new ArgumentException("Las rutas CUDA deben ser absolutas.");
        }

        string fullTarget = Path.GetFullPath(targetDirectory);
        string parent = Path.GetDirectoryName(fullTarget)!;
        Directory.CreateDirectory(parent);
        string staging = Path.Combine(parent, ".cuda-stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var binaries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            ExtractFlatLlamaBinaries(toolkitZipPath, staging, binaries, token);
            ExtractFlatLlamaBinaries(serverZipPath, staging, binaries, token);

            if (!binaries.TryGetValue("llama-server.exe", out string? serverSha))
            {
                throw new InvalidDataException("El paquete CUDA no contiene llama-server.exe.");
            }
            if (!binaries.ContainsKey(RuntimePackageNames.CudaBackendDll))
            {
                throw new InvalidDataException("El paquete CUDA no contiene ggml-cuda.dll.");
            }

            var dlls = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, sha) in binaries)
            {
                if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    dlls[name] = sha;
                }
            }

            var manifest = new RuntimeManifestContract(1, "llama-server.exe", serverSha, dlls);
            byte[] encoded = JsonSerializer.SerializeToUtf8Bytes(manifest, new JsonSerializerOptions { WriteIndented = true });
            if (encoded.Length > 65536)
            {
                throw new InvalidDataException("El manifiesto CUDA excede el límite seguro.");
            }
            File.WriteAllBytes(Path.Combine(staging, RuntimePackageNames.CudaManifestFile), encoded);

            PromoteDirectory(staging, fullTarget);
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    public static void InstallPdfiumFromArchive(string archivePath, string targetDirectory, CancellationToken token = default)
    {
        if (!Path.IsPathFullyQualified(archivePath) || !Path.IsPathFullyQualified(targetDirectory))
        {
            throw new ArgumentException("Las rutas de PDFium deben ser absolutas.");
        }

        string fullTarget = Path.GetFullPath(targetDirectory);
        string parent = Path.GetDirectoryName(fullTarget)!;
        Directory.CreateDirectory(parent);
        string staging = Path.Combine(parent, ".pdfium-stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);

        try
        {
            string? dllSha = null;
            using var file = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var tar = new TarReader(gzip);

            TarEntry? entry;
            int count = 0;
            while ((entry = tar.GetNextEntry()) is not null)
            {
                token.ThrowIfCancellationRequested();
                if (++count > MaxArchiveEntries)
                {
                    throw new InvalidDataException("Archivo PDFium excede el límite de entradas.");
                }
                if (entry.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink)
                {
                    throw new InvalidDataException("Archivo PDFium contiene enlaces simbólicos no permitidos.");
                }
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                {
                    continue;
                }

                string normalized = entry.Name.Replace('\\', '/');
                if (normalized.Contains("..", StringComparison.Ordinal))
                {
                    throw new InvalidDataException("Ruta insegura en archivo PDFium.");
                }

                string fileName = Path.GetFileName(normalized);
                if (!fileName.Equals(RuntimePackageNames.PdfiumDll, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (entry.Length <= 0 || entry.Length > MaxUnpackedPdfiumBytes)
                {
                    throw new InvalidDataException("Tamaño inválido para pdfium.dll.");
                }
                if (dllSha is not null)
                {
                    throw new InvalidDataException("Múltiples copias de pdfium.dll en archivo.");
                }

                string dest = Path.Combine(staging, RuntimePackageNames.PdfiumDll);
                using var input = entry.DataStream ?? throw new InvalidDataException("Entrada sin datos en PDFium.");
                dllSha = CopyAndHashStream(input, dest, MaxUnpackedPdfiumBytes, token);
            }

            if (dllSha is null)
            {
                throw new InvalidDataException("No se encontró pdfium.dll dentro del archivo.");
            }

            byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(new { SchemaVersion = 1, Sha256 = dllSha }, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllBytes(Path.Combine(staging, RuntimePackageNames.PdfiumManifestFile), manifest);
            PromoteDirectory(staging, fullTarget);
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    static void ExtractFlatLlamaBinaries(string zipPath, string staging, Dictionary<string, string> binaries, CancellationToken token)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        if (zip.Entries.Count > MaxArchiveEntries)
        {
            throw new InvalidDataException("Paquete CUDA excede el límite de entradas.");
        }

        long totalUnpacked = 0;
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(entry.Name)) continue; // directory
            if ((entry.ExternalAttributes >> 16 & 0xF000) == 0xA000)
            {
                throw new InvalidDataException("Paquete CUDA contiene enlaces simbólicos.");
            }
            string normalized = entry.FullName.Replace('\\', '/');
            if (normalized.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(normalized))
            {
                throw new InvalidDataException("Ruta insegura en paquete CUDA.");
            }

            string fileName = entry.Name;
            bool keep = fileName.Equals("llama-server.exe", StringComparison.OrdinalIgnoreCase)
                || fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
            if (!keep) continue;

            totalUnpacked += entry.Length;
            if (entry.Length <= 0 || totalUnpacked > MaxUnpackedCudaBytes)
            {
                throw new InvalidDataException("Paquete CUDA excede el límite seguro de tamaño.");
            }

            string dest = Path.Combine(staging, fileName);
            using var source = entry.Open();
            string sha = CopyAndHashStream(source, dest, MaxUnpackedCudaBytes, token);

            if (binaries.TryGetValue(fileName, out string? previousSha) && !previousSha.Equals(sha, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Conflicto de hash para {fileName} entre paquetes CUDA.");
            }
            binaries[fileName] = sha;
        }
    }

    static string CopyAndHashStream(Stream source, string destPath, long maxBytes, CancellationToken token)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var output = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        byte[] buffer = new byte[65536];
        long written = 0;
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            written += read;
            if (written > maxBytes) throw new InvalidDataException("Archivo descomprimido excede el límite.");
            output.Write(buffer, 0, read);
            hasher.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
    }

    static void PromoteDirectory(string staging, string destination)
    {
        string backup = destination + ".old-" + Guid.NewGuid().ToString("N");
        bool hadExisting = Directory.Exists(destination);
        if (hadExisting)
        {
            Directory.Move(destination, backup);
        }
        try
        {
            Directory.Move(staging, destination);
        }
        catch
        {
            if (hadExisting && Directory.Exists(backup) && !Directory.Exists(destination))
            {
                try { Directory.Move(backup, destination); } catch (IOException) { }
            }
            throw;
        }
        if (hadExisting)
        {
            TryDeleteDirectory(backup);
        }
    }

    static void TryDeleteDirectory(string path)
    {
        if (!Directory.Exists(path)) return;
        try { Directory.Delete(path, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static bool IsReparse(string path)
    {
        if (!Directory.Exists(path)) return false;
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; }
    }

    static CatalogModel ToCatalogModel(RuntimeArchiveSpec spec) =>
        new(spec.Id, "runtime", spec.File, spec.File, spec.Url, spec.Sha256, spec.Bytes, ModelHardware.Gpu, 0, false, spec.License);

    void UpdateCudaStatus(RuntimeProvisionSnapshot next, IProgress<RuntimeProvisionSnapshot>? progress)
    {
        lock (gate) cudaStatus = next;
        progress?.Report(next);
    }

    void UpdatePdfiumStatus(RuntimeProvisionSnapshot next, IProgress<RuntimeProvisionSnapshot>? progress)
    {
        lock (gate) pdfiumStatus = next;
        progress?.Report(next);
    }
}
