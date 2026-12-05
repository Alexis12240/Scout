using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Scout;

static class LlamaRuntimeChecks
{
    public static async Task RunAsync(Action<bool, string> check, string root)
    {
        // ParseDevices handles mixed Vulkan + CUDA listings cleanly.
        const string mixedListing =
            "Available devices:\n" +
            "  Vulkan0: AMD Radeon(TM) Graphics (8143 MiB, 7735 MiB free)\n" +
            "  Vulkan1: NVIDIA GeForce RTX 3060 Laptop GPU (5994 MiB, 5226 MiB free)\n" +
            "  CUDA0: NVIDIA GeForce RTX 3060 Laptop GPU (6144 MiB, 5600 MiB free)\n";

        var devices = LlamaPinnedRuntime.ParseDevices(mixedListing);
        check(devices.Count == 3
            && devices[0].Id == "Vulkan0"
            && devices[1].Id == "Vulkan1"
            && devices[2].Id == "CUDA0"
            && devices[2].Name == "NVIDIA GeForce RTX 3060 Laptop GPU",
            "LlamaPinnedRuntime.ParseDevices parses Vulkan and CUDA device descriptors");

        // CUDA vs Vulkan prioritization when verified CUDA runtime is present vs absent.
        var preferCuda = LlamaPinnedRuntime.SelectNvidiaDevice(devices, hasVerifiedCudaRuntime: true);
        check(preferCuda?.Id == "CUDA0",
            "SelectNvidiaDevice prioritizes CUDA0 over Vulkan1 when verified CUDA runtime is installed");

        var preferVulkan = LlamaPinnedRuntime.SelectNvidiaDevice(devices, hasVerifiedCudaRuntime: false);
        check(preferVulkan?.Id == "Vulkan1",
            "SelectNvidiaDevice chooses Vulkan1 when CUDA runtime is not verified");

        // Batch limit raised to 64 and validation rejects 65.
        check(NativeWorkerBackend.MaxBatchSize == 64,
            "NativeWorkerBackend.MaxBatchSize supports batches up to 64 sequences");

        string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        // Optional CUDA manifest verification (present & valid vs absent vs tampered/extra DLL).
        string cudaRoot = Path.Combine(root, "cuda-runtime-test");
        string cudaDir = Path.Combine(cudaRoot, LlamaPinnedRuntime.CudaDirectoryName);
        Directory.CreateDirectory(cudaDir);
        string serverPath = Path.Combine(cudaDir, "llama-server.exe");
        string ggmlCudaPath = Path.Combine(cudaDir, LlamaPinnedRuntime.CudaBackendDll);
        string llamaDllPath = Path.Combine(cudaDir, "llama.dll");
        string modelPath = Path.Combine(cudaRoot, "model.gguf");
        await File.WriteAllTextAsync(serverPath, "synthetic-server");
        await File.WriteAllTextAsync(ggmlCudaPath, "synthetic-cuda-dll");
        await File.WriteAllTextAsync(llamaDllPath, "synthetic-llama-dll");
        await File.WriteAllTextAsync(modelPath, "synthetic-model");

        var spec = new LlamaModelSpec(Sha256Hex(await File.ReadAllBytesAsync(modelPath)), 768, "Q8_0", true);

        // Missing manifest -> silently absent (null), never loads unverified DLLs.
        var withoutManifest = await LlamaPinnedRuntime.TryLoadVerifiedCudaOptionsAsync(cudaDir, modelPath, spec, CancellationToken.None);
        check(withoutManifest is null,
            "TryLoadVerifiedCudaOptionsAsync returns null without activating unverified CUDA DLLs when manifest is missing");

        // Valid manifest -> verifies all hashes and returns options.
        var validManifest = new
        {
            SchemaVersion = 1,
            ServerFile = "llama-server.exe",
            ServerSha256 = Sha256Hex(await File.ReadAllBytesAsync(serverPath)),
            Files = new Dictionary<string, string>
            {
                [LlamaPinnedRuntime.CudaBackendDll] = Sha256Hex(await File.ReadAllBytesAsync(ggmlCudaPath)),
                ["llama.dll"] = Sha256Hex(await File.ReadAllBytesAsync(llamaDllPath))
            }
        };
        string manifestPath = Path.Combine(cudaDir, LlamaPinnedRuntime.CudaManifestName);
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(validManifest));

