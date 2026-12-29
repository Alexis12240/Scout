using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Scout.Core;

public sealed record ResourcePolicy(int BackgroundParallelism, int BatchSize, long ReadBytesPerSecond, long WriteBytesPerSecond, int DelayMilliseconds, string Reason);

/// <summary>One process-wide background policy. Reservations bound Scout's own I/O,
/// not other applications or physical device traffic. No forced cache flushes.</summary>
public sealed class ResourceGovernor
{
    public const int IdleInferenceBatchSize = 8;
    public const int SustainedIdleBatchSize = 16;
    public const int EconomyBatchSize = 4;
    public const int StressedDelayMilliseconds = 150;
    public const int YieldingDelayMilliseconds = 40;
    public const int BatteryInferenceDelayMilliseconds = 400;
    public const long StressedReadBytesPerSecond = 4 * 1024 * 1024;
    public const long StressedWriteBytesPerSecond = 1024 * 1024;
    public const long YieldingReadBytesPerSecond = 8 * 1024 * 1024;
    public const long YieldingWriteBytesPerSecond = 2 * 1024 * 1024;
    public const long EconomyReadBytesPerSecond = 32 * 1024 * 1024;
    public const long EconomyWriteBytesPerSecond = 8 * 1024 * 1024;
    public const long IdleReadBytesPerSecond = 96 * 1024 * 1024;
    public const long IdleWriteBytesPerSecond = 24 * 1024 * 1024;
    public const long SustainedIdleReadBytesPerSecond = 256 * 1024 * 1024;
    public const long SustainedIdleWriteBytesPerSecond = 64 * 1024 * 1024;
    public const long DefaultPayloadBudgetBytes = 64L * 1024 * 1024;
    public const long MinPayloadBudgetBytes = 1024L * 1024;
    public const long MaxPayloadBudgetBytes = 512L * 1024 * 1024;
    public const uint HighMemoryLoadPercent = 85;
    public const ulong MinimumAvailableMemoryBytes = 512UL * 1024 * 1024;
    public const double HighCpuLoadThreshold = 0.85;
    public const double CpuHeadroomSoftThreshold = 0.35;
    public const double MinCpuHeadroomScale = 0.35;
    public const int MinIdleParallelism = 2;
    public const int MaxIdleParallelism = 4;
    public static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan SustainedIdleRampDuration = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaximumIdleRampDuration = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan EconomyIdleWorkerRetirement = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan DefaultIdleWorkerRetirement = TimeSpan.FromMinutes(5);
    public const uint ActiveInputWindowMilliseconds = 2000;
    public const int EconomyWorkerCpuPercent = 20;
    public const int PressureWorkerCpuPercent = 35;
    public const int NormalWorkerCpuPercent = 50;
    public const int BalancedIdleBoostCpuPercent = 85;
    public const int MaximumIdleBoostCpuPercent = 90;

    public static ResourceGovernor Process { get; } = new();
    readonly object gate = new();
    readonly Func<ResourcePolicy>? policyProvider;
    readonly Func<WorkBudget>? budgetProvider;
    long availableMemoryBytes;

    public ResourceGovernor(Func<ResourcePolicy>? policyProvider = null, Func<WorkBudget>? budgetProvider = null)
    {
        this.policyProvider = policyProvider;
        this.budgetProvider = budgetProvider;
    }

    /// <summary>Incremental in-flight task payload reservations. These are not a model RAM cap,
    /// physical disk queue measurement, or a claim about unobserved VRAM availability.</summary>
    public WorkBudget WorkBudget
    {
        get
        {
            if (budgetProvider is not null)
            {
                return budgetProvider();
            }
            var current = Policy;
            var inference = InferencePolicy;
            long observed = Interlocked.Read(ref availableMemoryBytes);
            if (observed <= 0)
            {
                observed = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            }
            long payload = observed > 0
                ? Math.Clamp(observed / 8, MinPayloadBudgetBytes, MaxPayloadBudgetBytes)
                : DefaultPayloadBudgetBytes;
            if (current.DelayMilliseconds >= StressedDelayMilliseconds)
            {
                payload = Math.Min(payload, DefaultPayloadBudgetBytes);
            }
            // When inference allows GPU batching, durable graph claims must admit the
            // concurrent text-unit window alongside background I/O work.
            int maxConcurrent = SemanticResourceBudget.TextBatchSize(inference) > 1
                ? current.BackgroundParallelism + WorkPassCoordinator.MaxTextWindowConcurrency
                : current.BackgroundParallelism;
            // I/O reservations use one policy-second as an admission quantum; PaceIo
            // separately meters actual bytes. Unknown VRAM remains explicitly unbounded.
            return new(maxConcurrent, payload, long.MaxValue,
                current.ReadBytesPerSecond, current.WriteBytesPerSecond, double.MaxValue);
        }
    }

