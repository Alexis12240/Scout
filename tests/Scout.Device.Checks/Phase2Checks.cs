using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Scout.Core;

static class Phase2Checks
{
    public static void Run(Action<bool, string> check)
    {
        // Idle Boost CPU policy (pure decision table).
        check(ResourceGovernor.DecideWorkerCpuPercent(false, false, false, TimeSpan.FromSeconds(60), SemanticModes.Economy) == 20,
            "Economy mode caps worker CPU at 20% even during sustained AC idle");
        check(ResourceGovernor.DecideWorkerCpuPercent(true, false, false, TimeSpan.FromSeconds(60), SemanticModes.Maximum) == 35,
            "Observed resource pressure caps worker CPU at 35%");
        check(ResourceGovernor.DecideWorkerCpuPercent(false, false, true, TimeSpan.FromSeconds(120), SemanticModes.Maximum) == 50,
            "Battery never exceeds 50% worker CPU even during sustained idle");
        check(ResourceGovernor.DecideWorkerCpuPercent(true, false, true, TimeSpan.FromSeconds(120), SemanticModes.Balanced) == 35,
            "Battery with pressure drops worker CPU to 35%");
        check(ResourceGovernor.DecideWorkerCpuPercent(false, true, false, TimeSpan.Zero, SemanticModes.Maximum) == 50,
            "Active foreground input keeps worker CPU at 50%");
        check(ResourceGovernor.DecideWorkerCpuPercent(false, false, false, TimeSpan.FromSeconds(15), SemanticModes.Balanced) == 50,
            "Balanced mode waits for 30 s sustained AC idle before Idle Boost");
        check(ResourceGovernor.DecideWorkerCpuPercent(false, false, false, TimeSpan.FromSeconds(30), SemanticModes.Balanced) == 85,
            "Balanced mode boosts worker CPU to 85% at 30 s AC idle");
        check(ResourceGovernor.DecideWorkerCpuPercent(false, false, false, TimeSpan.FromSeconds(5), SemanticModes.Maximum) == 50,
            "Maximum mode waits for 10 s sustained AC idle before Idle Boost");
        check(ResourceGovernor.DecideWorkerCpuPercent(false, false, false, TimeSpan.FromSeconds(10), SemanticModes.Maximum) == 90,
            "Maximum mode boosts worker CPU to 90% at 10 s AC idle");

        // NotifyInput drops RecommendedWorkerCpuPercent immediately (< 50 ms).
        var governor = new ResourceGovernor();
        governor.SetPerformanceMode(SemanticModes.Maximum);
        var sw = Stopwatch.StartNew();
        governor.NotifyInput();
        int afterInput = governor.RecommendedWorkerCpuPercent;
        sw.Stop();
        check(afterInput <= 50 && sw.Elapsed.TotalMilliseconds < 50,
            $"NotifyInput immediately lowers RecommendedWorkerCpuPercent <= 50% in < 50 ms (got {afterInput}% in {sw.Elapsed.TotalMilliseconds:F2} ms)");

        governor.SetPerformanceMode(SemanticModes.Economy);
        check(governor.RecommendedWorkerCpuPercent == 20,
            "Switching governor to Economy immediately lowers RecommendedWorkerCpuPercent to 20%");

        // ProcessResourceJob validation and live Windows CPU rate update.
        if (OperatingSystem.IsWindows())
        {
            using var job = new ProcessResourceJob(64L * 1024 * 1024, 50);
            check(job.CurrentCpuPercent == 50 && job.CpuRate == 5000,
                "ProcessResourceJob initializes CurrentCpuPercent and kernel CpuRate");
            job.SetCpuPercent(85);
            check(job.CurrentCpuPercent == 85 && job.CpuRate == 8500,
                "ProcessResourceJob.SetCpuPercent raises kernel CPU cap for Idle Boost");
            job.SetCpuPercent(50);
            check(job.CurrentCpuPercent == 50 && job.CpuRate == 5000,
                "ProcessResourceJob.SetCpuPercent immediately restores 50% cap");

            bool rejectedLow = false;
            try { job.SetCpuPercent(0); } catch (ArgumentOutOfRangeException) { rejectedLow = true; }
            bool rejectedHigh = false;
            try { job.SetCpuPercent(101); } catch (ArgumentOutOfRangeException) { rejectedHigh = true; }
            check(rejectedLow && rejectedHigh, "ProcessResourceJob.SetCpuPercent rejects out-of-range percentages");
        }

        // AimdBatchTuner: additive increase up to 64, multiplicative decrease on pressure or throughput drop.
        var tuner = new AimdBatchTuner();
        check(tuner.MinSequences == 8 && tuner.InitialSequences == 16 && tuner.MaxSequences == 64 && tuner.CurrentMaxSequences == 16,
            "AimdBatchTuner initializes with 8 / 16 / 64 sequence bounds");

        // Safe memory + improving throughput ramps up to MaxSequences (64).
        int prev = tuner.CurrentMaxSequences;
        for (int step = 0; step < 10; step++)
        {
            int next = tuner.ObserveBatch(tuner.CurrentMaxSequences, 100.0, 400, 1000);
            check(next >= prev && next <= 64, $"AimdBatchTuner ramps monotonically under safe memory (step {step}: {next})");
            prev = next;
        }
        check(tuner.CurrentMaxSequences == 64, "AimdBatchTuner reaches MaxSequences = 64 when throughput improves safely");

        // Memory pressure (> 80% of limit) halves immediately.
        int cutMem = tuner.ObserveBatch(64, 100.0, 801, 1000);
        check(cutMem == 32 && tuner.CurrentMaxSequences == 32,
            "AimdBatchTuner halves batch size on > 80% memory pressure");

        // Stabilization batch keeps 32 before probing again.
        int stabilized = tuner.ObserveBatch(32, 100.0, 400, 1000);
        check(stabilized == 32, "AimdBatchTuner stabilizes one batch after multiplicative cut");

        // Abrupt throughput drop (> 30% decline) halves immediately.
        int cutThroughput = tuner.ObserveBatch(32, 300.0, 400, 1000);
        check(cutThroughput == 16, "AimdBatchTuner halves batch size on abrupt throughput degradation");

        // Floor MinSequences = 8 is never breached.
        tuner.ObserveBatch(16, 100.0, 900, 1000);
        check(tuner.CurrentMaxSequences == 8, "AimdBatchTuner drops to MinSequences = 8 under sustained pressure");
        tuner.ObserveBatch(8, 100.0, 950, 1000);
        check(tuner.CurrentMaxSequences == 8, "AimdBatchTuner never drops below MinSequences = 8");

        // Invalid observations are ignored without altering state.
        tuner.Reset();
        check(tuner.CurrentMaxSequences == 16 && tuner.ObserveBatch(0, 100, 0, 0) == 16 && tuner.ObserveBatch(16, -5, 0, 0) == 16,
            "AimdBatchTuner ignores invalid sequence/timing observations");

        // Automatic CUDA provisioning setting & RuntimeProvisioner archive staging checks.
        check(new ScoutSettings().AutoProvisionCuda, "ScoutSettings enables automatic CUDA provisioning by default");

        string provRoot = Path.Combine(Path.GetTempPath(), "scout-prov-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(provRoot);
        try
        {
            var prov = new RuntimeProvisioner(provRoot);
            check(!prov.IsCudaInstalled() && !prov.IsPdfiumInstalled(),
                "RuntimeProvisioner starts clean when no runtimes are staged");

            string serverZip = Path.Combine(provRoot, "cuda-server.zip");
            string cudartZip = Path.Combine(provRoot, "cudart.zip");
            using (var z1 = ZipFile.Open(cudartZip, ZipArchiveMode.Create))
            {
                var e1 = z1.CreateEntry("cudart64_12.dll");
                using var w1 = new StreamWriter(e1.Open());
                w1.Write("synthetic-cudart-dll");
            }
            using (var z2 = ZipFile.Open(serverZip, ZipArchiveMode.Create))
            {
                foreach (var (name, body) in new[] { ("llama-server.exe", "server"), (RuntimePackageNames.CudaBackendDll, "cuda-backend"), ("llama.dll", "llama-core") })
                {
                    var e = z2.CreateEntry(name);
                    using var w = new StreamWriter(e.Open());
                    w.Write(body);
                }
            }

            RuntimeProvisioner.InstallCudaFromArchives(serverZip, cudartZip, prov.CudaDirectory);
            check(prov.IsCudaInstalled()
                && File.Exists(Path.Combine(prov.CudaDirectory, "cudart64_12.dll"))
                && File.Exists(Path.Combine(prov.CudaDirectory, RuntimePackageNames.CudaManifestFile)),
                "RuntimeProvisioner.InstallCudaFromArchives installs flat DLLs and cuda-manifest.json atomically");

            // Traversal zip entry must be rejected cleanly.
            string badZip = Path.Combine(provRoot, "bad.zip");
            using (var zBad = ZipFile.Open(badZip, ZipArchiveMode.Create))
            {
                var e = zBad.CreateEntry("../evil.dll");
                using var w = new StreamWriter(e.Open());
                w.Write("x");
            }
            bool rejectedTraversal = false;
            try { RuntimeProvisioner.InstallCudaFromArchives(badZip, cudartZip, Path.Combine(provRoot, "bad-cuda")); }
            catch (InvalidDataException) { rejectedTraversal = true; }
            check(rejectedTraversal, "RuntimeProvisioner rejects path traversal inside CUDA archives");

            // PDFium .tgz archive extraction + manifest generation.
            string pdfiumTgz = Path.Combine(provRoot, "pdfium-win-x64.tgz");
            using (var fs = File.Create(pdfiumTgz))
            using (var gz = new GZipStream(fs, CompressionMode.Compress))
            using (var tar = new TarWriter(gz, TarEntryFormat.Pax))
            {
                byte[] dllBytes = Encoding.UTF8.GetBytes("synthetic-pdfium-binary");
                var entry = new PaxTarEntry(TarEntryType.RegularFile, "bin/pdfium.dll") { DataStream = new MemoryStream(dllBytes) };
                tar.WriteEntry(entry);
            }
            RuntimeProvisioner.InstallPdfiumFromArchive(pdfiumTgz, prov.PdfiumDirectory);
            check(prov.IsPdfiumInstalled() && File.Exists(Path.Combine(prov.PdfiumDirectory, RuntimePackageNames.PdfiumManifestFile)),
                "RuntimeProvisioner.InstallPdfiumFromArchive unpacks pdfium.dll and writes pdfium-manifest.json");
        }
        finally
        {
            try { Directory.Delete(provRoot, true); } catch (IOException) { }
        }
    }
}
