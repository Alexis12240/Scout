using System;
using System.Windows.Threading;
namespace Scout;

/// <summary>Timer cadence while Scout is hidden. The launcher spends most of its
/// life hidden; polling the change journal every 300 ms, kicking seven
/// maintenance checks every second and sampling running apps every 2 s there
/// kept the process awake for nothing. Hidden, change detection stays on (a few
/// seconds of latency; the NTFS pump itself polls at most every 5 s), maintenance
/// still advances, and model retirement still runs. Visible, the original
/// cadence returns at once.</summary>
public partial class MainWindow
{
    static readonly TimeSpan VisibleFileChanges=TimeSpan.FromMilliseconds(300),HiddenFileChanges=TimeSpan.FromSeconds(2);
    static readonly TimeSpan VisibleUpdates=TimeSpan.FromSeconds(1),HiddenUpdates=TimeSpan.FromSeconds(5);
    static readonly TimeSpan VisibleRunning=TimeSpan.FromSeconds(2),HiddenRunning=TimeSpan.FromSeconds(15);
    void ApplyTimerCadence()
    {
        if(exiting)return;
        bool visible=IsVisible;
        Retime(fileChangesTimer,visible?VisibleFileChanges:HiddenFileChanges);
        Retime(updateTimer,visible?VisibleUpdates:HiddenUpdates);
        Retime(runningTimer,visible?VisibleRunning:HiddenRunning);
    }
    // Changing Interval restarts a running timer; only touch it when it differs.
    static void Retime(DispatcherTimer timer,TimeSpan interval){if(timer.Interval!=interval)timer.Interval=interval;}
}