    readonly long createdAt = Stopwatch.GetTimestamp();
    long lastSample, lastCpuSample, lastInput, readAt, writeAt;
    ulong previousIdle, previousTotal;
    bool computePressure;
    bool lastObservedBattery;
    string performanceMode = SemanticModes.Balanced;
    int workerCpuPercent = NormalWorkerCpuPercent;
    public double? CpuLoad { get; private set; }
    public string PerformanceMode { get { lock (gate) return performanceMode; } }
    public TimeSpan IdleWorkerRetirement { get { lock (gate) return IdleWorkerRetirementFor(performanceMode); } }

    public static TimeSpan IdleWorkerRetirementFor(string? mode) =>
        SemanticModes.Normalize(mode) == SemanticModes.Economy ? EconomyIdleWorkerRetirement : DefaultIdleWorkerRetirement;

    public void SetPerformanceMode(string? mode)
    {
        string normalized = SemanticModes.Normalize(mode);
        lock (gate)
        {
            if (!string.Equals(performanceMode, normalized, StringComparison.Ordinal))
            {
                performanceMode = normalized;
                lastSample = 0;
                if (normalized == SemanticModes.Economy)
                {
                    workerCpuPercent = EconomyWorkerCpuPercent;
                }
                else if (workerCpuPercent < NormalWorkerCpuPercent && !computePressure)
                {
                    workerCpuPercent = NormalWorkerCpuPercent;
                }
            }
        }
    }

    public int RecommendedWorkerCpuPercent
    {
        get
        {
            lock (gate)
            {
                if (policyProvider is not null)
                {
                    var provided = policyProvider();
                    bool pressure = computePressure || provided.DelayMilliseconds >= StressedDelayMilliseconds;
                    bool active = provided.DelayMilliseconds == YieldingDelayMilliseconds
                        || (lastInput != 0 && Stopwatch.GetElapsedTime(lastInput, Stopwatch.GetTimestamp()).TotalMilliseconds < ActiveInputWindowMilliseconds);
                    return DecideWorkerCpuPercent(
                        pressure,
                        active,
                        lastObservedBattery,
                        active ? TimeSpan.Zero : SustainedIdleRampDuration,
                        performanceMode);
                }
                Sample();
                return workerCpuPercent;
            }
        }
    }

    public static int DecideWorkerCpuPercent(
        bool pressure,
        bool active,
        bool battery,
        TimeSpan idleDuration,
        string performanceMode)
    {
        string mode = SemanticModes.Normalize(performanceMode);
        if (mode == SemanticModes.Economy)
        {
            return EconomyWorkerCpuPercent;
        }
        if (pressure)
        {
            return PressureWorkerCpuPercent;
        }
        if (battery || active)
        {
            return NormalWorkerCpuPercent;
        }
        if (mode == SemanticModes.Maximum)
        {
            return idleDuration >= MaximumIdleRampDuration
                ? MaximumIdleBoostCpuPercent
                : NormalWorkerCpuPercent;
        }
        return idleDuration >= SustainedIdleRampDuration
            ? BalancedIdleBoostCpuPercent
            : NormalWorkerCpuPercent;
    }

    public void ObserveComputePressure(bool pressure)
    {
        lock (gate)
        {
            if (computePressure != pressure)
            {
                computePressure = pressure;
                lastSample = 0;
            }
        }
    }

