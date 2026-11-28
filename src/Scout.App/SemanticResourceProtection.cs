using System;
using System.Diagnostics;
using System.Management;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

internal sealed class SemanticResourceBudgetException(string message) : MediaResourceBudgetException(message);

public partial class MainWindow
{
    const long TextNativeGpuDefaultBytes = 1536L * 1024 * 1024;
    const long MultimodalGpuDefaultBytes = 3L * 1024 * 1024 * 1024;
    const long NativeModelWorkingSetDefaultBytes = 2L * 1024 * 1024 * 1024;
    const long LegacyModelWorkingSetDefaultBytes = 4L * 1024 * 1024 * 1024;
    const double ResourcePressureRatio = 0.8;
    static readonly TimeSpan ResourceSampleInterval = TimeSpan.FromSeconds(5);
    static readonly TimeSpan ResourceSampleRetryPenalty = TimeSpan.FromSeconds(4);
    static readonly TimeSpan ResourceWmiQueryTimeout = TimeSpan.FromSeconds(3);
    static readonly TimeSpan ResourceWmiReadTimeout = TimeSpan.FromMilliseconds(50);

    readonly SemaphoreSlim resourceProtectionGate = new(1);
    readonly BoundedResourceSampler<(int? Pid, long Host, long? Dedicated, long? Shared, long? Working, string? Error)> resourceSampler = new();
    DateTime resourceSampleAt = DateTime.MinValue;
    int? resourceSamplePid;
    long resourceHostBytes;
    long? resourceModelBytes;
    long? resourceGpuDedicated, resourceGpuShared;
    // GPU footprint of the current engine process at its first sample: what llama.cpp
    // reserved when it created the context. The GPU limit and pressure follow it.
    long? resourceGpuBaseline;
    int? resourceGpuBaselinePid;
    string resourceProtectionReport = "Presupuestos de proceso: sin muestra";

