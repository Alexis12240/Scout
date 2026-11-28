using System;
using System.Threading;
using System.Windows.Threading;
using Scout.Core;
namespace Scout;

/// <summary>Measures window freezes. A background thread posts a no-op to the window's
/// message loop every half second and waits for it; a beat that runs more than 1.5 s late is
/// a freeze the user saw. Freezes appear on the status page and are recorded (class only)
/// in the failure log, so a report of "the window froze" can be checked afterwards.</summary>
public partial class MainWindow
{
    readonly UiStallMonitor uiStalls = new();
    int uiStallMonitorStarted;

    void StartUiStallMonitor()
    {
        if (Interlocked.Exchange(ref uiStallMonitorStarted, 1) != 0) return;
        var dispatcher = Dispatcher;
        var thread = new Thread(() =>
        {
            using var ran = new ManualResetEventSlim();
            while (!dispatcher.HasShutdownStarted)
            {
                ran.Reset();
                var posted = DateTime.Now;
                DateTime ranAt = default;
                try { dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { ranAt = DateTime.Now; ran.Set(); })); }
                catch (InvalidOperationException) { return; }
                // Wait for this beat before the next, so one long freeze counts once.
                while (!ran.Wait(1000)) if (dispatcher.HasShutdownStarted) return;
                if (uiStalls.Observe(posted, ranAt) is { } stall)
                    FailureLog.Record(new TimeoutException("ui-stall"), "ui-stall");
                Thread.Sleep(500);
            }
        }) { IsBackground = true, Name = "Scout UI responsiveness", Priority = ThreadPriority.BelowNormal };
        thread.Start();
    }
}
