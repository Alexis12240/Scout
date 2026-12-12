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
    static readonly TimeSpan ResourceSampleInterval = TimeSpan.FromSeconds(15);
    static readonly TimeSpan ResourceWmiQueryTimeout = TimeSpan.FromSeconds(3);
    static readonly TimeSpan ResourceWmiReadTimeout = TimeSpan.FromMilliseconds(50);

    readonly SemaphoreSlim resourceProtectionGate = new(1);
    readonly BoundedResourceSampler<(int? Pid, long Host, long? Dedicated, long? Shared, long? Working, string? Error)> resourceSampler = new();
    DateTime resourceSampleAt = DateTime.MinValue;
    DateTime lastMemoryTrimAt = DateTime.MinValue;
    int? resourceSamplePid;
    int consecutiveComputePressure;
    long resourceHostBytes;
    long? resourceModelBytes;
    long? resourceGpuDedicated, resourceGpuShared;
    // GPU footprint of the current engine process at its first sample: what llama.cpp
    // reserved when it created the context. The GPU limit and pressure follow it.
    long? resourceGpuBaseline;
    int? resourceGpuBaselinePid;
    bool resourceGpuSampleConfirmed;
    long lastObservedBatchCount;
    string resourceProtectionReport = "Presupuestos de proceso: sin muestra";

    async Task CheckResourceBudget(CancellationToken token)
    {
        var engineOptions = CurrentEngineOptions;
        var activeWorker = semanticWorker;
        string semanticMode = settings.SemanticMode;
        long gpuDefault = engineOptions.Native && activeWorker?.MultimodalActive != true
            ? TextNativeGpuDefaultBytes
            : MultimodalGpuDefaultBytes;
        long modelDefault = engineOptions.Native
            ? NativeModelWorkingSetDefaultBytes
            : LegacyModelWorkingSetDefaultBytes;
        var budget = SemanticProcessBudget.FromEnvironment(gpuDefault, modelDefault);
        var pid = activeWorker?.ProcessId;
        await resourceProtectionGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            SemanticProcessBudget Calibrated(SemanticProcessBudget configured) =>
                resourceGpuBaselinePid == pid && resourceGpuBaseline is long footprint
                    ? configured with { GpuBaselineBytes = footprint }
                    : configured;
            budget = Calibrated(budget);
            if (pid != resourceSamplePid || DateTime.UtcNow - resourceSampleAt > ResourceSampleInterval)
            {
                bool native = engineOptions.Native;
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
                }, ResourceWmiReadTimeout, token).ConfigureAwait(false);
                bool sameProcess = observed.Available && observed.Value.Pid == pid;
                if (sameProcess)
                {
                    resourceModelBytes = observed.Value.Working;
                    resourceGpuDedicated = observed.Value.Dedicated;
                    resourceGpuShared = observed.Value.Shared;
                    resourceGpuSampleConfirmed = observed.Value.Error is null
                        && resourceGpuDedicated is not null
                        && resourceGpuShared is not null;
                    resourceSamplePid = pid;
                    resourceSampleAt = DateTime.UtcNow;
                    if (resourceGpuBaselinePid != pid && resourceGpuSampleConfirmed && resourceGpuDedicated is long baseDedicated && resourceGpuShared is long baseShared)
                    {
                        resourceGpuBaseline = baseDedicated + baseShared;
                        resourceGpuBaselinePid = pid;
                    }
                }
                else
                {
                    // Never carry stale GPU readings across a WMI timeout/unavailability or
                    // abort on missing GPU counters; only confirmed RAM/VRAM limits stop work.
                    resourceGpuSampleConfirmed = false;
                    resourceGpuDedicated = resourceGpuShared = null;
                    if (resourceSamplePid != pid)
                    {
                        resourceModelBytes = null;
                        resourceSamplePid = pid;
                    }
                    if (resourceGpuBaselinePid != pid)
                    {
                        resourceGpuBaseline = null;
                        resourceGpuBaselinePid = null;
                    }
                    resourceSampleAt = DateTime.UtcNow;
                }
                budget = Calibrated(budget);
                string? sampleError = sameProcess
                    ? observed.Value.Error
                    : observed.Error ?? "La muestra corresponde al proceso anterior; pendiente de actualizar.";
                long commitLimitMiB = (engineOptions.Native
                    ? (activeWorker?.NativeCommitBudgetBytes ?? LlamaRuntimeContracts.NativeMemoryBudget())
                    : LegacyModelWorkingSetDefaultBytes) / 1048576;
                int cpuLimitPercent = ResourceGovernor.Process.RecommendedWorkerCpuPercent;
                resourceProtectionReport = $"Job del motor: commit <= {commitLimitMiB} MiB; CPU <= {cpuLimitPercent}% del equipo. RAM working set del arbol del motor supervisada <= {budget.ModelWorkingSetBytes / 1048576} MiB; RAM privada supervisada <= {budget.HostPrivateBytes / 1048576} MiB; GPU dedicada+compartida del motor <= {budget.EffectiveGpuBytes / 1048576} MiB{(budget.GpuBaselineBytes is long load ? $" (huella al cargar {load / 1048576} MiB + margen)" : "")}. GPU: {(sampleError is null ? resourceGpuDedicated is null ? "sin contador disponible" : "muestra disponible" : sampleError)}. Revision en fronteras de lote; GPU no es un limite duro del asignador.";
            }
            // Refresh cheap process counters off the WPF dispatcher thread. GPU WMI
            // counters above are sampled at most once per five seconds.
            var (hostBytes, refreshedModelBytes) = await Task.Run(() =>
            {
                using var host = Process.GetCurrentProcess();
                long currentHost = host.PrivateMemorySize64;
                long? currentModel = resourceModelBytes;
                if (engineOptions.Native && pid is int nativePid)
                {
                    try
                    {
                        using var model = Process.GetProcessById(nativePid);
                        currentModel = model.WorkingSet64;
                    }
                    catch (ArgumentException) { currentModel = null; }
                    catch (InvalidOperationException) { currentModel = null; }
                }
                return (currentHost, currentModel);
            }, token).ConfigureAwait(false);
            resourceHostBytes = hostBytes;
            resourceModelBytes = refreshedModelBytes;

            if (activeWorker is not null)
            {
                long batchCount = activeWorker.CompletedBatchCount;
                if (batchCount > lastObservedBatchCount && activeWorker.LastBatchSize > 0 && activeWorker.LastEncodeMilliseconds > 0)
                {
                    lastObservedBatchCount = batchCount;
                    long observedMemory = resourceGpuSampleConfirmed && resourceGpuDedicated is long d && resourceGpuShared is long s
                        ? d + s
                        : (resourceModelBytes ?? activeWorker.MemoryBytes);
                    long observedLimit = resourceGpuSampleConfirmed
                        ? budget.EffectiveGpuBytes
                        : budget.ModelWorkingSetBytes;
                    activeWorker.ObserveBatchPerformance(
                        activeWorker.LastBatchSize,
                        activeWorker.LastEncodeMilliseconds,
                        observedMemory,
                        observedLimit);
                }
            }

            if (resourceHostBytes > budget.HostPrivateBytes * ResourcePressureRatio
                && DateTime.UtcNow - lastMemoryTrimAt >= TimeSpan.FromSeconds(15))
            {
                lastMemoryTrimAt = DateTime.UtcNow;
                resourceHostBytes = await TrimLauncherMemoryCachesAsync(aggressive: false, token).ConfigureAwait(false);
            }

            bool gpuPressure = resourceGpuSampleConfirmed
                && budget.GpuPressure((resourceGpuDedicated ?? 0) + (resourceGpuShared ?? 0));
            bool pressureNow = resourceHostBytes > budget.HostPrivateBytes * ResourcePressureRatio ||
                gpuPressure ||
                resourceModelBytes > budget.ModelWorkingSetBytes * ResourcePressureRatio;
            if (pressureNow)
            {
                consecutiveComputePressure++;
                if (consecutiveComputePressure >= 2)
                {
                    ResourceGovernor.Process.ObserveComputePressure(true);
                }
            }
            else
            {
                consecutiveComputePressure = 0;
                ResourceGovernor.Process.ObserveComputePressure(false);
            }
            long? checkedGpuDedicated = resourceGpuSampleConfirmed ? resourceGpuDedicated : null;
            long? checkedGpuShared = resourceGpuSampleConfirmed ? resourceGpuShared : null;
            string? reason = budget.Violation(resourceHostBytes, checkedGpuDedicated, checkedGpuShared, resourceModelBytes);
            if (reason is not null && resourceHostBytes > budget.HostPrivateBytes)
            {
                // Release resident vector/plan caches and compact Gen2 before declaring a host RAM stop.
                lastMemoryTrimAt = DateTime.UtcNow;
                resourceHostBytes = await TrimLauncherMemoryCachesAsync(aggressive: true, token).ConfigureAwait(false);
                reason = budget.Violation(resourceHostBytes, checkedGpuDedicated, checkedGpuShared, resourceModelBytes);
            }
            if (reason is not null)
            {
                if (semanticStore is { } storeSnapshot)
                {
                    await Task.Run(storeSnapshot.ClearSearchCache, token).ConfigureAwait(false);
                }
                Task retireTask = Dispatcher.CheckAccess()
                    ? RunRetireOnCaller()
                    : Dispatcher.InvokeAsync(RunRetireOnCaller).Task.Unwrap();
                await retireTask.ConfigureAwait(false);
                throw new SemanticResourceBudgetException(reason + ". Tarea detenida en frontera segura; se conserva el avance confirmado.");
            }
        }
        finally
        {
            resourceProtectionGate.Release();
        }
        Task RunRetireOnCaller()
        {
            ReleaseWorker();
            return semanticRelease;
        }
    }

    async Task<long> TrimLauncherMemoryCachesAsync(bool aggressive, CancellationToken token)
    {
        SemanticStore[] storesToTrim = Array.Empty<SemanticStore>();
        void CollectAndClearUiRefs()
        {
            if (queryBusy || resultRefresh.ForegroundSearches > 0 || backgroundSearchReads > 0)
            {
                storesToTrim = semanticStore is { } active && !queryBusy ? [active] : Array.Empty<SemanticStore>();
                return;
            }
            storesToTrim = legacySearchStores.Values
                .Concat(semanticStore is null ? Array.Empty<SemanticStore>() : [semanticStore])
                .Distinct()
                .ToArray();
            legacySearchStores.Clear();
            recentQueryVectors.Clear();
        }

        if (Dispatcher.CheckAccess())
        {
            CollectAndClearUiRefs();
        }
        else
        {
            await Dispatcher.InvokeAsync(CollectAndClearUiRefs).Task.ConfigureAwait(false);
        }
        textPlanLiveCache.Invalidate();
        mediaPlanLiveCache.Invalidate();

        return await Task.Run(() =>
        {
            foreach (var storeSnapshot in storesToTrim)
            {
                storeSnapshot.ClearSearchCache();
                storeSnapshot.ClearConnectionPool();
            }
            if (aggressive)
            {
                GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
            }
            using var self = Process.GetCurrentProcess();
            return self.PrivateMemorySize64;
        }, token).ConfigureAwait(false);
    }
}