    static readonly ResourcePolicy StressedPolicy = new(1, 1, StressedReadBytesPerSecond, StressedWriteBytesPerSecond, StressedDelayMilliseconds, "Presión de CPU/memoria/GPU observada");
    static readonly ResourcePolicy ActiveYieldingPolicy = new(1, 1, YieldingReadBytesPerSecond, YieldingWriteBytesPerSecond, YieldingDelayMilliseconds, "Usuario activo");
    /// <summary>Away from the wall the graphics card is slower and shared with whatever is being watched: a short batch and a long rest.</summary>
    static readonly ResourcePolicy BatteryInferencePolicy = new(1, 1, YieldingReadBytesPerSecond, YieldingWriteBytesPerSecond, BatteryInferenceDelayMilliseconds, "Batería/energía desconocida");
    static readonly ResourcePolicy BatteryYieldingPolicy = new(1, 1, YieldingReadBytesPerSecond, YieldingWriteBytesPerSecond, YieldingDelayMilliseconds, "Batería/energía desconocida");

    ResourcePolicy policy = new(1, 1, YieldingReadBytesPerSecond, YieldingWriteBytesPerSecond, YieldingDelayMilliseconds, "Sin muestra; conservador");
    ResourcePolicy inferencePolicy = new(1, 1, YieldingReadBytesPerSecond, YieldingWriteBytesPerSecond, YieldingDelayMilliseconds, "Sin muestra; conservador");

    /// <summary>CPU and disk work: file reading, extraction, hashing, OCR. Yields to any
    /// keyboard or mouse input.</summary>
    public ResourcePolicy Policy { get { lock (gate) { if (policyProvider is not null) return policyProvider(); Sample(); return policy; } } }

    /// <summary>Embedding inference on the GPU. Keyboard and mouse input do not slow it:
    /// it yields to a GPU another program genuinely loads, to memory, CPU or Scout's own
    /// resource-budget pressure, and on battery.</summary>
    public ResourcePolicy InferencePolicy
    {
        get
        {
            lock (gate)
            {
                if (policyProvider is not null) return policyProvider();
                Sample();
                // The GPU is asked about here and not in Sample: file and catalog work reads
                // its policy all day, and must not keep the GPU counters running.
                if (pendingInference is { } decide)
                {
                    pendingInference = null;
                    inferencePolicy = decide(gpuStressed());
                }
                return inferencePolicy;
            }
        }
    }
    Func<bool, ResourcePolicy>? pendingInference;

    readonly Func<bool> gpuStressed = () => GpuContention.Process.Stressed;

    /// <summary>The two policies for one observation at sustained idle headroom. Pure, so the
    /// rule is tested apart from the machine it runs on.</summary>
    public static (ResourcePolicy Work, ResourcePolicy Inference) Decide(bool pressure, bool active, bool battery, bool gpuStressed)
        => Decide(pressure, active, battery, gpuStressed,
            TimeSpan.FromMilliseconds(ActiveInputWindowMilliseconds) + SustainedIdleRampDuration,
            cpuLoad: null);

    /// <summary>The two policies for one observation, dynamically scaling idle parallelism,
    /// batch size, and I/O throughput smoothly with idle duration and available CPU headroom
    /// while dropping immediately on foreground input.</summary>
    public static (ResourcePolicy Work, ResourcePolicy Inference) Decide(
        bool pressure,
        bool active,
        bool battery,
        bool gpuStressed,
        TimeSpan idleDuration,
        double? cpuLoad = null)
        => Decide(pressure, active, battery, gpuStressed, idleDuration, cpuLoad, SemanticModes.Balanced);

