using Scout.Core;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Threading;
using System.Windows.Interop;
using System.Windows;
using System.Windows.Threading;
using System;

namespace Scout;

public partial class MainWindow
{
    readonly BackendActivityScope backendActivities=new();
}

internal sealed class SemanticQuantumYieldException:Scout.Core.MediaQuantumYieldException {}
public partial class MainWindow
{
    async Task WaitForMediaTurn(CancellationToken token,Action? check=null)
    {
        await WaitForIndexTurn(token,check,yieldOnPause:true);
        token.ThrowIfCancellationRequested();
        if(semanticPaused||semanticSuspended)throw new SemanticQuantumYieldException();
    }
}

public partial class MainWindow
{
    readonly object semanticProgressGate=new();
    void RecordSemanticProgress(Action update)
    {
        lock(semanticProgressGate)update();
    }
    void RecordSemanticProgressAndStatus(Action update)
    {
        lock(semanticProgressGate)update();
        QueueBackgroundStatusUpdate();
    }
    // These adapters marshal only UI ownership. Physical execution stays awaited
    // on a worker, including its synchronous prefix and every durable checkpoint.
    void SemanticUi(Action action){if(Dispatcher.CheckAccess())action();else Dispatcher.Invoke(action);}
    T SemanticUi<T>(Func<T> read)=>Dispatcher.CheckAccess()?read():Dispatcher.Invoke(read);
    Task SemanticUiAsync(Func<Task> action)=>Dispatcher.CheckAccess()?action():Dispatcher.InvokeAsync(action).Task.Unwrap();
    Task<T> SemanticUiAsync<T>(Func<Task<T>> action)=>Dispatcher.CheckAccess()?action():Dispatcher.InvokeAsync(action).Task.Unwrap();
    internal static Task<DurableWorkGraph> OpenSemanticGraphAsync(string path,CancellationToken token)=>Task.Run(()=>new DurableWorkGraph(path),token);
    internal static Task<TextUnitOutcome> ExecuteTextUnitAsync(TextUnitExecutor executor,WorkDispatch selected,bool continuing,SemanticDocumentOptions options,SemanticDocumentHost host,CancellationToken token)
        =>Task.Run(()=>executor.RunAsync(selected,continuing,options,host,token),token);
}

/// <param name="ShowsScout">The action reports progress in Scout's window, so the tray opens it first.</param>
internal readonly record struct SemanticControl(UiString Label,string Icon,Action Run,bool ShowsScout=false);

public partial class MainWindow
{
    /// <summary>
    /// Semantic indexing controls for the current state. The action panel and the tray
    /// menu both list exactly these, so neither offers to cancel work that is not running
    /// or to start work that already is.
    /// </summary>
    IEnumerable<SemanticControl> SemanticControls()
    {
        if(!settings.SemanticEnabled)yield break;
        if(!semanticBusy)yield return new(UiStrings.TraySemanticIndex,"BrainIcon",async()=>await IndexSemantic(),ShowsScout:true);
        else
        {
            yield return new(semanticPaused?UiStrings.MenuResumeSemantic:UiStrings.MenuPauseSemantic,semanticPaused?"PlayIcon":"PauseIcon",ToggleSemanticPause);
            yield return new(UiStrings.TrayCancelSemantic,"StopIcon",StopSemanticIndexing);
        }
        if(!semanticBusy&&!queryBusy&&semanticWorker is not null)
            yield return new(UiStrings.TrayReleaseModel,"MemoryIcon",()=>{ReleaseWorker();NotifyDone(UiText.Get(UiStrings.ModelReleased));});
    }
}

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
    static readonly TimeSpan VisibleAppRefresh=TimeSpan.FromSeconds(2),HiddenAppRefresh=TimeSpan.FromSeconds(20);
    void ApplyTimerCadence()
    {
        if(exiting)return;
        bool visible=IsVisible;
        Retime(fileChangesTimer,visible?VisibleFileChanges:HiddenFileChanges);
        Retime(updateTimer,visible?VisibleUpdates:HiddenUpdates);
        Retime(runningTimer,visible?VisibleRunning:HiddenRunning);
        Retime(appTimer,visible?VisibleAppRefresh:HiddenAppRefresh);
    }
    /// <summary>Pieces of files and update packages an abrupt end left in the temporary folder.
    /// Once per session, off the interface and after the start has settled.</summary>
    void SweepTemporaryLeftovers()
    {
        var token=ntfsAccessLifetime.Token;
        Task.Run(async()=>
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(2),token);
                using var self=System.Diagnostics.Process.GetCurrentProcess();
                TemporaryLeftovers.Sweep(System.IO.Path.GetTempPath(),self.StartTime.ToUniversalTime(),DateTime.UtcNow,token);
            }
            catch(OperationCanceledException){}
        }).Observe("startup-temporary-sweep");
    }
    // Changing Interval restarts a running timer; only touch it when it differs.
    static void Retime(DispatcherTimer timer,TimeSpan interval){if(timer.Interval!=interval)timer.Interval=interval;}
}

