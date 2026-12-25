using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Threading;

namespace Scout.Glass;

/// <summary>
/// Lets WPF keep up with a fast screen while something moves. After a frame WPF waits for the next refresh with an
/// ordinary window timer: it asks for a few milliseconds and Windows wakes it after ten to sixteen, so a 144 Hz screen
/// gets about half its frames. While active, a precise timer runs that same expiry when it is really due.
/// If a future WPF changes inside, this turns itself off and the wait is the ordinary one.
/// </summary>
internal sealed class FramePacer
{
    const uint CreateWaitableTimerHighResolution = 0x00000002;
    const uint TimerAllAccess = 0x001F0003;

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetWaitableTimer(IntPtr timer, in long dueTime, int period, IntPtr completion, IntPtr argument, [MarshalAs(UnmanagedType.Bool)] bool resume);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CloseHandle(IntPtr handle);

    static FramePacer? shared;
    static bool probed;
    static int users;

    readonly Dispatcher dispatcher;
    readonly DispatcherTimer refresh;
    readonly EventHandler expire;
    readonly Action expireIfDue;
    volatile int round; // a new number retires the previous watcher
    int pending;

    FramePacer(Dispatcher dispatcher, DispatcherTimer refresh, EventHandler expire)
    {
        this.dispatcher = dispatcher;
        this.refresh = refresh;
        this.expire = expire;
        expireIfDue = ExpireIfDue;
    }

    /// <summary>Keeps precise pacing on until the result is disposed. Call it on the interface thread.</summary>
    public static IDisposable? Hold()
    {
        if (!probed)
        {
            probed = true;
            shared = Probe();
        }
        if (shared is null) return null;
        if (users++ == 0) shared.Start();
        return new Lease();
    }

    internal static bool IsAvailable => (shared ??= Probe()) is not null;

    static FramePacer? Probe()
    {
        try
        {
            const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
            var type = typeof(CompositionTarget).Assembly.GetType("System.Windows.Media.MediaContext");
            var dispatcher = Dispatcher.CurrentDispatcher;
            var context = type?.GetMethod("From", Any, [typeof(Dispatcher)])?.Invoke(null, [dispatcher]);
            var timer = type?.GetField("_estimatedNextVSyncTimer", Any)?.GetValue(context) as DispatcherTimer;
            var handler = type?.GetMethod("EstimatedNextVSyncTimeExpired", Any, [typeof(object), typeof(EventArgs)]);
            if (context is null || timer is null || handler is null) return null;
            return new FramePacer(dispatcher, timer, handler.CreateDelegate<EventHandler>(context));
        }
        catch (Exception ex) when (ex is TargetInvocationException or ArgumentException or MemberAccessException or AmbiguousMatchException or InvalidOperationException)
        {
            return null;
        }
    }

    void Start()
    {
        int mine = ++round;
        new Thread(() => Watch(mine)) { IsBackground = true, Name = "Scout frame pacer", Priority = ThreadPriority.AboveNormal }.Start();
    }

    // Wakes about once per millisecond, and only while something is moving.
    void Watch(int mine)
    {
        IntPtr timer = CreateWaitableTimerExW(IntPtr.Zero, null, CreateWaitableTimerHighResolution, TimerAllAccess);
        if (timer == IntPtr.Zero) return; // before Windows 10 1803
        try
        {
            while (round == mine && !dispatcher.HasShutdownStarted)
            {
                if (Volatile.Read(ref pending) == 0 && IsDue())
                {
                    Volatile.Write(ref pending, 1);
                    dispatcher.BeginInvoke(DispatcherPriority.Render, expireIfDue);
                }
                long due = -10_000; // 1 ms, relative
                if (!SetWaitableTimer(timer, in due, 0, IntPtr.Zero, IntPtr.Zero, false)) return;
                WaitForSingleObject(timer, 20);
            }
        }
        finally
        {
            CloseHandle(timer);
        }
    }

    bool IsDue() => refresh.IsEnabled && refresh.Tag is long due && due <= Now;

    // WPF keeps this time in 100 ns units of the performance counter.
    static long Now => (long)(Stopwatch.GetTimestamp() * (10_000_000.0 / Stopwatch.Frequency));

    void ExpireIfDue()
    {
        Volatile.Write(ref pending, 0);
        if (IsDue()) expire(refresh, EventArgs.Empty);
    }

    void Stop() => round++;

    sealed class Lease : IDisposable
    {
        bool released;
        public void Dispose()
        {
            if (released) return;
            released = true;
            if (--users == 0) shared?.Stop();
        }
    }
}