    /// <summary>The two policies for one observation under the active performance mode.</summary>
    public static (ResourcePolicy Work, ResourcePolicy Inference) Decide(
        bool pressure,
        bool active,
        bool battery,
        bool gpuStressed,
        TimeSpan idleDuration,
        double? cpuLoad,
        string performanceMode)
    {
        if (pressure)
        {
            return (StressedPolicy, StressedPolicy);
        }
        if (battery)
        {
            return (BatteryYieldingPolicy, BatteryInferencePolicy);
        }

        string mode = SemanticModes.Normalize(performanceMode);
        double headroom = ComputeCpuHeadroomScale(cpuLoad);

        if (mode == SemanticModes.Economy)
        {
            var economyPolicy = ScaleEconomyPolicy(headroom, active ? "Modo Ligero · usuario activo" : "Modo Ligero · recursos reducidos");
            if (active)
            {
                var activeInf = gpuStressed
                    ? StressedPolicy with { Reason = "GPU ocupada por otro programa" }
                    : economyPolicy with { Reason = "Modo Ligero · GPU libre" };
                return (ActiveYieldingPolicy, activeInf);
            }
            var inf = gpuStressed
                ? StressedPolicy with { Reason = "GPU ocupada por otro programa" }
                : economyPolicy;
            return (economyPolicy, inf);
        }

        bool maximum = mode == SemanticModes.Maximum;
        if (active)
        {
            var activeInference = gpuStressed
                ? StressedPolicy with { Reason = "GPU ocupada por otro programa" }
                : ScaleIdlePolicy(maximum ? 1.0 : 0.0, headroom, maximum ? "Máximo rendimiento · GPU libre" : "Usuario activo · GPU libre");
            return (ActiveYieldingPolicy, activeInference);
        }

        TimeSpan rampDuration = maximum ? MaximumIdleRampDuration : SustainedIdleRampDuration;
        double idleBeyondActiveSeconds = Math.Max(0.0, idleDuration.TotalSeconds - ActiveInputWindowMilliseconds / 1000.0);
        double ramp = rampDuration.TotalSeconds > 0
            ? Math.Clamp(idleBeyondActiveSeconds / rampDuration.TotalSeconds, 0.0, 1.0)
            : 1.0;
        // Smoothstep (3t^2 - 2t^3) ramps gently right after user input stops and climbs
        // smoothly to full throughput during sustained idle.
        double smoothRamp = ramp * ramp * (3.0 - 2.0 * ramp);

        string reason = maximum
            ? (ramp >= 0.99 ? "Máximo rendimiento · equipo en reposo" : "Máximo rendimiento · rampa rápida")
            : (ramp >= 0.99 ? "Corriente y equipo en reposo" : "Corriente y equipo libre");
        var work = ScaleIdlePolicy(smoothRamp, headroom, reason);
        var inference = gpuStressed
            ? StressedPolicy with { Reason = "GPU ocupada por otro programa" }
            : work;
        return (work, inference);
    }

    static ResourcePolicy ScaleEconomyPolicy(double headroom, string reason)
    {
        const long mib = 1024L * 1024;
        int batchSize = Math.Clamp((int)Math.Round(EconomyBatchSize * headroom, MidpointRounding.AwayFromZero), 1, EconomyBatchSize);
        long readBps = Math.Clamp((long)Math.Round(EconomyReadBytesPerSecond * headroom), YieldingReadBytesPerSecond, EconomyReadBytesPerSecond);
        readBps = Math.Max(YieldingReadBytesPerSecond, (readBps / mib) * mib);
        long writeBps = Math.Clamp((long)Math.Round(EconomyWriteBytesPerSecond * headroom), YieldingWriteBytesPerSecond, EconomyWriteBytesPerSecond);
        writeBps = Math.Max(YieldingWriteBytesPerSecond, (writeBps / mib) * mib);
        return new ResourcePolicy(1, batchSize, readBps, writeBps, 0, reason);
    }

    static double ComputeCpuHeadroomScale(double? cpuLoad)
    {
        if (cpuLoad is not { } load || !double.IsFinite(load) || load <= CpuHeadroomSoftThreshold)
        {
            return 1.0;
        }
        double span = Math.Max(0.01, HighCpuLoadThreshold - CpuHeadroomSoftThreshold);
        double t = Math.Clamp((load - CpuHeadroomSoftThreshold) / span, 0.0, 1.0);
        return 1.0 - (1.0 - MinCpuHeadroomScale) * t;
    }