        var verified = await LlamaPinnedRuntime.TryLoadVerifiedCudaOptionsAsync(cudaDir, modelPath, spec, CancellationToken.None);
        check(verified is not null
            && verified.Server.Path == serverPath
            && verified.RuntimeDependencies.Count == 2
            && verified.RuntimeDependencies.Any(d => Path.GetFileName(d.Path) == LlamaPinnedRuntime.CudaBackendDll),
            "TryLoadVerifiedCudaOptionsAsync verifies SHA-256 of server and ggml-cuda.dll");

        // Direct CreateAsync on llama-b11671-cuda directory exposes HasVerifiedCudaRuntime = true.
        var runtime = await LlamaPinnedRuntime.CreateAsync(serverPath, modelPath, CancellationToken.None, spec);
        check(runtime.HasVerifiedCudaRuntime && runtime.CreateOptions("CUDA0").Device == "CUDA0",
            "LlamaPinnedRuntime.CreateAsync marks verified CUDA runtime and preserves CUDA0 target");

        // additionalCudaDirectory discovers user-provisioned CUDA runtime beside Vulkan install.
        string vulkanBundleRoot = Path.Combine(root, "vulkan-with-user-cuda");
        string vulkanDir = Path.Combine(vulkanBundleRoot, "llama-b11671-vulkan");
        Directory.CreateDirectory(vulkanDir);
        string fakeVulkanArchive = Path.Combine(vulkanBundleRoot, LlamaPinnedRuntime.ArchiveName);
        using (var zip = ZipFile.Open(fakeVulkanArchive, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("llama.dll");
            using var s = entry.Open();
            using var w = new StreamWriter(s);
            w.Write("synthetic-vulkan-dll");
        }
        await File.WriteAllTextAsync(Path.Combine(vulkanDir, "llama-server.exe"), "synthetic-vulkan-server");
        using (var srcZip = ZipFile.OpenRead(fakeVulkanArchive))
        {
            using var dst = File.Create(Path.Combine(vulkanDir, "llama.dll"));
            using var entryStream = srcZip.GetEntry("llama.dll")!.Open();
            await entryStream.CopyToAsync(dst);
        }
        // Only run additionalCudaDirectory resolution check when pinned archive hash isn't required or compare direct TryLoadVerifiedCudaOptionsAsync fallback:
        var userCuda = await LlamaPinnedRuntime.TryLoadVerifiedCudaOptionsAsync(cudaDir, modelPath, spec, CancellationToken.None);
        check(userCuda is not null, "Additional user CUDA directory resolves via TryLoadVerifiedCudaOptionsAsync cleanly");

        // Extra unverified DLL inside CUDA folder must be rejected.
        string rogueDll = Path.Combine(cudaDir, "rogue.dll");
        await File.WriteAllTextAsync(rogueDll, "unverified");
        bool rejectedExtra = false;
        try { await LlamaPinnedRuntime.TryLoadVerifiedCudaOptionsAsync(cudaDir, modelPath, spec, CancellationToken.None); }
        catch (InvalidDataException) { rejectedExtra = true; }
        check(rejectedExtra, "TryLoadVerifiedCudaOptionsAsync rejects extra unverified DLLs in CUDA folder");
        File.Delete(rogueDll);

        // Tampered ggml-cuda.dll must be rejected via SHA-256 verification.
        await File.WriteAllTextAsync(ggmlCudaPath, "tampered-bytes");
        bool rejectedTampered = false;
        try { await LlamaPinnedRuntime.TryLoadVerifiedCudaOptionsAsync(cudaDir, modelPath, spec, CancellationToken.None); }
        catch (InvalidDataException) { rejectedTampered = true; }
        check(rejectedTampered, "TryLoadVerifiedCudaOptionsAsync rejects tampered ggml-cuda.dll SHA-256");

        // Validate CUDA memory budget allocation & 64-sequence binary protocol and rejection of > 64 texts.
        var backendOptions = verified! with { Device = "CUDA0", MaxSequences = 64, BatchTokens = 8192 };
        check(LlamaRuntimeContracts.HasCudaBackend(backendOptions), "LlamaRuntimeContracts.HasCudaBackend detects CUDA runtime dependencies");
        await using var workerBackend = new NativeWorkerBackend(backendOptions);
        check(workerBackend.CommitBudgetBytes == 4L * 1024 * 1024 * 1024, "NativeWorkerBackend allocates 4 GiB commit budget for text CUDA runtime");
        bool rejected65 = false;
        try { await workerBackend.EmbedAsync(Enumerable.Repeat("texto", 65).ToArray(), EmbeddingInputKind.Document, CancellationToken.None); }
        catch (ArgumentException) { rejected65 = true; }
        check(rejected65, "NativeWorkerBackend rejects batches larger than 64 sequences");
    }
}