    async Task CheckResourceBudget(CancellationToken token)
    {
        long gpuDefault = CurrentEngineOptions.Native && semanticWorker?.MultimodalActive != true
            ? TextNativeGpuDefaultBytes
            : MultimodalGpuDefaultBytes;
        long modelDefault = CurrentEngineOptions.Native
            ? NativeModelWorkingSetDefaultBytes
            : LegacyModelWorkingSetDefaultBytes;
        var budget = SemanticProcessBudget.FromEnvironment(gpuDefault, modelDefault);
        var pid = semanticWorker?.ProcessId;
        await resourceProtectionGate.WaitAsync(token);
        try
        {
            SemanticProcessBudget Calibrated(SemanticProcessBudget configured) =>
                resourceGpuBaselinePid == pid && resourceGpuBaseline is long footprint
                    ? configured with { GpuBaselineBytes = footprint }
                    : configured;
            budget = Calibrated(budget);
            if (pid != resourceSamplePid || DateTime.UtcNow - resourceSampleAt > ResourceSampleInterval)
            {
                bool native = CurrentEngineOptions.Native;
                var observed = await resourceSampler.SampleAsync(() =>
                {
                    using var host = Process.GetCurrentProcess();
                    long? dedicated = null, shared = null, working = null;
                    string? error = null;
                    if (pid is int model)
                    {
                        try
                        {
                            var ids = new HashSet<int> { model };
                            // llama.cpp owns one server process; enumerating every
                            // Windows process at batch boundaries adds no coverage.
                            if (!native)
                            {
                                using var tree = new ManagementObjectSearcher("SELECT ProcessId,ParentProcessId FROM Win32_Process");
                                tree.Options.Timeout = ResourceWmiQueryTimeout;
                                using var processes = tree.Get();
                                var links = new List<(int Pid, int Parent)>();
                                foreach (ManagementObject child in processes)
                                {
                                    using (child)
                                    {
                                        links.Add((Convert.ToInt32(child["ProcessId"]), Convert.ToInt32(child["ParentProcessId"])));
                                    }
                                }
                                bool added;
                                do
                                {
                                    added = false;
                                    foreach (var child in links)
                                    {
                                        if (ids.Contains(child.Parent))
                                        {
                                            added |= ids.Add(child.Pid);
                                        }
                                    }
                                }
                                while (added);
                            }
                            foreach (int id in ids)
                            {
                                try
                                {
                                    using var process = Process.GetProcessById(id);
                                    working = (working ?? 0) + process.WorkingSet64;
                                }
                                catch (ArgumentException) { }
                                catch (InvalidOperationException) { }
                            }
                            using var q = new ManagementObjectSearcher("SELECT Name,DedicatedUsage,SharedUsage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUProcessMemory");
                            q.Options.Timeout = ResourceWmiQueryTimeout;
                            using var rows = q.Get();
                            foreach (ManagementObject row in rows)
                            {
                                using (row)
                                {
                                    if (ids.Any(id => ((string)row["Name"]).StartsWith($"pid_{id}_", StringComparison.Ordinal)))
                                    {
                                        dedicated = (dedicated ?? 0) + Convert.ToInt64(row["DedicatedUsage"]);
                                        shared = (shared ?? 0) + Convert.ToInt64(row["SharedUsage"]);
                                    }
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            error = ex.Message;
                        }
                    }
                    return (pid, host.PrivateMemorySize64, dedicated, shared, working, error);
                // WMI is observational and non-cancellable. A single-flight
                // sampler owns the slow read; interactive queries must not wait
                // for its three-second system deadline. Hard job limits and the
                // cheap RAM counters below remain enforced on every boundary.
                }, ResourceWmiReadTimeout, token);
                bool sameProcess = observed.Available && observed.Value.Pid == pid;
                if (sameProcess)
                {
                    resourceModelBytes = observed.Value.Working;
                    resourceGpuDedicated = observed.Value.Dedicated;
                    resourceGpuShared = observed.Value.Shared;
                    resourceSamplePid = pid;
                    resourceSampleAt = DateTime.UtcNow;
                    if (resourceGpuBaselinePid != pid && resourceGpuDedicated is long baseDedicated && resourceGpuShared is long baseShared)
                    {
                        resourceGpuBaseline = baseDedicated + baseShared;
                        resourceGpuBaselinePid = pid;
                    }
                }
                else
                {
                    // Keep the last observation only for the same process. A
                    // pending WMI read is retried at later boundaries, with at
                    // most one underlying worker and no fabricated fresh sample.
                    if (resourceSamplePid != pid)
                    {
                        resourceModelBytes = null;
                        resourceGpuDedicated = resourceGpuShared = null;
                        resourceSamplePid = pid;
                    }
                    if (resourceGpuBaselinePid != pid)
                    {
                        resourceGpuBaseline = null;
                        resourceGpuBaselinePid = null;
                    }
                    resourceSampleAt = DateTime.UtcNow - ResourceSampleRetryPenalty;
                }
                budget = Calibrated(budget);
                string? sampleError = sameProcess
                    ? observed.Value.Error
                    : observed.Error ?? "La muestra corresponde al proceso anterior; pendiente de actualizar.";
                long commitLimitMiB = (CurrentEngineOptions.Native
                    ? (semanticWorker?.NativeCommitBudgetBytes ?? LlamaEmbeddingBackend.NativeMemoryBudget())
                    : LegacyModelWorkingSetDefaultBytes) / 1048576;
                int cpuLimitPercent = settings.SemanticMode == SemanticModes.Economy ? 20 : 50;
                resourceProtectionReport = $"Job del motor: commit <= {commitLimitMiB} MiB; CPU <= {cpuLimitPercent}% del equipo. RAM working set del arbol del motor supervisada <= {budget.ModelWorkingSetBytes / 1048576} MiB; RAM privada supervisada <= {budget.HostPrivateBytes / 1048576} MiB; GPU dedicada+compartida del motor <= {budget.EffectiveGpuBytes / 1048576} MiB{(budget.GpuBaselineBytes is long load ? $" (huella al cargar {load / 1048576} MiB + margen)" : "")}. GPU: {(sampleError is null ? resourceGpuDedicated is null ? "sin contador disponible" : "muestra disponible" : sampleError)}. Revision en fronteras de lote; GPU no es un limite duro del asignador.";
            }
            // Refresh cheap process counters at every safe boundary. GPU WMI
            // counters above are sampled at most once per five seconds.
            using (var host = Process.GetCurrentProcess())
            {
                resourceHostBytes = host.PrivateMemorySize64;
            }
            if (CurrentEngineOptions.Native && pid is int nativePid)
            {
                try
                {
                    using var model = Process.GetProcessById(nativePid);
                    resourceModelBytes = model.WorkingSet64;
                }
                catch (ArgumentException) { resourceModelBytes = null; }
                catch (InvalidOperationException) { resourceModelBytes = null; }
            }
            ResourceGovernor.Process.ObserveComputePressure(
                resourceHostBytes > budget.HostPrivateBytes * ResourcePressureRatio ||
                budget.GpuPressure((resourceGpuDedicated ?? 0) + (resourceGpuShared ?? 0)) ||
                resourceModelBytes > budget.ModelWorkingSetBytes * ResourcePressureRatio);
            if (budget.Violation(resourceHostBytes, resourceGpuDedicated, resourceGpuShared, resourceModelBytes) is string reason)
            {
                if (semanticStore is not null)
                {
                    await Task.Run(semanticStore.ClearSearchCache, token);
                }
                ReleaseWorker();
                await semanticRelease;
                throw new SemanticResourceBudgetException(reason + ". Tarea detenida en frontera segura; se conserva el avance confirmado.");
            }
        }
        finally
        {
            resourceProtectionGate.Release();
        }
    }
}
