using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Scout.Core;

public sealed record ResourcePolicy(int BackgroundParallelism, int BatchSize, long ReadBytesPerSecond, long WriteBytesPerSecond, int DelayMilliseconds, string Reason);

/// <summary>One process-wide background policy. Reservations bound Scout's own I/O,
/// not other applications or physical device traffic. No forced cache flushes.</summary>
public sealed class ResourceGovernor
{
    public static ResourceGovernor Process { get; } = new();
    readonly object gate = new();
    long lastSample, lastInput, readAt, writeAt;
    ulong previousIdle, previousTotal;
    bool computePressure;
    public double? CpuLoad { get; private set; }
    public void ObserveComputePressure(bool pressure) { lock (gate) { computePressure = pressure; } }
    ResourcePolicy policy = new(1, 1, 8 * 1024 * 1024, 2 * 1024 * 1024, 40, "Sin muestra; conservador");
    public ResourcePolicy Policy { get { lock (gate) { Sample(); return policy; } } }
    public void NotifyInput() => Interlocked.Exchange(ref lastInput, Stopwatch.GetTimestamp());
    void Sample()
    {
        long now = Stopwatch.GetTimestamp();
        if (lastSample != 0 && Stopwatch.GetElapsedTime(lastSample, now) < TimeSpan.FromSeconds(2)) return;
        lastSample = now;
        bool active = lastInput != 0 && Stopwatch.GetElapsedTime(lastInput, now) < TimeSpan.FromSeconds(2);
        bool battery = true, pressure = computePressure;
        if (OperatingSystem.IsWindows())
        {
            if (GetSystemPowerStatus(out var power)) battery = power.Ac != 1;
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            if (GlobalMemoryStatusEx(ref memory)) pressure |= memory.Load >= 85 || memory.Available < 512UL * 1024 * 1024;
            if (GetSystemTimes(out ulong idle, out ulong kernel, out ulong user))
            {
                ulong total = kernel + user;
                if (previousTotal != 0 && total > previousTotal && idle >= previousIdle)
                { CpuLoad = Math.Clamp(1 - (idle - previousIdle) / (double)(total - previousTotal), 0, 1); pressure |= CpuLoad > .85; }
                previousIdle = idle; previousTotal = total;
            }
            var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
            if (GetLastInputInfo(ref input)) active |= unchecked((uint)Environment.TickCount - input.Tick) < 2000;
        }
        policy = pressure ? new(1, 1, 4 * 1024 * 1024, 1024 * 1024, 150, "Presión de CPU/memoria/GPU observada") :
            active || battery ? new(1, 1, 8 * 1024 * 1024, 2 * 1024 * 1024, 40, battery ? "Batería/energía desconocida" : "Usuario activo") :
            new(2, 8, 32 * 1024 * 1024, 8 * 1024 * 1024, 0, "Corriente y equipo libre");
    }
    public async Task WaitAsync(CancellationToken token)
    {
        var current = Policy;
        if (current.DelayMilliseconds > 0) await Task.Delay(current.DelayMilliseconds, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
    }
    public void PaceIo(long bytes, bool writing, CancellationToken token)
    {
        if (bytes <= 0) return; long deadline;
        lock (gate)
        {
            Sample(); long now = Stopwatch.GetTimestamp(); long rate = writing ? policy.WriteBytesPerSecond : policy.ReadBytesPerSecond;
            ref long cursor = ref (writing ? ref writeAt : ref readAt);
            // At most 250 ms of accumulated credit; large files cannot burst without bound.
            cursor = Math.Max(cursor, now - Stopwatch.Frequency / 4);
            deadline = cursor; cursor = checked(cursor + (long)(bytes * (double)Stopwatch.Frequency / rate));
        }
        double wait = (deadline - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency;
        if (wait > 0 && token.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(wait))) token.ThrowIfCancellationRequested();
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
