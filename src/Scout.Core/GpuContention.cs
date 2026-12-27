using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Scout.Core;

/// <summary>
/// How busy the GPU is with other programs' work, from Windows' "GPU Engine" counters.
/// Scout's own embedding inference keeps running while the user types or browses; it
/// yields only when another program genuinely loads the 3D or compute engines (a game,
/// a render, another model). Sampling runs on its own timer so no caller waits for it.
/// Windows lists hundreds of counters per sample, so the timer runs only while somebody
/// reads the load: it stops after half a minute without readers and the next one starts it.
/// </summary>
public sealed partial class GpuContention : IDisposable
{
    /// <summary>Load on one engine, summed over other processes, from which Scout yields.</summary>
    public const double StressThreshold = 60;
    static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    /// <summary>Time without readers after which sampling stops.</summary>
    public static readonly TimeSpan UnreadLimit = TimeSpan.FromSeconds(30);
    /// <summary>Windows gives a finished program's number to a new one: what is known about
    /// each number is looked up again after this many samples (half a minute).</summary>
    const int ProcessMemorySamples = 15;

    public static GpuContention Process { get; } = new();

    readonly object gate = new();
    readonly Dictionary<int, bool> ownProcess = [];
    readonly int self = Environment.ProcessId;
    Timer? timer;
    IntPtr query, counter;
    bool unavailable, starting;
    double? externalLoad;
    long lastRead;
    int samples;

    /// <summary>Highest summed load of another program on one 3D or compute engine, in
    /// percent; null until a sample exists or where the counters are unavailable. The first
    /// reads after a stop get the last load known, until the next sample a moment later.</summary>
    public double? ExternalLoad
    {
        get
        {
            Volatile.Write(ref lastRead, Environment.TickCount64);
            Start();
            lock (gate) return externalLoad;
        }
    }

    /// <summary>True while the counters are open and sampled.</summary>
    public bool Sampling { get { lock (gate) return timer is not null; } }

    /// <summary>Whether sampling goes on, given the time since the last read.</summary>
    public static bool KeepSampling(TimeSpan sinceLastRead) => sinceLastRead < UnreadLimit;

    /// <summary>True only on a measured load: an unknown GPU never reads as stressed.</summary>
    public bool Stressed => ExternalLoad >= StressThreshold;

    /// <summary>Sums engine utilization per physical engine over processes that are not
    /// Scout and returns the busiest 3D or compute engine. Other engine types (video
    /// decode, copy) do not compete with embedding inference.</summary>
    public static double ExternalEngineLoad(IEnumerable<(string Instance, double Percent)> samples, Func<int, bool> isOwn)
    {
        var engines = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (instance, percent) in samples)
        {
            var match = InstancePattern().Match(instance);
            if (!match.Success || !double.IsFinite(percent) || percent <= 0)
                continue;
            string type = match.Groups["type"].Value;
            if (!type.Equals("3D", StringComparison.OrdinalIgnoreCase) && !type.StartsWith("Compute", StringComparison.OrdinalIgnoreCase))
                continue;
            if (isOwn(int.Parse(match.Groups["pid"].Value)))
                continue;
            string engine = match.Groups["engine"].Value;
            engines[engine] = engines.GetValueOrDefault(engine) + percent;
        }
        return engines.Count == 0 ? 0 : Math.Min(100, engines.Values.Max());
    }

    [GeneratedRegex(@"^pid_(?<pid>\d+)_(?<engine>luid_0x[0-9a-f]+_0x[0-9a-f]+_phys_\d+_eng_\d+)_engtype_(?<type>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstancePattern();

    // Opening the counters takes a few hundred milliseconds; the first reader must not
    // wait for it (the resource governor asks while holding its own lock).
    void Start()
    {
        if (!OperatingSystem.IsWindows())
            return;
        lock (gate)
        {
            if (starting || timer is not null || unavailable)
                return;
            starting = true;
        }
        ThreadPool.QueueUserWorkItem(_ => Open());
    }

    void Open()
    {
        IntPtr opened = IntPtr.Zero, added = IntPtr.Zero;
        bool ok = PdhOpenQueryW(null, IntPtr.Zero, out opened) == 0
            && PdhAddEnglishCounterW(opened, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out added) == 0
            && PdhCollectQueryData(opened) == 0;
        lock (gate)
        {
            starting = false;
            if (!ok)
            {
                unavailable = true;
                if (opened != IntPtr.Zero) PdhCloseQuery(opened);
                return;
            }
            query = opened;
            counter = added;
            timer = new Timer(_ => Sample(), null, Interval, Interval);
        }
    }

    void Sample()
    {
        double? load = null;
        try
        {
            lock (gate)
            {
                if (query != IntPtr.Zero && !KeepSampling(TimeSpan.FromMilliseconds(Environment.TickCount64 - Volatile.Read(ref lastRead))))
                    Stop();
                if (query == IntPtr.Zero || PdhCollectQueryData(query) != 0)
                    return;
                if (++samples % ProcessMemorySamples == 0) ownProcess.Clear();
            }
            load = ExternalEngineLoad(ReadInstances(), IsOwn);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or OverflowException) { }
        lock (gate) externalLoad = load;
    }

    // Rate counters return one formatted value per "pid_..._engtype_..." instance.
    List<(string, double)> ReadInstances()
    {
        const uint DoubleFormat = 0x00000200, MoreData = 0x800007D2;
        uint bytes = 0, count = 0;
        uint status = PdhGetFormattedCounterArrayW(counter, DoubleFormat, ref bytes, out count, IntPtr.Zero);
        var result = new List<(string, double)>();
        if (status != MoreData || bytes == 0)
            return result;
        IntPtr buffer = Marshal.AllocHGlobal((int)bytes);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, DoubleFormat, ref bytes, out count, buffer) != 0)
                return result;
            int size = Marshal.SizeOf<CounterItem>();
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<CounterItem>(buffer + i * size);
                if (item.Status == 0 && Marshal.PtrToStringUni(item.Name) is { } name)
                    result.Add((name, item.Value));
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return result;
    }

    bool IsOwn(int pid)
    {
        if (pid == self)
            return true;
        lock (gate)
        {
            if (ownProcess.TryGetValue(pid, out bool own))
                return own;
        }
        bool scout;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            scout = process.ProcessName.Equals("Scout", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { scout = false; }
        lock (gate)
        {
            if (ownProcess.Count > 4096) ownProcess.Clear();
            ownProcess[pid] = scout;
        }
        return scout;
    }

    public void Dispose()
    {
        lock (gate) Stop();
    }

    // Under the gate.
    void Stop()
    {
        timer?.Dispose();
        timer = null;
        if (query != IntPtr.Zero) PdhCloseQuery(query);
        query = IntPtr.Zero;
        ownProcess.Clear();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CounterItem
    {
        public IntPtr Name;
        public uint Status;
        public double Value;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bytes, out uint count, IntPtr items);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);
}