    static ResourcePolicy ScaleIdlePolicy(double smoothRamp, double headroom, string reason)
    {
        int maxParallel = IdleParallelism;
        int minParallel = Math.Min(MinIdleParallelism, maxParallel);
        double rawParallel = (minParallel + (maxParallel - minParallel) * smoothRamp) * headroom;
        int parallelism = Math.Clamp((int)Math.Round(rawParallel, MidpointRounding.AwayFromZero), minParallel, maxParallel);

        double rawBatch = (IdleInferenceBatchSize + (SustainedIdleBatchSize - IdleInferenceBatchSize) * smoothRamp) * headroom;
        int batchSize = Math.Clamp((int)Math.Round(rawBatch, MidpointRounding.AwayFromZero), 2, SustainedIdleBatchSize);

        const long mib = 1024L * 1024;
        double rawRead = (IdleReadBytesPerSecond + (SustainedIdleReadBytesPerSecond - IdleReadBytesPerSecond) * smoothRamp) * headroom;
        long readBps = Math.Clamp((long)Math.Round(rawRead), IdleReadBytesPerSecond / 2, SustainedIdleReadBytesPerSecond);
        readBps = Math.Max(YieldingReadBytesPerSecond * 2, (readBps / mib) * mib);

        double rawWrite = (IdleWriteBytesPerSecond + (SustainedIdleWriteBytesPerSecond - IdleWriteBytesPerSecond) * smoothRamp) * headroom;
        long writeBps = Math.Clamp((long)Math.Round(rawWrite), IdleWriteBytesPerSecond / 2, SustainedIdleWriteBytesPerSecond);
        writeBps = Math.Max(YieldingWriteBytesPerSecond * 2, (writeBps / mib) * mib);

        return new ResourcePolicy(parallelism, batchSize, readBps, writeBps, 0, reason);
    }

    /// <summary>Background readers on AC with the machine free: a quarter of the logical
    /// processors, at least 2 and at most 4 (extraction and hashing are I/O plus parsing).</summary>
    public static int IdleParallelism => Math.Clamp(Environment.ProcessorCount / 4, MinIdleParallelism, MaxIdleParallelism);

    /// <summary>The most parallel workers this governor can grant over its lifetime.
    /// Coordinators allocate this many and gate the extra ones on the current policy,
    /// so a policy sampled while the user was busy at startup does not cap the session.</summary>
    public int MaxBackgroundParallelism => policyProvider is not null ? Policy.BackgroundParallelism : IdleParallelism;

    public void NotifyInput()
    {
        lock (gate)
        {
            long now = Stopwatch.GetTimestamp();
            lastInput = now;
            // Immediately yield CPU/disk background work without forcing a noisy sub-second
            // CPU sample window; GPU inference keeps running unless under stress/battery.
            if (!computePressure && !lastObservedBattery && policy.DelayMilliseconds < StressedDelayMilliseconds)
            {
                policy = ActiveYieldingPolicy;
            }
            int activeCap = DecideWorkerCpuPercent(
                computePressure,
                active: true,
                lastObservedBattery,
                TimeSpan.Zero,
                performanceMode);
            if (workerCpuPercent > activeCap)
            {
                workerCpuPercent = activeCap;
            }
            // Drop any pre-input idle burst credit so I/O pacing yields immediately.
            if (readAt < now)
            {
                readAt = now;
            }
            if (writeAt < now)
            {
                writeAt = now;
            }
        }
    }

    /// <summary>Windows says the computer is unplugged; a desktop that does not tell is not.</summary>
    public static bool Unplugged => OperatingSystem.IsWindows() && GetSystemPowerStatus(out var power) && power.Ac == 0;

    /// <summary>Running from the battery, or without knowing.</summary>
    internal static bool OnBattery => !OperatingSystem.IsWindows() || !GetSystemPowerStatus(out var power) || power.Ac != 1;