/// <summary>Measures window freezes. A background thread posts a no-op to the window's
/// message loop every half second and waits for it; a beat that runs more than 1.5 s late is
/// a freeze the user saw. Freezes appear on the status page and are recorded (class only)
/// in the failure log, so a report of "the window froze" can be checked afterwards.</summary>
public partial class MainWindow
{
    readonly UiStallMonitor uiStalls = new();
    int uiStallMonitorStarted;

    FrameLog? frameLog;
    FrameLog Frames => frameLog ??= new(() => (
        LevelPanel.IsVisible ? "level" : internalPageOpen ? "page" : actionPanelOpen ? "actions" : webVisible ? "web" : previewOpen ? "preview"
            : widgetsPanel is not null ? "widgets" : IslandsInMotion ? "motion" : compact ? "bar" : PreviewHost.IsVisible ? "results-beside" : "results",
        (semanticBusy ? FrameLoad.Meaning : 0) | (indexingBusy || applyingFileChanges ? FrameLoad.Files : 0) | (queryBusy ? FrameLoad.Query : 0)
            | (IsDictationActive ? FrameLoad.Dictation : 0) | (refreshingApps ? FrameLoad.Apps : 0) | (framesOnBattery ? FrameLoad.Battery : 0)));
    bool framesOnBattery;

    /// <summary>Frames are only looked at while somebody uses the window, so at rest nothing is drawn for it.</summary>
    void FollowFrames()
    {
        bool inUse = IsVisible && !exiting && ForegroundUse.SinceInput < TimeSpan.FromSeconds(1);
        if (inUse) framesOnBattery = SystemParameters.PowerLineStatus == PowerLineStatus.Offline;
        Frames.Follow(inUse, IsVisible && !exiting);
    }

    void StartUiStallMonitor()
    {
        if (Interlocked.Exchange(ref uiStallMonitorStarted, 1) != 0) return;
        var dispatcher = Dispatcher;
        uint uiOsThreadId = UiThreadSampler.CurrentOsThreadId();
        // Store categories only. The worker never reads WPF properties or records input.
        string lastContext="startup";
        var thread = new Thread(() =>
        {
            using var ran = new ManualResetEventSlim();
            var samples = new List<UiStallSample>(UiStallSampleFormatter.MaxSamples);
            while (!dispatcher.HasShutdownStarted && !exiting)
            {
                if (systemResume.IsSuspended)
                {
                    Thread.Sleep(500);
                    continue;
                }
                ran.Reset();
                samples.Clear();
                long beatEpoch = systemResume.Epoch;
                var pauseAtPost=GC.GetTotalPauseDuration();
                string atPost=lastContext;
                long postedTicks = Stopwatch.GetTimestamp();
                long ranTicks = postedTicks;
                DateTime ranAt = default;
                try
                {
                    // Normal (9) sits above Render (7) so continuous 144 Hz rendering does not starve the probe,
                    // while any real UI-thread block still delays the beat identically.
                    dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                    {
                        ranTicks = Stopwatch.GetTimestamp();
                        lastContext=!IsVisible?"hidden":internalPageOpen?"page":actionPanelOpen?"actions":
                            IslandsInMotion?"motion":queryBusy?"search":refreshingApps?"app-scan":compact?"compact":"results";
                        FollowFrames();
                        ranAt = DateTime.Now;
                        ran.Set();
                    }));
                }
                catch (InvalidOperationException) { return; }
                // Wait for this beat before the next, so one long freeze counts once.
                // While stalled (>= 500 ms), capture bounded module+offset samples off-thread.
                while (!ran.Wait(500))
                {
                    if (dispatcher.HasShutdownStarted || exiting) return;
                    if (!systemResume.IsSuspended && samples.Count < UiStallSampleFormatter.MaxSamples)
                    {
                        long elapsedSoFarMs = (long)Stopwatch.GetElapsedTime(postedTicks).TotalMilliseconds;
                        if (UiThreadSampler.TrySample(uiOsThreadId, elapsedSoFarMs) is { } sample)
                            samples.Add(sample);
                    }
                }
                if (!exiting && systemResume.ShouldObserveBeat(beatEpoch))
                {
                    var elapsed = Stopwatch.GetElapsedTime(postedTicks, ranTicks);
                    searchTelemetry.RecordUiBeat(elapsed.TotalMilliseconds);
                    if (uiStalls.Observe(ranAt - elapsed, ranAt) is { } stall)
                        FailureLog.Record(
                            new TimeoutException("ui-stall"),
                            "ui-stall",
                            component: "ui-loop",
                            stateTransition: $"stall-{atPost}-{lastContext}-gc{(long)(GC.GetTotalPauseDuration()-pauseAtPost).TotalMilliseconds}",
                            elapsedMs: (long)Math.Round(stall.Duration.TotalMilliseconds),
                            stackOverride: UiStallSampleFormatter.Format(uiOsThreadId, samples));
                }
                Thread.Sleep(500);
            }
        }) { IsBackground = true, Name = "Scout UI responsiveness", Priority = ThreadPriority.BelowNormal };
        thread.Start();
    }
}

