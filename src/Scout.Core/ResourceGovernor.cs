using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Scout.Core;

public sealed record ResourcePolicy(int BackgroundParallelism, int BatchSize, long ReadBytesPerSecond, long WriteBytesPerSecond, int DelayMilliseconds, string Reason);

/// <summary>One process-wide background policy. Reservations bound Scout's own I/O,
/// not other applications or physical device traffic. No forced cache flushes.</summary>
public sealed class ResourceGovernor
{
    public const int IdleInferenceBatchSize = 8;
    public const int StressedDelayMilliseconds = 150;
    public const int YieldingDelayMilliseconds = 40;
    public const long StressedReadBytesPerSecond = 4 * 1024 * 1024;
    public const long StressedWriteBytesPerSecond = 1024 * 1024;
    public const long YieldingReadBytesPerSecond = 8 * 1024 * 1024;
    public const long YieldingWriteBytesPerSecond = 2 * 1024 * 1024;
    public const long IdleReadBytesPerSecond = 96 * 1024 * 1024;
    public const long IdleWriteBytesPerSecond = 24 * 1024 * 1024;
    public const long DefaultPayloadBudgetBytes = 64L * 1024 * 1024;
    public const long MinPayloadBudgetBytes = 1024L * 1024;
    public const long MaxPayloadBudgetBytes = 512L * 1024 * 1024;
    public const uint HighMemoryLoadPercent = 85;
    public const ulong MinimumAvailableMemoryBytes = 512UL * 1024 * 1024;
    public const double HighCpuLoadThreshold = 0.85;
    public const int MinIdleParallelism = 2;
    public const int MaxIdleParallelism = 4;
    public static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(2);
    public const uint ActiveInputWindowMilliseconds = 2000;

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

    long lastSample, lastInput, readAt, writeAt;
    ulong previousIdle, previousTotal;
    bool computePressure;
    public double? CpuLoad { get; private set; }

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

    ResourcePolicy policy = new(1, 1, YieldingReadBytesPerSecond, YieldingWriteBytesPerSecond, YieldingDelayMilliseconds, "Sin muestra; conservador");
    ResourcePolicy inferencePolicy = new(1, 1, YieldingReadBytesPerSecond, YieldingWriteBytesPerSecond, YieldingDelayMilliseconds, "Sin muestra; conservador");

    /// <summary>CPU and disk work: file reading, extraction, hashing, OCR. Yields to any
    /// keyboard or mouse input.</summary>
    public ResourcePolicy Policy { get { lock (gate) { if (policyProvider is not null) return policyProvider(); Sample(); return policy; } } }

    /// <summary>Embedding inference on the GPU. Keyboard and mouse input do not slow it:
    /// it yields to a GPU another program genuinely loads, to memory, CPU or Scout's own
    /// resource-budget pressure, and on battery.</summary>
    public ResourcePolicy InferencePolicy { get { lock (gate) { if (policyProvider is not null) return policyProvider(); Sample(); return inferencePolicy; } } }

    readonly Func<bool> gpuStressed = () => GpuContention.Process.Stressed;

    /// <summary>The two policies for one observation. Pure, so the rule is tested apart
    /// from the machine it runs on.</summary>
    public static (ResourcePolicy Work, ResourcePolicy Inference) Decide(bool pressure, bool active, bool battery, bool gpuStressed)
    {
        var stressed = new ResourcePolicy(1, 1, StressedReadBytesPerSecond, StressedWriteBytesPerSecond, StressedDelayMilliseconds, "Presión de CPU/memoria/GPU observada");
        var yielding = new ResourcePolicy(1, 1, YieldingReadBytesPerSecond, YieldingWriteBytesPerSecond, YieldingDelayMilliseconds, battery ? "Batería/energía desconocida" : "Usuario activo");
        var free = new ResourcePolicy(IdleParallelism, IdleInferenceBatchSize, IdleReadBytesPerSecond, IdleWriteBytesPerSecond, 0, "Corriente y equipo libre");
        var work = pressure ? stressed : active || battery ? yielding : free;
        var inference = pressure ? stressed
            : gpuStressed ? stressed with { Reason = "GPU ocupada por otro programa" }
            : battery ? yielding
            : active ? free with { Reason = "Usuario activo · GPU libre" }
            : free;
        return (work, inference);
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
            lastInput = Stopwatch.GetTimestamp();
            lastSample = 0;
        }
    }

    void Sample()
    {
        long now = Stopwatch.GetTimestamp();
        if (lastSample != 0 && Stopwatch.GetElapsedTime(lastSample, now) < SampleInterval)
        {
            return;
        }
        lastSample = now;
        bool active = lastInput != 0 && Stopwatch.GetElapsedTime(lastInput, now) < SampleInterval;
        bool battery = true, pressure = computePressure;
        if (OperatingSystem.IsWindows())
        {
            if (GetSystemPowerStatus(out var power))
            {
                battery = power.Ac != 1;
            }
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            if (GlobalMemoryStatusEx(ref memory))
            {
                availableMemoryBytes = (long)Math.Min(memory.Available, (ulong)long.MaxValue);
                pressure |= memory.Load >= HighMemoryLoadPercent || memory.Available < MinimumAvailableMemoryBytes;
            }
            if (GetSystemTimes(out ulong idle, out ulong kernel, out ulong user))
            {
                ulong total = kernel + user;
                if (previousTotal != 0 && total > previousTotal && idle >= previousIdle)
                {
                    CpuLoad = Math.Clamp(1 - (idle - previousIdle) / (double)(total - previousTotal), 0, 1);
                    pressure |= CpuLoad > HighCpuLoadThreshold;
                }
                previousIdle = idle;
                previousTotal = total;
            }
            var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
            if (GetLastInputInfo(ref input))
            {
                active |= unchecked((uint)Environment.TickCount - input.Tick) < ActiveInputWindowMilliseconds;
            }
        }
        (policy, inferencePolicy) = Decide(pressure, active, battery, gpuStressed());
    }

    public async Task WaitAsync(CancellationToken token)
    {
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