    void Sample()
    {
        long now = Stopwatch.GetTimestamp();
        if (lastSample != 0 && Stopwatch.GetElapsedTime(lastSample, now) < SampleInterval)
        {
            return;
        }
        lastSample = now;
        double scoutIdleMs = lastInput != 0
            ? Stopwatch.GetElapsedTime(lastInput, now).TotalMilliseconds
            : double.MaxValue;
        double observedIdleMs = scoutIdleMs;
        bool battery = true, pressure = computePressure;
        if (OperatingSystem.IsWindows())
        {
            battery = OnBattery;
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            if (GlobalMemoryStatusEx(ref memory))
            {
                availableMemoryBytes = (long)Math.Min(memory.Available, (ulong)long.MaxValue);
                pressure |= memory.Load >= HighMemoryLoadPercent || memory.Available < MinimumAvailableMemoryBytes;
            }
            if ((lastCpuSample == 0 || Stopwatch.GetElapsedTime(lastCpuSample, now) >= SampleInterval)
                && GetSystemTimes(out ulong idle, out ulong kernel, out ulong user))
            {
                lastCpuSample = now;
                ulong total = kernel + user;
                if (previousTotal != 0 && total > previousTotal && idle >= previousIdle)
                {
                    CpuLoad = Math.Clamp(1 - (idle - previousIdle) / (double)(total - previousTotal), 0, 1);
                }
                previousIdle = idle;
                previousTotal = total;
            }
            if (CpuLoad > HighCpuLoadThreshold)
            {
                pressure = true;
            }
            var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
            if (GetLastInputInfo(ref input))
            {
                uint systemIdleMs = unchecked((uint)Environment.TickCount - input.Tick);
                observedIdleMs = Math.Min(observedIdleMs, systemIdleMs);
            }
        }
        if (double.IsPositiveInfinity(observedIdleMs) || observedIdleMs == double.MaxValue)
        {
            observedIdleMs = Stopwatch.GetElapsedTime(createdAt, now).TotalMilliseconds;
        }
        lastObservedBattery = battery;
        bool active = observedIdleMs < ActiveInputWindowMilliseconds;
        TimeSpan idleDuration = TimeSpan.FromMilliseconds(Math.Max(0.0, observedIdleMs));
        double? cpuLoad = CpuLoad;
        string mode = performanceMode;
        policy = Decide(pressure, active, battery, gpuStressed: false, idleDuration, cpuLoad, mode).Work;
        pendingInference = stressed => Decide(pressure, active, battery, stressed, idleDuration, cpuLoad, mode).Inference;
        workerCpuPercent = DecideWorkerCpuPercent(pressure, active, battery, idleDuration, performanceMode);
    }

    public async Task WaitAsync(CancellationToken token)
    {
        await ForegroundUse.WaitAsync(token).ConfigureAwait(false);
        var current = Policy;
        if (current.DelayMilliseconds > 0)
        {
            await Task.Delay(current.DelayMilliseconds, token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
    }

    /// <summary>The pause before an inference batch, from <see cref="InferencePolicy"/>.</summary>
    public async Task WaitForInferenceAsync(CancellationToken token)
    {
        var current = InferencePolicy;
        if (current.DelayMilliseconds > 0)
        {
            await Task.Delay(current.DelayMilliseconds, token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
    }

    double ReserveIoWaitMilliseconds(long bytes, bool writing)
    {
        if (bytes <= 0)
        {
            return 0;
        }
        long deadline;
        lock (gate)
        {
            if (policyProvider is not null)
            {
                policy = policyProvider();
            }
            else
            {
                Sample();
            }
            long now = Stopwatch.GetTimestamp();
            long rate = writing ? policy.WriteBytesPerSecond : policy.ReadBytesPerSecond;
            if (rate <= 0)
            {
                throw new InvalidOperationException("El presupuesto de E/S debe ser positivo.");
            }
            ref long cursor = ref (writing ? ref writeAt : ref readAt);
            // At most 250 ms of accumulated credit; large files cannot burst without bound.
            cursor = Math.Max(cursor, now - Stopwatch.Frequency / 4);
            deadline = cursor;
            cursor = checked(cursor + (long)(bytes * (double)Stopwatch.Frequency / rate));
        }
        return (deadline - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency;
    }

    public void PaceIo(long bytes, bool writing, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        double wait = ReserveIoWaitMilliseconds(bytes, writing);
        if (wait > 0)
        {
            var delay = TimeSpan.FromMilliseconds(wait);
            // Avoid materializing a kernel WaitHandle when cancellation cannot occur.
            if (!token.CanBeCanceled)
            {
                Thread.Sleep(delay);
            }
            else if (token.WaitHandle.WaitOne(delay))
            {
                token.ThrowIfCancellationRequested();
            }
        }
        token.ThrowIfCancellationRequested();
    }

    public async Task PaceIoAsync(long bytes, bool writing, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        double wait = ReserveIoWaitMilliseconds(bytes, writing);
        if (wait > 0)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(wait), token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
    }

    [StructLayout(LayoutKind.Sequential)] struct PowerStatus { public byte Ac, Battery, Percent, Flag; public uint Life, Full; }
    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size, Tick; }
    [StructLayout(LayoutKind.Sequential)] struct MemoryStatus { public uint Length, Load; public ulong Total, Available, PageTotal, PageAvailable, VirtualTotal, VirtualAvailable, Extended; }
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
}