public partial class MainWindow
{
    int watcherUiQueued;
    long watcherChangeTicks;
    void QueueWatcherChange(string root,string? path,bool contentChanged=false)
    {
        // Preserve every durable event. Only the UI debounce notification is
        // coalesced; extraction/copy storms must not flood the input dispatcher.
        if(path is not null)QueueJournalChange(root,path,contentChanged);else QueueJournalGap(root,"watcher-overflow");
        if(path is not null&&changeJournal is null)changedPaths[path]=0;
        Interlocked.Exchange(ref watcherChangeTicks,DateTime.UtcNow.Ticks);
        if(Interlocked.CompareExchange(ref watcherUiQueued,1,0)!=0)return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>
        {
            Interlocked.Exchange(ref watcherUiQueued,0);
            if(exiting)return;
            changedAt=new DateTime(Interlocked.Read(ref watcherChangeTicks),DateTimeKind.Utc);
            if(changeJournal is null)Interlocked.Exchange(ref dirty,1);
        }));
    }
}

/// <summary>Start at sign-in without a frame on screen. "--background" used to
/// Show() the window and hide it again in Loaded, which painted a visible flash
/// at sign-in. The window handle is all the hidden launcher needs (hotkeys, tray,
/// keyboard hooks, the activation event): create it, initialize the backend once,
/// defer heavy maintenance for the startup grace window, and let the first real
/// ShowScout() run Loaded for the visual tree.</summary>
public partial class MainWindow
{
    readonly BackgroundBootGracePolicy backgroundBootGrace=new();
    readonly SystemResumeGracePolicy systemResume=new();
    SuspendResumeNotification? systemPowerNotification;
    int systemResumeUiQueued;
    bool initializationStarted,startedHidden;
    void ArmBackgroundBootGrace()=>backgroundBootGrace.Arm();
    void CancelBackgroundBootGrace()=>backgroundBootGrace.Cancel();
    void RegisterSystemPowerNotification()
    {
        if(systemPowerNotification is not null||exiting)return;
        systemPowerNotification=SuspendResumeNotification.Register(OnSystemPowerChanged);
    }
    void UnregisterSystemPowerNotification()
    {
        var registration=Interlocked.Exchange(ref systemPowerNotification,null);
        registration?.Dispose();
    }
    void OnSystemPowerChanged(bool suspended)
    {
        if(exiting)return;
        if(suspended)
        {
            systemResume.OnSuspend();
            return;
        }
        systemResume.OnResume();
        RefreshKeyBridgeWatchdogOnResume();
        if(Interlocked.CompareExchange(ref systemResumeUiQueued,1,0)!=0)return;
        var dispatcher=Dispatcher;
        if(dispatcher.HasShutdownStarted)return;
        try
        {
            dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>
            {
                Interlocked.Exchange(ref systemResumeUiQueued,0);
                if(exiting)return;
                RefreshKeyBridgeOnUiResume();
            }));
        }
        catch(InvalidOperationException){Interlocked.Exchange(ref systemResumeUiQueued,0);}
    }
    Task StartInitializationOnce()
    {
        if(initializationStarted)return Task.CompletedTask;
        initializationStarted=true;
        return InitializeAfterFirstFrame();
    }
    internal Task StartHidden()
    {
        // SourceInitialized registers hotkeys and the window hook on this handle.
        new WindowInteropHelper(this).EnsureHandle();
        // Saved bounds apply now, while hidden. Loaded runs only after the first
        // ShowScout() has already moved the window to the preferred monitor, so
        // restoring there would send it back to the saved one.
        startedHidden=true;ArmBackgroundBootGrace();RestoreWindow();
        EnsureMode();UpdateRoots();
        return ManualInitialization?Task.CompletedTask:StartInitializationOnce();
    }
}
