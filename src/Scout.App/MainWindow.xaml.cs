using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Scout.Core;
using Scout.Glass;
namespace Scout;
public partial class MainWindow : Window
{
    readonly ScoutSettings settings;
    IndexStore store=null!;
    readonly DispatcherTimer searchTimer=new(){Interval=TimeSpan.FromMilliseconds(45)};
    readonly DispatcherTimer updateTimer=new(){Interval=TimeSpan.FromSeconds(1)};
    readonly List<FileSystemWatcher> watchers=[];
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,byte> changedPaths=new(StringComparer.OrdinalIgnoreCase);
    readonly DispatcherTimer fileChangesTimer=new(){Interval=TimeSpan.FromMilliseconds(300)};
    bool applyingFileChanges,startupVisibilityRequested,coldStartPreWarmQueued,coldStartPreWarmed;
    readonly CoordinatorHealthSupervisor coordinatorHealth=new();
    readonly SearchCoordinator searchCoordinator;
    readonly ResultPublisher<ResultItem> results=new(new(h=>h.Hit.Path,h=>h.Group,h=>h.Hit.Kind,(a,b)=>a.Hit==b.Hit&&a.Group==b.Group&&a.Command==b.Command),
        query=>new(new(UiText.Get(UiStrings.SearchGoogle,query),Queries.Google(query),SearchModes.Web,"",HitKinds.Web),ResultGroups.Web));
    readonly LauncherBestMatchRow<ResultItem> bestMatch=new(new(h=>h.Hit,h=>h.Group,h=>h.Command,(h,group)=>new ResultItem(h.Hit,group,h.Command),(cached,current)=>cached.SameState(current)));
    ListCollectionView? visibleResultsView;
    readonly ResultRefreshScheduler resultRefresh=new();
    long previewCardBuilds,backdropApplications;
    readonly SearchTiming searchTiming=new();
    StatusText indexPhase=UiStrings.SavedIndexAvailable;
    bool semanticResultsVisible;
    readonly System.Windows.Forms.NotifyIcon tray;
    System.Drawing.Icon trayIcon;
    List<Hit> apps=[];
    readonly DispatcherTimer runningTimer=new(){Interval=TimeSpan.FromSeconds(2)};
    Dictionary<string,WindowTarget> runningApps=new(StringComparer.OrdinalIgnoreCase);
    bool refreshingRunning;
    CancellationTokenSource? indexing;
    string mode=SearchModes.All;
    long searchRevision;
    bool exiting,indexingBusy,paused,webVisible,interactiveWelcomeChecked,mascotWizardOpen;
    int dirty,indexCount;
    DateTime changedAt=DateTime.UtcNow,lastScan=DateTime.UtcNow,lastMaintenancePoll=DateTime.MinValue;
    HwndSource? source;
    WindowTarget previous;
    WebView2? browser;
    bool manualBrowserZoom;
    const int MaxLiveWebTabs = 3;
    readonly Dictionary<string, WebView2> webTabs = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Task> webTabInits = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> webTabOrder = [];
    string activeWebTabId = "browser";
    HwndOverlayWindow? browserOverlay;
    Task? browserInitialization;
    long browserGeneration;
    string activeWebProfileFolder="WebProfile";
    static readonly TimeSpan WebIdleTeardownDelay=TimeSpan.FromMinutes(3);
    readonly DispatcherTimer webIdleTeardownTimer=new(){Interval=WebIdleTeardownDelay};
    DictationController? dictation;
    ISpeechEnhancer? dictationEnhancer;
    bool dictationEnhancerEnabled;
    long lastDictationLevelTick;
    int dictationLevelQueued;
    float pendingDictationLevel;
    VoiceEnrollmentView? activeVoiceEnrollmentView;
    WakeWordListenerService? wakeWordService;
    ISpeechEnhancer? wakeWordEnhancer;
    readonly SemaphoreSlim wakeVerifyGate=new(1,1);
    System.Diagnostics.Process? wakeVerifyWorker;
    ProcessResourceJob? wakeVerifyJob;
    SystemMediaWidgetService? mediaWidgetService;
    HardwareSliderService? hardwareSliderService;
    bool nowPlayingUserHidden,nowPlayingUserForced;
    DispatcherTimer? nowPlayingWaveTimer;
    System.Windows.Media.ScaleTransform[]? nowPlayingWaveScales;
    readonly double[] nowPlayingWaveCurrent=[0.42,0.78,0.58,0.96,0.66,0.84,0.42];
    static readonly double[] NowPlayingWaveIdle=[0.42,0.78,0.58,0.96,0.66,0.84,0.42];
    static readonly double[] NowPlayingWaveEnvelope=[0.62,0.88,0.76,1.0,0.82,0.92,0.62];
    double nowPlayingWavePhase;
    volatile bool windowVisible,statusDirtyWhileHidden;
    int backgroundStatusQueued;
    SmoothScroll? scroller;
    ScrollViewer? resultsScrollViewer;
    internal bool ManualInitialization {get;set;}
    public MainWindow()
    {
        searchCoordinator=new(coordinatorHealth);
        previous=Native.Capture();
        settings=ScoutSettings.Load();
        UiText.Configure(settings.UILanguage);
        Application.Current.Resources["UseAnimations"]=settings.UseAnimations;
        Resources.MergedDictionaries.Add(ThemePalette.Glass);
        InitializeComponent();PerPixelAlpha.Prepare(this);Language=System.Windows.Markup.XmlLanguage.GetLanguage(UiText.Language);ApplyTypeface();
        ResultItem.OverridePath=null;
        ResultItem.Running=path=>RunningApps.TryMatch(runningApps,ShortcutMetadata.CachedTarget(path),out _);
        QueryBox.PreviewKeyDown+=(_,_)=>pendingSelectAllRevision=0;
        QueryBox.PreviewMouseDown+=(_,_)=>pendingSelectAllRevision=0;
        using(var stream=Application.GetResourceStream(new Uri("pack://application:,,,/Assets/scout.ico"))!.Stream)trayIcon=new System.Drawing.Icon(stream);
        tray=new(){Text="Scout · "+PrimaryShortcut,Icon=trayIcon,Visible=true};
        tray.MouseUp+=(_,e)=>{if(e.Button==System.Windows.Forms.MouseButtons.Right)Dispatcher.BeginInvoke(new Action(ShowTrayMenu));};
        if(!App.SuppressAutomaticStartup)InitializeReleaseUpdates();
        runningTimer.Tick+=async(_,_)=>await RefreshRunning();
        tray.DoubleClick+=(_,_)=>Dispatcher.Invoke(ShowScout);
        searchTimer.Tick+=async(_,_)=>{searchTimer.Stop();
            // Suggestions are requested explicitly with Enter or the arrow keys.
            // Avoid rebuilding an invisible list when the last character is deleted.
            if(compact&&string.IsNullOrWhiteSpace(QueryBox.Text))return;
            await RefreshResults();};
        PrepareNotices();MenuMaterial.Attach();QuietScroll.Attach();
        PrepareFilters();PrepareCompletion();
        fileChangesTimer.Tick+=async(_,_)=>await ApplyFileChanges();
        webIdleTeardownTimer.Tick+=(_,_)=>TeardownIdleBrowser();
        updateTimer.Tick+=async(_,_)=>
        {
            try
            {
                if(ForegroundRecentlyActive||systemResume.ShouldDeferBackgroundWork)return;
                var now=DateTime.UtcNow;
                if(now-lastMaintenancePoll>=TimeSpan.FromSeconds(5))
                {
                    lastMaintenancePoll=now;
                    _ = RunNtfsRuntimeMaintenance();
                    if(!backgroundBootGrace.IsActive)
                    {
                        EnsureMediaExtractionConfigured();
                        _ = RunPdfTextMaintenance();
                        _ = RunMftContinuation();
                        _ = RunContentHashMaintenance();
                        _ = RunContentExtractionMaintenance();
                        _ = RunMediaRelocationMaintenance();
                        _ = RunStorageCompactionMaintenance();
                        _ = RunAutomaticSemantics();
                    }
                }
                if(!paused&&!indexingBusy&&now-changedAt>TimeSpan.FromSeconds(1)&&(changeJournal is null?(Volatile.Read(ref dirty)!=0||now-lastScan>TimeSpan.FromMinutes(5)):catalogRefreshRequested))await IndexNow();
            }
            catch(Exception error){FailureLog.RecordTolerated(error,"update-timer");}
        };
        SourceInitialized+=(_,_)=>
        {
            RegisterSystemPowerNotification();
            source=HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);source.AddHook(Hook);PerPixelAlpha.Attach(this,source);hotkeys.Attach(new WindowHotkeyRegistrar(source.Handle));
            QueueColdStartPreWarm();
            if(ManualInitialization){ApplyAppearance();return;}
            hotkeys.RegisterPrimary(settings.HotkeyModifiers,settings.HotkeyKey);RegisterFavoriteKeys(settings.Favorites);ApplyWindowsKey();UpdateStatus();
            ApplyAppearance();
        };
        Loaded+=async(_,_)=>
        {
            InitializeLiquidGlassShell();
            var viewer=resultsScrollViewer=SmoothScroll.Find<ScrollViewer>(Results);if(viewer is not null){scroller=new SmoothScroll(viewer){Enabled=settings.SmoothScrolling};}
            if(!startedHidden&&!initialLayoutPrepared)RestoreWindow();
            _ = Dispatcher.BeginInvoke(new Action(ApplyBackdrop),DispatcherPriority.ApplicationIdle);
            EnsureMode();
            UpdateRoots();ApplyLauncherLayout(allowMotion:false);
            if(pendingSelectAllRevision!=0&&pendingSelectAllRevision==shortcutActivationRevision)SelectQueryTextForActivation(pendingSelectAllRevision);
            else if(!preparingHidden)QueryBox.Focus();
            if(!preparingHidden&&Environment.GetCommandLineArgs().Contains("--background")&&!startupVisibilityRequested){if(!startedHidden)ArmBackgroundBootGrace();Hide();}
            StartUiStallMonitor();
            _ = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,new Action(()=>
            {
                if(exiting)return;
                EnsureMediaExtractionConfigured();
                if(!ManualInitialization)
                {
                    InitializeMediaAndHardwareWidgets();
                    ConfigureWakeWordService();
                }
            }));
            QueueColdStartPreWarm();
            if(!ManualInitialization)
            {
                await StartInitializationOnce();
            }
        };
        Activated+=(_,_)=>
        {
            UpdateNowPlayingWaveAnimation();
            QueueBackdropRefresh();
            if(pendingSelectAllRevision!=0&&pendingSelectAllRevision==shortcutActivationRevision&&ScoutOwnsForeground)
            {
                SelectQueryTextForActivation(pendingSelectAllRevision);
                pendingSelectAllRevision=0;
            }
        };
        Deactivated+=(_,_)=>
        {
            StopNowPlayingWaveAnimation(snapToIdle:false);
            QueueBackdropRefresh();
        };
        IsEnabledChanged+=(_,_)=>QueueBackdropRefresh();
        IsVisibleChanged+=(_,_)=>
        {
            windowVisible=IsVisible;
            ApplyTimerCadence();
            if(IsVisible)
            {
                QueueBackdropRefresh();
                if(statusDirtyWhileHidden)UpdateStatusNow();
                if(webVisible)ResumeBrowserAndCancelTeardown();
                UpdateNowPlayingWaveAnimation();
            }
            else
            {
                CancelDictationSynchronously();
                StopNowPlayingWaveAnimation(snapToIdle:true);
                pendingSelectAllRevision=0;actionPanel?.Close();widgetsPanel?.Leave(atOnce:true);if(previewOpen)ClosePreview();thumbnailCache=null;thumbnailPath=null;
                SuspendBrowserAndScheduleTeardown();
            }
        };
        Closing+=(_,e)=>{if(!exiting){e.Cancel=true;pendingSelectAllRevision=0;SaveBounds();Hide();}};
        Closed+=(_,_)=>UnregisterSystemPowerNotification();
        LocationChanged+=(_,_)=>widgetsPanel?.Follow();SizeChanged+=(_,_)=>widgetsPanel?.Follow();
    }
    internal void ActivateExisting()=>ShowScout();
    void SelectQueryTextForActivation(long revision)
    {
        if(revision!=shortcutActivationRevision||revision!=pendingSelectAllRevision||internalPageOpen||webVisible||!IsVisible)return;
        QueryBox.Focus();
        Keyboard.Focus(QueryBox);
        if(QueryBox.Text.Length>0)QueryBox.SelectAll();
    }
    void ShowScout()
    {
        long showStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        CancelBackgroundBootGrace();FinishHiddenPreparation();
        var target=Native.Capture();if(Native.ValidExternal(target))previous=target;
        long activation=++shortcutActivationRevision;
        startupVisibilityRequested=true;ShowActivated=true;
        if(!internalPageOpen)
        {
            if(webVisible)ReturnToLauncher();
            if(previewOpen)ClosePreview();
            showSuggestions=false;
            PrepareInitialLayout();
        }
        else new WindowInteropHelper(this).EnsureHandle();
        MoveToPreferredMonitor();ClampWindow();
        // Configure DWM backdrop and Surface tint before mapping the HWND so a
        // slow initial frame never flashes an opaque un-tinted surface, and keep
        // the root surface opaque rather than fading it from 0 over DWM glass.
        ApplyBackdrop();
        bool foreground;
        suppressAutoBackdropQueue=true;
        try
        {
            StopLeaving();FinishCompactMenu();
            if(!IsVisible)Arrive();
            // Only capture synchronously while hidden in WDA_NONE (snipping) mode.
            // In live WDA_EXCLUDEFROMCAPTURE mode, show immediately without stalling
            // the UI thread and let RequestImmediateCapture() deliver the first frame async.
            if(liquidBackdrop is { UseExcludeFromCapture: false })
            {
                liquidBackdrop.CapturePreShowSnapshot();
            }
            Show();WindowState=WindowState.Normal;
            // Use the foreground grant before monitor/backdrop/catalogue work can
            // spend it. WPF IsActive may be true while another process is foreground.
            foreground=TryActivateScout();
        }
        finally{suppressAutoBackdropQueue=false;}
        if(liquidBackdrop is { UseExcludeFromCapture: true })
        {
            liquidBackdrop.RequestImmediateCapture();
        }
        RetryScoutActivation(activation);BrandMascot.Greet();_ = RefreshApps();
        HandleFirstInteractiveOpen();
        if(statusDirtyWhileHidden)UpdateStatusNow();
        if(resultRefresh.ConsumeIneligibleRefresh()&&!internalPageOpen&&!webVisible)_ = RefreshIndexedResults();
        if(internalPageOpen){pendingSelectAllRevision=0;InternalPageHost.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));}
        else
        {
            pendingSelectAllRevision=activation;
            SelectQueryTextForActivation(activation);
            if(foreground)pendingSelectAllRevision=0;
        }
        double showSyncMs=System.Diagnostics.Stopwatch.GetElapsedTime(showStarted).TotalMilliseconds;
        if(IsVisible&&!exiting)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(()=>
            {
                if(!exiting)searchTelemetry.RecordShowWindow(showSyncMs,System.Diagnostics.Stopwatch.GetElapsedTime(showStarted).TotalMilliseconds);
            }));
        }
        else searchTelemetry.RecordShowWindow(showSyncMs);
    }
    IntPtr Hook(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {if(localRegisteredShortcut?.Receive(message,wParam,lParam)==true){handled=true;return IntPtr.Zero;}var frame=FrameMessage(message,wParam,lParam,ref handled);if(handled)return frame;if(message is 0x001A or 0x031A or 0x031E){WindowMaterial.InvalidateSystemSettings();QueueSystemBackdropRefresh(force:message!=0x001A);}if(message==0x0312&&hotkeys.TryFavorite(wParam.ToInt32(),out var favorite)){CancelBackgroundBootGrace();ExecuteFavorite(favorite).Observe("favorite-hotkey");handled=true;return IntPtr.Zero;}if(message==0x0312 && wParam.ToInt32()==HotkeyRegistrations.PrimaryId){ToggleFromShortcut(false);handled=true;}return IntPtr.Zero;}
    Task? scoutExit;
    async void ExitScout()
    {
        try{await ExitScoutAsync();}
        catch(Exception error){FailureWindow.Show(this,UiText.Get(UiStrings.AppExitFailedTitle),error,UiText.Language);}
    }
    internal Task ExitScoutAsync()=>scoutExit??=ExitScoutCore();
    async Task ExitScoutCore()
    {
        if(exiting)return;
        SaveBounds();exiting=true;
        CancelDictationSynchronously();
        DisposeVoiceAndWidgetServices();
        DisposeLiquidGlassShell();
        if(Application.Current is App closingApp&&closingApp.StartupReceipt is {} closingReceipt)await closingReceipt.RecordAsync("closing");
        await StopReleaseUpdates();
        await SaveSearchTelemetryOnExitAsync();
        ntfsAccessLifetime.Cancel();
        UnregisterSystemPowerNotification();StopWindowRefreshTimers();
        pdfTextLifetime.Cancel();StopAppDiscovery();StopKeyBridge();StopLocalWindowsKey();var closingPreview=preview;closingPreview?.Dispose();var previewDrained=closingPreview?.DrainPdfRendering()??Task.CompletedTask;preview=null;
        queryCancellation?.Cancel();semanticCancellation?.Cancel();indexing?.Cancel();searchCoordinator.Dispose();
        runningTimer.Stop();searchTimer.Stop();updateTimer.Stop();fileChangesTimer.Stop();toastTimer.Stop();webIdleTeardownTimer.Stop();
        foreach(var watcher in watchers)watcher.Dispose();
        // Retire the owned engine off the dispatcher to interrupt requests, then
        // wait for leases, checkpoint writers and already admitted store work.
        var backgroundDrained=backgroundMaintenance.CloseAsync();
        var maintenanceDrained=DrainMaintenanceAsync();
        var catalogDrained=catalogCoordinator?.DrainAsync()??Task.CompletedTask;
        var pdfTextDrained=pdfTextCoordinator?.DisposeAsync().AsTask()??Task.CompletedTask;
        var drained=backendActivities.DrainAsync();ReleaseWorker();
        var modelsDrained=modelSessions?.CloseAsync()??Task.CompletedTask;
        var windowsKeyDrained=DrainWindowsKeyTeardownsAsync();
        await catalogDrained;await pdfTextDrained;await maintenanceDrained;await backgroundDrained;await drained;await semanticRelease;await modelsDrained;await previewDrained;await windowsKeyDrained;
        if(changeJournal is not null)
        {
            try{await changeJournal.DisposeAsync();}
            catch(Exception error){changeJournalError=StatusText.Of(UiStrings.ChangeJournalIncompleteClose,error.Message);}
            changeJournal=null;
        }
        hotkeys.Release();source?.RemoveHook(Hook);
        trayMenu?.Dismiss();scroller?.Dispose();shellSmall?.Dispose();shellLarge?.Dispose();tray.Dispose();trayIcon.Dispose();DisposeBrowser();
        browserOverlay?.Dispose();browserOverlay=null;
        // An integration host owns its dispatcher; the ordinary app owns shutdown.
        if(!App.SuppressAutomaticStartup)Application.Current.Shutdown();
    }
    void Header_Drag(object sender,MouseButtonEventArgs e)
    {
        if(ReferenceEquals(sender,Status)&&e.ClickCount==2){e.Handled=true;ShowDiagnostics();return;}
        bool clickedMascot=false;
        DependencyObject? node=e.OriginalSource as DependencyObject;
        while(node is not null && node!=sender)
        {
            if(ReferenceEquals(node,WindowDragHandle))clickedMascot=true;
            if(node is TextBox or Button or ComboBox)return;
            node=node is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        if(e.LeftButton==MouseButtonState.Pressed&&sender is UIElement source){BeginPendingDrag(source,e,clickedMascot?ShowMascotWizard:null);e.Handled=true;}
    }
    void Window_MouseDown(object sender,MouseButtonEventArgs e)
    {if((Keyboard.Modifiers&ModifierKeys.Alt)!=0 && e.LeftButton==MouseButtonState.Pressed){e.Handled=true;MoveScoutWindow();}}
    void MoveScoutWindow()
    {
        var before=new Point(Left,Top);
        liquidBackdrop?.BeginDrag();
        try{DragWithFrames();}
        finally{liquidBackdrop?.EndDrag();}
        ClampWindow();
        browserOverlay?.SyncBounds();
        // Closing a temporary menu must retain the user's deliberate movement.
        if(actionPanelOpen&&actionPanelWasCompact)actionPanelBounds.Offset(Left-before.X,Top-before.Y);
    }
    void QueueColdStartPreWarm()
    {
        if(coldStartPreWarmQueued||exiting)return;
        coldStartPreWarmQueued=true;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(RunColdStartPreWarmOnce));
    }
    void RunColdStartPreWarmOnce()
    {
        if(coldStartPreWarmed||exiting)return;
        coldStartPreWarmed=true;
        try
        {
            _ = LiquidGlassEffect.TryGetSharedShader(out _);
            _ = LiquidFusionEffect.TryGetSharedShader(out _);
            var typeface=new System.Windows.Media.Typeface(FontFamily,FontStyles.Normal,FontWeights.Normal,FontStretches.Normal);
            var culture=System.Globalization.CultureInfo.CurrentUICulture;
            double pixelsPerDip=System.Windows.Media.VisualTreeHelper.GetDpi(this).PixelsPerDip;
            const string sample="Scout AaBbCc0123456789 ·/";
            foreach(double size in (ReadOnlySpan<double>)[20.0,14.0,12.0,11.0,10.0])
            {
                var formatted=new System.Windows.Media.FormattedText(
                    sample,
                    culture,
                    FlowDirection.LeftToRight,
                    typeface,
                    size,
                    System.Windows.Media.Brushes.Transparent,
                    pixelsPerDip);
                _ = formatted.WidthIncludingTrailingWhitespace;
                _ = formatted.Height;
            }
            // Compiling the query expressions needs no interface thread.
            _ = System.Threading.Tasks.Task.Run(()=>LauncherQueryPlan.Resolve("a",SearchModes.All));
            double warmPos=0.0,warmVel=0.0;
            LiquidSpring.Step(ref warmPos,ref warmVel,1.0,Spring.Shape,1.0/60.0);
        }
        catch(Exception error)
        {
            FailureLog.RecordTolerated(error,"cold-start-prewarm");
        }
        // A second idle turn, so a key pressed during the first one is answered in between.
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>PreWarmResultRows(1)));
    }
    const int PreWarmRowCount=6;
    /// <summary>The compact launcher already holds its first rows, but the hidden results island never
    /// lays them out. That first layout parses the row templates, seals their styles and loads the
    /// text shaper; without this it all lands on one frame, right when the island starts to open.
    /// One more row per idle turn, so no single frame of the launch pays for all of them.</summary>
    void PreWarmResultRows(int rows)
    {
        if(exiting||!compact||actionPanelOpen||Results.Items.Count==0||!string.IsNullOrEmpty(QueryBox.Text))return;
        try
        {
            // The collapsed ancestor never asks for this measure; opening the island repeats it.
            var size=new Size(Math.Max(CompactBarHeight,ActualWidth-StageVerticalMargin*2),ExpandedMinHeight/2*rows/PreWarmRowCount);
            Results.Measure(size);Results.Arrange(new Rect(size));
        }
        catch(Exception error)
        {
            FailureLog.RecordTolerated(error,"cold-start-prewarm-rows");
            return;
        }
        finally{Results.InvalidateMeasure();}
        if(rows<PreWarmRowCount)_ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>PreWarmResultRows(rows+1)));
    }
    void ApplyTypeface()
    {
        if(tray is not null)tray.Text="Scout · "+PrimaryShortcut;
        string targetSource=settings.Typeface is "Inter" or "Google Sans" ? $"pack://application:,,,/Assets/Fonts/#{settings.Typeface}, Segoe UI" : settings.Typeface;
        if(Application.Current.Resources["UiFont"] is System.Windows.Media.FontFamily existing
            && string.Equals(existing.Source,targetSource,StringComparison.OrdinalIgnoreCase))
        {
            if(!ReferenceEquals(FontFamily,existing))FontFamily=existing;
            return;
        }
        var font=settings.Typeface is "Inter" or "Google Sans" ? new System.Windows.Media.FontFamily(new Uri("pack://application:,,,/"),"./Assets/Fonts/#"+settings.Typeface+", Segoe UI") : new System.Windows.Media.FontFamily(settings.Typeface);
        Application.Current.Resources["UiFont"]=font;FontFamily=font;
    }
    void Preferences()=>OpenPreferences(PreferenceSection.General);
    void OpenPreferences(PreferenceSection section)
        =>OpenPreferenceTarget(section,null);
    void OpenPreferenceTarget(PreferenceSection section,UiString? settingTitle)
    {
        if(source is null)return;
        var dialog=new PreferencesWindow(settings,section,ReadOcrLanguages(),()=>new StorageView(),CreateStatus){Owner=this};
        if(settingTitle is not null)dialog.FocusSetting(settingTitle);
        UpdatePreferencesEnginePaths(dialog);
        dialog.SetBackdropStatus(settings.UseBackdrop,backdropActive,backdropStatus.Show());
        Action<bool,string> updateBackdrop=(active,status)=>dialog.SetBackdropStatus(settings.UseBackdrop,active,status);
        BackdropChanged+=updateBackdrop;
        dialog.SetEngineBusy(semanticBusy||queryBusy);
        dialog.CaptureStarted=()=>SetHotkeyCapture(true);
        dialog.CaptureEnded=()=>SetHotkeyCapture(false);
        dialog.Changed=()=>ApplyPreferences(dialog);
        dialog.OpenNtfs=ShowNtfsSettings;dialog.OpenModels=ShowModelsSettings;
        dialog.OpenUpdates=ShowReleaseUpdates;
        dialog.OpenVoiceEnrollment=ShowVoiceEnrollment;
        dialog.OpenMascotWizard=ShowMascotWizard;
        dialog.OpenWhatsNew=()=>ShowWhatsNew();
        dialog.ApplyGlassStyle(LiquidBrushes.CreateGlassBorder());
        Action refreshDialogGlass=()=>{if(!exiting)dialog.ApplyGlassStyle(LiquidBrushes.CreateGlassBorder());};
        ThemePalette.Changed+=refreshDialogGlass;
        dialog.ApplyWindowsSearchPlan=ApplyWindowsSearchPlanAsync;
        ConnectAgenda(dialog);
        dialog.IsKeyBridgeInstalled=IsKeyBridgeInstalledForCurrentApp;
        dialog.IsKeyBridgeElsewhere=IsKeyBridgeInstalledForAnotherCopy;
        dialog.CanPrepareKeyBridge=CanPrepareKeyBridgeFromCurrentApp;
        dialog.ToggleKeyBridge=ToggleKeyBridgeOptInAsync;
        dialog.ForgetQueryPreferences=AskToForgetLearning;
        activePreferences=dialog;
        dialog.SectionChanged=section=>{if(internalPageOpen)PageTitle.Text=UiText.Get(PreferenceSections.Label(section));};
        ShowInternalWindow(dialog,_=>
        {
            if(activePreferences==dialog)activePreferences=null;
            dialog.Changed=null;dialog.SectionChanged=null;
            BackdropChanged-=updateBackdrop;
            ThemePalette.Changed-=refreshDialogGlass;
            SetHotkeyCapture(false);
        });
    }
    void Hide_Click(object sender,RoutedEventArgs e)=>Hide();
    void UpdateRoots()
    {RootFilter.Items.Clear();RootFilter.Items.Add(UiText.Get(UiStrings.SearchAllFolders));foreach(var root in settings.Roots)RootFilter.Items.Add(root);RootFilter.SelectedIndex=0;}
    void SearchHeader_MouseDown(object sender,MouseButtonEventArgs e){QueryBox.Focus();Keyboard.Focus(QueryBox);e.Handled=true;}
    void Query_Changed(object sender,TextChangedEventArgs e)
    {if(Placeholder is null||internalPageOpen)return;UpdateQuickLevel();pendingSelectAllRevision=0;ResetResultPages();BrandMascot.Typing(QueryBox.Text.Length>0);Placeholder.Visibility=QueryBox.Text.Length==0 ? Visibility.Visible : Visibility.Collapsed;showSuggestions=false;UpdateLauncherLayout();if(QueryBox.IsKeyboardFocusWithin)LightCaret();CalmBarGlass(QueryBox.Text.Length>0);ScheduleSearch();}
    bool ForegroundRecentlyActive=>resultRefresh.RecentlyActive(searchTimer.IsEnabled);
    void ScheduleSearch(bool userTyped=true){long now=System.Diagnostics.Stopwatch.GetTimestamp();resultRefresh.NoteInput(now);ResourceGovernor.Process.NotifyInput();if(internalPageOpen)return;results.ResetUserSelection();if(userTyped)searchTiming.NoteInput(now);InvalidateSearch();searchTimer.Stop();searchTimer.Start();}
    void Root_Changed(object sender,SelectionChangedEventArgs e){ResetResultPages();if(IsLoaded)ScheduleSearch(userTyped:false);}
    async void ChangeMode(string wanted)
    {
        try
        {
            ResetResultPages();
            if(Results is null)return;
            mode=wanted;if(previewOpen)ClosePreview();
            if(webVisible)ReturnToLauncher();UpdateLauncherLayout();InvalidateSearch();await RefreshResults();QueryBox.Focus();
        }
        catch(Exception error){FailureLog.RecordTolerated(error,"mode-changed");NotifyFailure(PlainError.Text(error,UiText.Language));}
    }
    void InvalidateSearch(){semanticViewRefresh=null;searchRevision=searchCoordinator.Invalidate();}
    ResultItem? directPathItem;
    Task RefreshResults(bool background=false)=>backendActivities.RunAsync(()=>RefreshResultsCore(background));
    async Task RefreshResultsCore(bool background)
    {
        if(internalPageOpen||exiting)return;
        directPathItem=null;
        bool foregroundEntered=false,initialDocumentsTracked=false;
        var observationWatch=System.Diagnostics.Stopwatch.StartNew();
        var observationOutcome=SearchOutcome.Cancelled;
        int? observationCandidates=null;bool observe=false,documentFailure=false;
        SearchCoordinator.SearchSession? searchSession=null;
        SearchTiming.Run? timingRun=null;
        try
        {
        if(!background){resultRefresh.BeginForeground();foregroundEntered=true;}
        semanticResultsVisible=false;semanticViewRefresh=null;refreshCurrentDocuments=null;
        searchSession=searchCoordinator.Begin();searchRevision=searchSession.Revision;var token=searchSession.Token;
        static long Now()=>System.Diagnostics.Stopwatch.GetTimestamp();
        timingRun=searchTiming.BeginRun(Now());
        if(!background&&QueryBox.Text.Trim().Length>0)BrandMascot.SearchBegin(searchRevision,ExpandingCurrentResults);
        // Source selection lives in LauncherQueryPlan; this method builds the rows and runs the searches.
        var plan=LauncherQueryPlan.Resolve(QueryBox.Text,mode);
        var query=plan.Query;var selectedMode=plan.Mode;var queryPlan=plan.Filter;
        observe=plan.Observed;
        if(!background)
        {
            if(plan.Documents&&!ExpandingCurrentResults){resultRefresh.BeginInitialDocuments(searchSession.Revision);initialDocumentsTracked=true;}
            else resultRefresh.ClearInitialDocuments();
        }
        var hits=new List<ResultItem>();
        if(selectedMode is SearchModes.All or SearchModes.Files && DirectPathResolver.TryParse(QueryBox.Text) is { } pathCandidate)
        {
            DirectPathResolution? resolved=null;
            try
            {
                if(!pathCandidate.IsUnc)
                {
                    resolved=await Task.Run(()=>DirectPathResolver.ResolveCandidate(pathCandidate,settings.ExcludedFolders),token);
                }
                else
                {
                    using var uncCts=CancellationTokenSource.CreateLinkedTokenSource(token);
                    uncCts.CancelAfter(TimeSpan.FromMilliseconds(750));
                    var probeTask=Task.Run(()=>DirectPathResolver.ResolveCandidate(pathCandidate,settings.ExcludedFolders));
                    var completed=await Task.WhenAny(probeTask,Task.Delay(Timeout.Infinite,uncCts.Token));
                    if(completed==probeTask)resolved=await probeTask;
                }
            }
            catch(OperationCanceledException) when (!token.IsCancellationRequested){}
            if(!searchSession.IsCurrent)return;
            if(resolved is { Allowed: true })
            {
                directPathItem=new ResultItem(new Hit(resolved.DisplayName,resolved.FullPath,resolved.ParentDisplay,"",resolved.IsDirectory?HitKinds.Folder:HitKinds.File),ResultGroups.BestMatch);
            }
        }
        if(CreateQuickCalculationItem(plan.Calculation) is {} calculationItem)hits.Add(calculationItem);
        if(CreateCountdownItem(QueryBox.Text) is {} countdownItem)hits.Add(countdownItem);
        else if(CreateSongItem(QueryBox.Text) is {} songItem)hits.Add(songItem);
        if(plan.Favorites)
        {
            var matches=LauncherSelection.Favorites(settings.Favorites,query);
            hits.AddRange(matches.Select(FavoriteItem));
            hits.AddRange(LauncherSelection.Suggestions(SmartSuggestions(appsOnly:query.Length==0&&selectedMode==SearchModes.All),query).Select(u=>new ResultItem(new(u.Title,u.Target,u.Project,"",u.Kind),ResultGroups.Frequent)));
        }
        if(selectedMode==SearchModes.Semantic)
        {
            if(plan.SemanticPrompt)hits.Add(new(new(UiText.Get(UiStrings.SearchMeaning,query),query,SearchModes.Semantic,"",HitKinds.Semantic),ResultGroups.SemanticPrompt));
        }
        else if(selectedMode==SearchModes.Web)
        {
            var url=query.Length==0 ? "https://www.google.com/" : Queries.Google(query);
            hits.Add(new(new(query.Length==0 ? UiText.Get(UiStrings.OpenGoogle) : UiText.Get(UiStrings.SearchGoogle,query),url,SearchModes.Web,"",HitKinds.Web),ResultGroups.Web));
        }
        else
        {
            if(plan.Applications)
            {
                hits.AddRange(LauncherSelection.Applications(apps,query,selectedMode,settings.UseCounts,settings.RecentPaths)
                    .Select(hit=>new ResultItem(hit,ResultGroups.Applications)));
            }
            if(plan.Commands)
            {
                var selected=LauncherSelection.Commands(query,selectedMode,plan.SettingsQuery,
                    new(semanticBusy,semanticPaused,indexingBusy,paused,queryBusy,semanticWorker is not null,settings.SemanticMode),settings.UseCounts);
                hits.AddRange(selected.Select(c=>
                {
                    var item=new ResultItem(new(c.Title,"cmd:"+c.Id,c.Category,c.Detail,HitKinds.Command),c.Category==CommandCategories.Scout?ResultGroups.Scout:selectedMode==SearchModes.System ? c.Category : ResultGroups.Commands,c);
                    if(item.IsScoutToggle)item.RefreshScoutToggleState(paused,settings.SemanticEnabled,semanticBusy,semanticPaused);
                    return item;
                }));
            }
            if(plan.Documents)
            {
                var root=RootFilter.SelectedIndex>0 ? RootFilter.SelectedItem as string : null;
                var recentOpened=queryPlan.RecentOnly ? RecentOpenedItems(queryPlan,query) : Array.Empty<ResultItem>();
                var recentPaths=recentOpened.Count>0 ? new HashSet<string>(recentOpened.Select(r=>r.Hit.Path),StringComparer.OrdinalIgnoreCase) : null;
                if(recentOpened.Count>0)hits.AddRange(recentOpened);
                try
                {
                    // Apps and commands are usable before a disk/content query completes.
                    if(!background&&!ExpandingCurrentResults&&searchSession.TryPublish(SearchPublicationStage.Launcher,()=>PublishResults(hits,selectedMode,query)))timingRun.LauncherPublished(Now());
                    if(!await EnsureIndexReady())
                    {
                        if(initialDocumentsTracked)resultRefresh.CompleteInitialDocuments(searchSession.Revision);
                        if(searchSession.TryPublish(SearchPublicationStage.Complete,()=>PublishResults(hits,selectedMode,query,true)))
                        {
                            timingRun.Completed(Now());
                            observationCandidates=hits.Count(h=>h.Hit.Kind is HitKinds.File or HitKinds.Folder);
                            observationOutcome=startupError.Length>0?SearchOutcome.Failed:SearchOutcome.Completed;
                        }
                        return;
                    }
                    if(!searchSession.IsCurrent)return;
                    void Documents(IEnumerable<Hit> documents)
                    {
                        hits.RemoveAll(h=>h.Hit.Kind is HitKinds.File or HitKinds.Folder&&(recentPaths is null||!recentPaths.Contains(h.Hit.Path)));
                        hits.AddRange(documents.Where(h=>queryPlan.Matches(h.Path)&&(recentPaths is null||!recentPaths.Contains(h.Path))).Select(h=>new ResultItem(h with{Project=h.Project+" · "+Path.GetFileName(Path.GetDirectoryName(h.Path))},MediaQuery.WantsAudio(query)?h.Media?.Channel=="audio_native"?ResultGroups.AudioVideo:ResultGroups.TextMatches:ResultGroups.Documents)));
                        if(hits.Any(h=>h.Hit.Kind is HitKinds.File or HitKinds.Folder))timingRun.LocalPublished(Now());
                    }
                    void Progress(SearchDocumentSnapshot snapshot)
                    {
                        void Apply()=>searchSession.TryPublish(snapshot.Stage,()=>
                        {
                            if(exiting)return;
                            if(initialDocumentsTracked&&snapshot.Stage>=SearchPublicationStage.Lexical)resultRefresh.CompleteInitialDocuments(searchSession.Revision);
                            Documents(snapshot.Documents);PublishResults(hits,selectedMode,query);
                            timingRun.FirstPublished(Now());
                            if(snapshot.Semantic)semanticResultsVisible=true;
                        });
                        if(Dispatcher.CheckAccess())Apply();else Dispatcher.BeginInvoke(new Action(Apply));
                    }
                    var documentRequest=new SearchDocumentRequest(query,root,queryPlan,background){ResultLimit=documentResultLimit,ShouldUseSemantic=plan.ShouldUseSemantic};
                    var documentSources=new WindowSearchSources(this,searchSession);
                    var documents=await searchCoordinator.SearchDocumentsAsync(searchSession,
                        documentRequest,documentSources,
                        new SearchDocumentOptions(settings.SemanticEnabled&&!plan.LocalUtility,hits.Any(h=>h.Hit.Kind==HitKinds.App||h.Command is not null),TimeSpan.FromMilliseconds(150)){DocumentDelay=(!background&&!ExpandingCurrentResults&&hits.Count>0)?TimeSpan.FromMilliseconds(55):TimeSpan.Zero},Progress);
                    if(initialDocumentsTracked)resultRefresh.CompleteInitialDocuments(searchSession.Revision);
                    if(!searchSession.IsCurrent)return;
                    var personalized=await ApplyQueryAffinityAsync(query,documents.Documents,token);
                    if(!searchSession.IsCurrent)return;
                    Documents(personalized);semanticResultsVisible=documents.Semantic;
                    RegisterDocumentRefresh(searchSession,documentRequest,documentSources,documents.Semantic,updated=>{Documents(updated);PublishResults(hits,selectedMode,query);});
                    if(documents.Semantic)RegisterSemanticViewRefresh(searchSession,false,updated=>
                    {Documents(updated);semanticResultsVisible=true;PublishResults(hits,selectedMode,query);});
                    if(documents.SemanticError is {} semanticFailure)
                    {semanticError=semanticFailure.Message;NotifyFailure(UiText.Get(UiStrings.SearchMeaningUnavailableText));}
                }
                catch(OperationCanceledException){return;}
                catch(Exception ex){if(!searchSession.IsCurrent)return;documentFailure=true;BrandMascot.SearchFailed(searchRevision);ReportSearchFailure(ex);}
            }
            if(plan.TrailingWeb)hits.Add(new(new(UiText.Get(UiStrings.SearchGoogle,query),Queries.Google(query),SearchModes.Web,"",HitKinds.Web),ResultGroups.Web));
        }
        if(exiting||!searchSession.TryPublish(SearchPublicationStage.Complete,()=>PublishResults(hits,selectedMode,query,true)))return;
        timingRun.Completed(Now());
        if(!background&&BarGlow.TakeLit())DeliverAnswer();
        observationCandidates=hits.Count(h=>h.Hit.Kind is HitKinds.File or HitKinds.Folder);observationOutcome=documentFailure?SearchOutcome.Failed:SearchOutcome.Completed;
        }
        catch(OperationCanceledException){observationOutcome=SearchOutcome.Cancelled;}
        catch { observationOutcome=SearchOutcome.Failed;throw; }
        finally
        {
            if(!background&&searchSession is not null)BrandMascot.FinishSearchAnimation(searchSession.Revision);
            searchSession?.Complete(observationOutcome);
            if(observe)
            {
                double debounce=timingRun?.DebounceMs??0;
                searchTelemetry.Record(background?SearchStage.Background:SearchStage.Interactive,debounce+observationWatch.Elapsed.TotalMilliseconds,observationCandidates,observationOutcome);
                if(timingRun is not null)
                {
                    searchTelemetry.RecordTiming(
                        background?SearchTimingScope.Background:(timingRun.IsTyped?SearchTimingScope.Typed:SearchTimingScope.Internal),
                        observationOutcome,
                        timingRun.DebounceMs,
                        timingRun.WorkLauncherMs,
                        timingRun.WorkFirstMs,
                        timingRun.WorkLocalFirstMs,
                        timingRun.WorkCompleteMs,
                        observationCandidates);
                }
                SaveSearchTelemetry();
            }
            if(initialDocumentsTracked&&searchSession is not null)resultRefresh.CompleteInitialDocuments(searchSession.Revision);
            if(foregroundEntered&&resultRefresh.EndForeground())_ = RefreshIndexedResults();
        }
    }
    // Ordering, de-duplication, the trailing web row and selection retention live in
    // ResultPublisher; this method applies a publication to the list, scroll and empty state.
    void PublishResults(List<ResultItem> hits,string selectedMode,string query,bool complete=false)
    {
        var previousSelection=Results.SelectedItem;
        var groupOrder=new ResultGroupComparer(home:query.Length==0);
        IEnumerable<ResultItem> ranked=bestMatch.Apply(hits,selectedMode,query,results.UserSelected);
        if(directPathItem is { } directHit)ranked=new[]{directHit}.Concat(ranked.Where(r=>r.Group!=ResultGroups.BestMatch));
        var plan=results.Plan(ranked,new(selectedMode,RootFilter.SelectedIndex,query),Comparer<string>.Create((a,b)=>groupOrder.Compare(a,b)),previousSelection as ResultItem);
        var queryKey=plan.Query.Key;bool queryChanged=plan.QueryChanged;
        var viewer=resultsScrollViewer??=SmoothScroll.Find<ScrollViewer>(Results);
        if(queryChanged){scroller?.Stop();viewer?.ScrollToTop();}

        var offset=viewer?.VerticalOffset??0;
        bool changed;
        using(results.BeginReconcile())
        {
            if(visibleResultsView is null){visibleResultsView=new ListCollectionView(results.Visible);visibleResultsView.GroupDescriptions.Add(new PropertyGroupDescription("Group"){CustomSort=groupOrder});}
            if(queryChanged)((PropertyGroupDescription)visibleResultsView.GroupDescriptions[0]).CustomSort=groupOrder;
            if(!ReferenceEquals(Results.ItemsSource,visibleResultsView))Results.ItemsSource=visibleResultsView;
            (changed,var selected)=results.Apply(plan);
            Results.SelectedItem=selected;
        }
        BrandMascot.SearchPublished(searchRevision,plan.LocalCount,changed,complete);
        UpdateMoreResults(plan.DocumentCount,complete);
        if(queryChanged)
        {
            var publishedRevision=searchRevision;
            Dispatcher.BeginInvoke(new Action(()=>{if(searchRevision==publishedRevision&&results.QueryKey==queryKey)(resultsScrollViewer??=SmoothScroll.Find<ScrollViewer>(Results))?.ScrollToTop();}),DispatcherPriority.Loaded);
        }
        if(!ReferenceEquals(previousSelection,Results.SelectedItem)||queryChanged)UpdateResultSelection();
        else RefreshSelectionPreview();
        if(changed&&!queryChanged&&viewer is not null)
        {
            var publishedRevision=searchRevision;
            Dispatcher.BeginInvoke(new Action(()=>{if(searchRevision==publishedRevision&&results.QueryKey==queryKey)viewer.ScrollToVerticalOffset(offset);}),DispatcherPriority.Loaded);
        }
        EmptyState.Visibility=plan.NoLocal?Visibility.Visible:Visibility.Collapsed;
        EmptyWebButton.Visibility=plan.HasWeb?Visibility.Collapsed:Visibility.Visible;
        ShowEmptyState(plan.NoLocal,complete);
        UpdateStatus();completion?.Refresh();
        if(complete&&query.Length>0)AnnounceResults(plan.LocalCount);
    }
    void EmptyWeb_Click(object sender,RoutedEventArgs e)
    {
        ChooseFilter(SearchModes.Web);
    }
    void Result_Changed(object sender,SelectionChangedEventArgs e){if(results.NoteSelectionChanged()){if(Results.SelectedItem is not null)BrandMascot.Selection();UpdateResultSelection();}}
    string? lastOpenButtonLabel;
    void UpdateResultSelection()
    {
        if(OpenButton is null)return;
        var item=Results.SelectedItem as ResultItem;
        var label=UiText.Get(item is null?UiStrings.ActionOpen:PrimaryLabel(item));
        if(!string.Equals(lastOpenButtonLabel,label,StringComparison.Ordinal))
        {
            lastOpenButtonLabel=label;
            var footer=new StackPanel{Orientation=Orientation.Horizontal};footer.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0)});
            footer.Children.Add(new Border{Style=(Style)FindResource("KeyChip"),Child=new TextBlock{Text="↵",FontSize=10}});OpenButton.Content=footer;
        }
        OpenButton.IsEnabled=item is not null;ShowFooterEmphasis(item);UpdateStatus();RefreshSelectionPreview();
    }
    // Progress callbacks (one per fragment, page or scan batch) call UpdateStatus far
    // more often than a footer can be read; each call rebuilt the footer, its tooltip
    // and the halo. The first call in a window applies at once; later calls in the
    // same 250 ms coalesce into one trailing update.
    static readonly TimeSpan StatusInterval=TimeSpan.FromMilliseconds(250);
    DispatcherTimer? statusTimer;long statusShownAt;
    void QueueBackgroundStatusUpdate()
    {
        if(exiting)return;
        if(!windowVisible){statusDirtyWhileHidden=true;return;}
        if(Interlocked.CompareExchange(ref backgroundStatusQueued,1,0)!=0)return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>
        {
            Volatile.Write(ref backgroundStatusQueued,0);
            if(!exiting)UpdateStatus();
        }));
    }
    void UpdateStatus()
    {
        if(Status is null)return;
        if(!Dispatcher.CheckAccess()){QueueBackgroundStatusUpdate();return;}
        if(!IsVisible){statusDirtyWhileHidden=true;return;}
        long now=Environment.TickCount64;
        if(now-statusShownAt>=(long)StatusInterval.TotalMilliseconds&&statusTimer?.IsEnabled!=true){statusShownAt=now;UpdateStatusNow();return;}
        if(statusTimer is null){statusTimer=new DispatcherTimer(DispatcherPriority.Background){Interval=StatusInterval};statusTimer.Tick+=(_,_)=>{statusTimer.Stop();statusShownAt=Environment.TickCount64;if(!exiting)UpdateStatusNow();};}
        if(!statusTimer.IsEnabled)statusTimer.Start();
    }
    void UpdateStatusNow()
    {
        if(Status is null)return;
        if(!IsVisible){statusDirtyWhileHidden=true;return;}
        statusDirtyWhileHidden=false;
        UpdateProgressChip();RefreshScoutToggleRows();
        Status.ToolTip=UiText.Get(UiStrings.FooterDiagnosticsHint)+"\n"+indexPhase.Show()+"\n"+NtfsRuntimeSummary();
        var footer=LauncherSurface.Footer(SurfaceState());
        Status.Text=footer.ShowsCount
            ? UiText.Get(footer.Message,indexCount,windowsKey is not null||hotkeys.PrimaryAvailable ? PrimaryShortcut : UiText.Get(UiStrings.FooterShortcutBusy))
            : UiText.Get(footer.Message);
        if(footer.NtfsPending)Status.Text+=" · "+UiText.Get(UiStrings.FooterNtfsPending);
    }
    void RefreshScoutToggleRows()
    {
        foreach(var item in results.Visible)
        {
            if(item.IsScoutToggle)item.RefreshScoutToggleState(paused,settings.SemanticEnabled,semanticBusy,semanticPaused);
        }
    }
    LauncherSurfaceState SurfaceState()=>new(queryBusy,webVisible,paused,indexReady,indexingBusy,semanticBusy,mediaProcessing,
        StartupFailed:startupError.Length>0,Ntfs:ntfsRuntime.Snapshot.State);
    // Coalescing and priority against typing live in ResultRefreshScheduler; the window
    // says when its current view can show refreshed results.
    Task RefreshIndexedResults()
    {
        bool Eligible()=>!exiting&&IsVisible&&!compact&&!actionPanelOpen&&!internalPageOpen&&!webVisible&&!previewOpen&&(mode is SearchModes.All or SearchModes.Files);
        bool CanRefresh()=>Eligible()&&resultRefresh.ForegroundSearches==0&&!queryBusy&&!searchTimer.IsEnabled;
        return resultRefresh.RefreshAsync(Eligible(),CanRefresh,()=>refreshCurrentDocuments,()=>RefreshResults(background:true),ex=>changeJournalError="Resultados pendientes: "+ex.Message);
    }
    Task IndexNow()=>backendActivities.RunAsync(IndexNowCore);
    async Task IndexNowCore()
    {
        // Filename/content maintenance is independent from model work and queries.
        if(indexingBusy||catalogConfigurationChanging||exiting||!await EnsureIndexReady()||store.IsReadOnly)return;
        if(indexingBusy)return;
        indexingBusy=true;fileScanElapsed.Restart();Interlocked.Exchange(ref dirty,0);indexing=new();var token=indexing.Token;indexPhase=UiStrings.CheckingChangesSavedIndex;UpdateStatus();
        DateTime lastPublish=DateTime.MinValue;int scanOmitted=0,countBefore=indexCount;var workChanges=new CatalogWorkChanges();
        try
        {
            await RunCatalogReconciliationAsync(settings.Roots.ToArray(),new Progress<IndexProgress>(p=>
            {
                if(exiting)return;scanOmitted=p.Errors;
                fileProgressPercent=p.Total>0?Math.Min(p.Estimated||p.Completed<p.Total?99.9:100,100.0*p.Completed/p.Total):null;
                indexPhase=$"{IndexPhases.Display(p.Current,UiText.Language)} · "+(fileProgressPercent is double percent?$"{percent:F1}%{(p.Estimated?UiText.Get(UiStrings.Estimated):"")} · ":UiText.Get(UiStrings.TotalBeingDiscovered))+ UiText.Get(UiStrings.CheckedNewChangedErrors,p.Scanned,p.Updated,p.Errors);
                if(workChanges.Observe(p))
                {RequestAutomaticSemantics();_ = RunAutomaticSemantics();}
                UpdateStatus();
                if(p.Current==IndexPhases.NamesAvailable||(p.Updated>0&&DateTime.UtcNow-lastPublish>TimeSpan.FromSeconds(1)))
                {lastPublish=DateTime.UtcNow;_ = RefreshIndexedResults();}
            }),token);
            lastScan=DateTime.UtcNow;indexCount=await Task.Run(store.Count);if(workChanges.Complete(countBefore,indexCount))RequestAutomaticSemantics();indexPhase=scanOmitted>0?UiText.Get(UiStrings.NameCatalogUpDateIssues,scanOmitted):UiStrings.NameCatalogUpDate;fileProgressPercent=100;
        }
        catch(OperationCanceledException){lastScan=DateTime.UtcNow;indexPhase=UiStrings.RefreshPausedSavedIndex;Notify(UiText.Get(UiStrings.RefreshPausedYourSaved));}
        catch(Exception ex){indexPhase=UiStrings.CouldNotCheckIndex;NotifyFailure(UiText.Get(UiStrings.CouldNotRefresh)+PlainError.Text(ex,UiText.Language));}
        finally{catalogRefreshRequested=false;indexingBusy=false;fileScanElapsed.Stop();indexing.Dispose();indexing=null;backgroundMaintenance.Wake(BackgroundMaintenanceKind.ContentExtraction);UpdateStatus();}
        if(!exiting)await RefreshIndexedResults();
    }
    Task ApplyFileChanges()=>backendActivities.RunAsync(ApplyFileChangesCore);
    async Task ApplyFileChangesCore()
    {
        if(changeJournal is not null){await ApplyJournalChangesAsync();return;}
        if(!indexReady||catalogConfigurationChanging||applyingFileChanges||exiting||changedPaths.IsEmpty)return;
        applyingFileChanges=true;var paths=changedPaths.Keys.Take(512).ToArray();foreach(var path in paths)changedPaths.TryRemove(path,out _);
        try
        {
            await Catalog.UpdatePathsAsync(paths,settings.Roots.ToArray());if(exiting)return;
            // Without the NTFS journal there are no receipts: queue the watcher's files directly.
            await Task.Run(()=>store.QueueExtractionPriority(paths.Where(File.Exists).ToArray()));QueueExtractionTurn();
            indexCount=await Task.Run(store.Count);RequestAutomaticSemantics();await RefreshIndexedResults();UpdateStatus();
        }
        catch(Exception ex){if(!exiting){Interlocked.Exchange(ref dirty,1);indexPhase=StatusText.WithSuffix(UiStrings.PendingChangeCheck,ex.Message);}}
        finally{applyingFileChanges=false;}
    }
    void ResetWatchers(bool recordGap=true)
    {
        foreach(var watcher in watchers)watcher.Dispose();watchers.Clear();changedPaths.Clear();
        if(recordGap)foreach(var root in settings.Roots)QueueJournalGap(root,"watcher-reset");
        foreach(var root in settings.Roots.Where(Directory.Exists))
        {
            try
            {
                var watcher=new FileSystemWatcher(root){IncludeSubdirectories=true,InternalBufferSize=32*1024,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite|NotifyFilters.Size};
                void Changed(string? path=null,bool contentChanged=false)
                {
                    QueueWatcherChange(root,path,contentChanged);
                }
                watcher.Changed+=(_,e)=>Changed(e.FullPath,true);watcher.Created+=(_,e)=>Changed(e.FullPath);watcher.Deleted+=(_,e)=>Changed(e.FullPath);
                watcher.Renamed+=(_,e)=>{Changed(e.OldFullPath);Changed(e.FullPath);};watcher.Error+=(_,_)=>Changed();
                watcher.EnableRaisingEvents=true;watchers.Add(watcher);
            }
            catch(Exception ex){NotifyFailure(UiText.Get(UiStrings.FolderWatchFailed,PlainError.Text(ex,UiText.Language)));}
        }
    }
    async Task ChooseFolders()
    {
        if(!await EnsureIndexReady())return;
        if(catalogConfigurationChanging || indexingBusy || semanticBusy || queryBusy){Notify(UiText.Get(UiStrings.PauseIndexingWaitFinish));return;}
        var dialog=new FoldersWindow(settings.Roots,settings.ExcludedFolders){Owner=this};
        ShowInternalWindow(dialog,accepted=>{if(accepted)ApplyCatalogPreferencesAsync(dialog.Roots,dialog.Excluded).Observe("catalog-preferences");});await Task.CompletedTask;
    }
    void Remember(ResultItem item)
    {
        if(item.Hit.Kind==HitKinds.Web)return; // Web queries are not added to the launcher history.
        Learn(item);var key=item.Hit.Path;settings.UseCounts[key]=Math.Min(1000,settings.UseCounts.GetValueOrDefault(key)+1);
        settings.RecentPaths.Remove(key);settings.RecentPaths.Insert(0,key);settings.RecentPaths=settings.RecentPaths.Take(50).ToList();
        try{settings.Save();}catch(Exception ex){NotifyFailure(UiText.Get(UiStrings.RecentUseSaveFailed,PlainError.Text(ex,UiText.Language)));}
    }
    async Task ExecuteSelected()
    {
        if(Results.SelectedItem is ResultItem item)await ExecuteItem(item);
    }
    async Task ExecuteItem(ResultItem item)
    {
        CancelBackgroundBootGrace();
        try
        {
            if(TryStartCountdown(item)||TryLookForSong(item))return;
            if(TryExecuteQuickCalculation(item))return;
            var selectionQuery=SearchQuery.Parse(QueryBox.Text.Trim()).Text;
            bool isDirectPath=directPathItem is not null&&string.Equals(directPathItem.Hit.Path,item.Hit.Path,StringComparison.OrdinalIgnoreCase);
            bool storeFileAllowed=false;
            if(item.Hit.Kind==HitKinds.Folder)
            {
                bool allowed=await EnsureIndexReady()&&await Task.Run(()=>store.CanAccessDirectory(item.Hit.Path));
                if(!allowed&&isDirectPath)allowed=await Task.Run(()=>DirectPathResolver.CanAccess(item.Hit.Path,true,settings.ExcludedFolders));
                if(!allowed){NotifyFailure(UiText.Get(UiStrings.FolderNoLongerAvailableOutside));return;}
            }
            if(item.Hit.Kind==HitKinds.File)
            {
                storeFileAllowed=await EnsureIndexReady()&&await Task.Run(()=>store.CanAccessPath(item.Hit.Path));
                bool allowed=storeFileAllowed||(isDirectPath&&await Task.Run(()=>DirectPathResolver.CanAccess(item.Hit.Path,false,settings.ExcludedFolders)));
                if(!allowed){NotifyFailure(UiText.Get(UiStrings.FileNoLongerAvailable));return;}
            }
            if(item.Hit.Path.StartsWith("cmd:")&&item.Command is null){NotifyFailure(UiText.Get(UiStrings.CommandNoLongerAvailable));return;}
            if(item.Hit.Kind==HitKinds.Semantic){await SemanticSearch(item.Hit.Path);return;}
            if(item.Command?.Confirm==true&&!IsVisible)ShowScout();
            if(item.Hit.Kind==HitKinds.Web){await Navigate(item.Hit.Path);return;}
            if(item.Command is { } command)
            {
                if(await ExecuteScoutCommand(command.Id))return;
                switch(command.Id)
                {
                    case "scout-exit":AskToExit();return;
                }
                var message=await SystemActions.Execute(command,this,previous,AssistantIntentResolver.Resolve(QueryBox.Text));
                if(message is not null){Remember(item);if(command.Id.StartsWith("volume-")||command.Id=="mute"){foreach(var row in results.Visible.Where(r=>r.Command?.Id.StartsWith("volume-")==true||r.Command?.Id=="mute"))row.SetFeedback(message);DeliverAnswer(item);}else if(command.Id.StartsWith("brightness-")||QuickToggles.ReportsInRow(command.Id)){item.SetFeedback(message);DeliverAnswer(item);}else if(message.Length>0)Notify(message);else Hide();}
                return;
            }
            if(OpensInPreview(item.Hit)&&(!isDirectPath||storeFileAllowed)){EnsureMediaExtractionConfigured();await ShowPreview();Remember(item);if(previewOpen&&string.Equals(previewPath,item.Hit.Path,StringComparison.OrdinalIgnoreCase))await LearnQuerySelectionAsync(selectionQuery,item);return;}
            BrandMascot.Launch();
            string? appTarget=item.Hit.Kind==HitKinds.App
                ? (ShortcutMetadata.CachedTarget(item.Hit.Path) is {Length:>0} cachedTarget ? cachedTarget : await Task.Run(()=>ShortcutMetadata.Read(item.Hit.Path).Target))
                : null;
            if(item.Hit.Kind!=HitKinds.App || !RunningApps.TryMatch(runningApps,appTarget!,out var running) || !RunningApps.Activate(running))
            {
                if(!await OpenAndLeave(item.Hit.Path,()=>{Launcher.Open(item.Hit.Path);return true;},item,()=>HideAfterChoosing(item)))return;
                await LearnQuerySelectionAsync(selectionQuery,item);return;
            }
            Remember(item);await LearnQuerySelectionAsync(selectionQuery,item);HideAfterChoosing(item);
        }
        catch(Exception ex){NotifyFailure(PlainError.Text(ex,UiText.Language));}
    }
    async void Open_Click(object sender,RoutedEventArgs e)=>await ExecuteSelected();
    async void Results_Open(object sender,MouseButtonEventArgs e)=>await ExecuteSelected();
    async void ToggleSwitch_Click(object sender,RoutedEventArgs e)
    {
        e.Handled=true;
        if(sender is not System.Windows.Controls.Primitives.ToggleButton toggle||toggle.DataContext is not ResultItem item||item.Command is not { } command)return;
        await ToggleSwitchItemAsync(item,toggle);
    }
    async Task ToggleSwitchItemAsync(ResultItem item,System.Windows.Controls.Primitives.ToggleButton toggle)
    {
        CancelBackgroundBootGrace();
        var command=item.Command!;
        try
        {
            if(item.IsScoutToggle)
            {
                switch(command.Id)
                {
                    case "scout-pause":
                        if(!paused){paused=true;indexing?.Cancel();UpdateStatus();}
                        else{paused=false;UpdateStatus();_=IndexNow();}
                        break;
                    case "scout-resume":
                        if(paused){paused=false;UpdateStatus();_=IndexNow();}
                        else{paused=true;indexing?.Cancel();UpdateStatus();}
                        break;
                    case "scout-semantic-start":
                        if(!settings.SemanticEnabled)OpenPreferences(PreferenceSection.Semantic);
                        else if(!semanticBusy){item.SetToggleState(true);_=IndexSemantic();}
                        else StopSemanticIndexing();
                        break;
                    case "scout-semantic-pause":
                    case "scout-semantic-resume":
                        if(semanticBusy)ToggleSemanticPause();
                        break;
                }
                RefreshScoutToggleRows();
                BindingOperations.GetBindingExpression(toggle,System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty)?.UpdateTarget();
                return;
            }
            bool? previousState=item.ToggleChecked;
            if(previousState is bool current)
            {
                item.SetToggleState(!current);
                BindingOperations.GetBindingExpression(toggle,System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty)?.UpdateTarget();
            }
            string message=await QuickSettings.ToggleAsync(command.Id);
            string? confirmed=await QuickSettings.StateAsync(command.Id);
            if(confirmed is not null)item.SetFeedback(confirmed);
            else if(string.Equals(message,UiText.Get(UiStrings.QuickToggleDenied),StringComparison.Ordinal)||string.Equals(message,UiText.Get(UiStrings.QuickToggleUnavailable),StringComparison.Ordinal))
            {
                item.SetToggleState(previousState);
                item.SetFeedback(message);
            }
            else item.SetFeedback(message);
            Remember(item);
            BindingOperations.GetBindingExpression(toggle,System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty)?.UpdateTarget();
        }
        catch(Exception ex)
        {
            NotifyFailure(PlainError.Text(ex,UiText.Language));
            BindingOperations.GetBindingExpression(toggle,System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty)?.UpdateTarget();
        }
    }
    void Actions_Click(object sender,RoutedEventArgs e)=>ShowActions();
    /// <summary>The menu that Ctrl K opens beside this icon.</summary>
    void Settings_RightClick(object sender,MouseButtonEventArgs e){e.Handled=true;ShowActions();}
    void Settings_Click(object sender,RoutedEventArgs e)
    {
        actionPanel?.Close();
        Preferences();
    }
    internal void RestoreQueryFocus()
    {
        if(IsActive&&IsVisible&&!webVisible&&!internalPageOpen)
        {
            QueryBox.Focus();
            Keyboard.Focus(QueryBox);
            if(pendingSelectAllRevision!=0&&pendingSelectAllRevision==shortcutActivationRevision&&QueryBox.Text.Length>0)
            {
                QueryBox.SelectAll();
                pendingSelectAllRevision=0;
            }
        }
    }
    ActionPanel? actionPanel;
    void ShowActions()
    {
        CancelBackgroundBootGrace();
        if(actionPanel?.IsOpen==true){actionPanel.Close();return;}
        bool wasCompact=compact;
        var entries=new List<PanelAction>();
        // A result's own actions come first; Scout-wide actions stay reachable by filtering.
        bool forResult=!wasCompact && !internalPageOpen && !webVisible && Results.SelectedItem is ResultItem;
        if(forResult)entries.AddRange(ResultActions((ResultItem)Results.SelectedItem));
        void Add(UiString title,UiString group,string icon,Action run,string shortcut="",bool always=false)=>entries.Add(new(UiText.Get(title),UiText.Get(group),icon,run,shortcut,null,forResult&&!always));
        {
            if(settings.QueryLearningEnabled&&indexReady)
            {var currentQuery=SearchQuery.Parse(QueryBox.Text.Trim()).Text;if(currentQuery.Length>0)Add(UiStrings.MenuForgetQuery,UiStrings.MenuPrivacy,"CloseIcon",async()=>await ForgetQueryPreferencesAsync(currentQuery),always:true);}
            Add(UiStrings.KindSettings,UiStrings.MenuGeneral,"SettingsIcon",Preferences,"Ctrl+,");
            Add(UiStrings.TrayFavorites,UiStrings.MenuGeneral,"PinIcon",async()=>await ManageFavorites());
            Add(UiStrings.MenuWidgets,UiStrings.MenuGeneral,"WidgetDrawerIcon",()=>ToggleWidgets().Observe("widgets-open"),"Shift+F4");
            Add(UiStrings.MenuDiagnostics,UiStrings.MenuGeneral,"ActivityIcon",ShowDiagnostics);
            Add(UiStrings.MenuStorage,UiStrings.MenuGeneral,"MemoryIcon",()=>OpenPreferences(PreferenceSection.Storage));
            Add(UiStrings.SettingsWhatsNew,UiStrings.MenuGeneral,"InfoIcon",()=>ShowWhatsNew());
            Add(UiStrings.VoiceEnrollmentTitle,UiStrings.MenuGeneral,"MicIcon",ShowVoiceEnrollment);
            Add(UiStrings.SettingsMascotWizard,UiStrings.MenuGeneral,"SettingsIcon",ShowMascotWizard);
            foreach(var widget in WebWidgetCatalog.ResolveEnabled(settings.EnabledWebWidgets))
            {
                var selectedWidget=widget;
                entries.Add(new(selectedWidget.Title,UiText.Get(UiStrings.MenuWebWidgets),selectedWidget.IconKey=="music"?"MusicIcon":"GlobeIcon",()=>OpenWebWindow(selectedWidget).Observe("web-widget"),"",null,forResult));
            }
            Add(UiStrings.MenuCenter,UiStrings.MenuGeneral,"CenterIcon",()=>{WindowState=WindowState.Normal;var area=CurrentWorkArea();Width=Math.Min(Width,area.Width);Height=Math.Min(Height,area.Height);Left=area.Left+(area.Width-Width)/2;Top=area.Top+(area.Height-Height)/2;});
            Add(UiStrings.TrayFolders,UiStrings.MenuIndex,"FolderIcon",async()=>await ChooseFolders());
            Add(UiStrings.MenuNtfs,UiStrings.MenuIndex,"FolderIcon",ShowNtfsSettings);
            if(!indexingBusy)Add(UiStrings.TrayUpdate,UiStrings.MenuIndex,"ReloadIcon",async()=>{paused=false;await IndexNow();});
            Add(paused ? UiStrings.MenuResume : UiStrings.MenuPause,UiStrings.MenuIndex,paused ? "PlayIcon" : "PauseIcon",async()=>{if(paused){paused=false;await IndexNow();}else{paused=true;indexing?.Cancel();UpdateStatus();}});
            Add(UiStrings.MenuRefreshApps,UiStrings.MenuIndex,"ReloadIcon",async()=>{await RefreshApps(true);Notify(appDiscoveryError.Length==0?UiText.Get(UiStrings.ApplicationListRefreshed):UiText.Get(UiStrings.CouldNotRefresh)+appDiscoveryError);});
            foreach(var control in SemanticControls())Add(control.Label,UiStrings.ModeSemantic,control.Icon,control.Run);
            Add(UiStrings.AboutTitle,UiStrings.KindApplication,"InfoIcon",ShowScoutInformation);

            Add(UiStrings.TrayExit,UiStrings.KindApplication,"ExitIcon",AskToExit);
        }
        entries=PanelAction.Nest(entries,(UiText.Get(UiStrings.MenuCopy),"CopyIcon"),(UiText.Get(UiStrings.MenuDetails),"InfoIcon"),(UiText.Get(UiStrings.MenuIndex),"DatabaseIcon"),(UiText.Get(UiStrings.MenuWebWidgets),"GlobeIcon"));
        // Pinning follows the submenus under their line, without a heading for a single row.
        string personal=UiText.Get(UiStrings.MenuPersonalize);
        if(entries.Any(entry=>entry.Opens&&!entry.OnlyWhenSearching))entries=entries.Select(entry=>entry.Group==personal?entry with{Section=""}:entry).ToList();
        var subject=forResult?(ResultItem)Results.SelectedItem:null;
        actionPanel=new ActionPanel(wasCompact ? SettingsButton : ActionsButton,subject?.Title ?? UiText.Get(UiStrings.MenuActionsTitle),entries,wasCompact,
            subject is null?"":ResultLocation.Short(subject.Hit.Kind,subject.Hit.Path) is { Length: >0 } location?location:subject.Command is null?"":subject.Subtitle,subject?.Icon);
        if(!wasCompact&&ResultsIsland is {ActualHeight:>40})
        {
            double maxPanelHeight=Math.Max(180,ResultsIsland.ActualHeight-24);
            if(actionPanel.MaxHeight>maxPanelHeight)actionPanel.LimitHeight(maxPanelHeight);
        }
    }
    async Task CaptureSnapshotToClipboardAsync()
    {
        bool toggledSnip=false;
        try
        {
            if(liquidBackdrop is {IsEnabled:true,UseExcludeFromCapture:true,IsSuspended:false})
            {
                liquidBackdrop.ToggleSnipping();
                toggledSnip=true;
                await Task.Delay(70);
            }
            if(exiting||!IsVisible)return;
            UpdateLayout();
            var dpi=System.Windows.Media.VisualTreeHelper.GetDpi(this);
            var tl=PointToScreen(new Point(0,0));
            int left=(int)Math.Floor(tl.X);
            int top=(int)Math.Floor(tl.Y);
            int right=(int)Math.Ceiling(tl.X+ActualWidth*dpi.DpiScaleX);
            int bottom=(int)Math.Ceiling(tl.Y+ActualHeight*dpi.DpiScaleY);
            if(widgetsPanel is {IsOpen:true} wp && wp.Handle!=IntPtr.Zero && TryGetWindowRectPixels(wp.Handle,out int wl,out int wt,out int wr,out int wb))
            {
                left=Math.Min(left,wl);top=Math.Min(top,wt);
                right=Math.Max(right,wr);bottom=Math.Max(bottom,wb);
            }
            int width=Math.Max(1,right-left),height=Math.Max(1,bottom-top);
            using var bmp=new System.Drawing.Bitmap(width,height,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using(var g=System.Drawing.Graphics.FromImage(bmp))
                g.CopyFromScreen(left,top,0,0,new System.Drawing.Size(width,height),System.Drawing.CopyPixelOperation.SourceCopy);
            IntPtr hBitmap=bmp.GetHbitmap();
            try
            {
                var source=System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap,IntPtr.Zero,Int32Rect.Empty,System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                await SharedClipboard.SetImage(source);
            }
            finally{DeleteGdiObject(hBitmap);}
            Notify(UiText.Language.StartsWith("en",StringComparison.OrdinalIgnoreCase)
                ? "Screenshot copied to clipboard"
                : "Captura copiada al portapapeles");
        }
        catch(Exception error){FailureLog.RecordTolerated(error,"f8-clipboard-capture");}
        finally
        {
            if(toggledSnip&&!exiting)liquidBackdrop?.ToggleSnipping();
        }
    }
    [System.Runtime.InteropServices.DllImport("gdi32.dll",EntryPoint="DeleteObject")]
    static extern bool DeleteGdiObject(IntPtr hObject);
    [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="GetWindowRect")]
    static extern bool GetWindowRectNative(IntPtr hWnd,out Win32Rect rect);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct Win32Rect{public int Left,Top,Right,Bottom;}
    static bool TryGetWindowRectPixels(IntPtr hwnd,out int l,out int t,out int r,out int b)
    {
        if(GetWindowRectNative(hwnd,out var rc)&&rc.Right>rc.Left&&rc.Bottom>rc.Top){l=rc.Left;t=rc.Top;r=rc.Right;b=rc.Bottom;return true;}
        l=t=r=b=0;return false;
    }
    void SaveGlassSnapshot()
    {
        try
        {
            UpdateLayout();
            var dpi=System.Windows.Media.VisualTreeHelper.GetDpi(this);
            var image=new System.Windows.Media.Imaging.RenderTargetBitmap(
                (int)Math.Ceiling(ActualWidth*dpi.DpiScaleX),(int)Math.Ceiling(ActualHeight*dpi.DpiScaleY),
                dpi.PixelsPerInchX,dpi.PixelsPerInchY,System.Windows.Media.PixelFormats.Pbgra32);
            image.Render(this);
            var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
            var dir=System.IO.Directory.CreateDirectory(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),"Scout"));
            using(var file=System.IO.File.Create(System.IO.Path.Combine(dir.FullName,$"Scout-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png")))png.Save(file);
            NotifyDone(UiText.Get(UiStrings.SnapshotSaved));
        }
        catch(Exception error){FailureLog.RecordTolerated(error,"snapshot");NotifyFailure(UiText.Get(UiStrings.SnapshotFailed));}
    }

    PreferencesWindow? activePreferences;
    async void Window_KeyDown(object sender,KeyEventArgs e)
    {
        try
        {
            if(Keyboard.FocusedElement is ShortcutEditor {Listening:true})return;
            if(e.Key==Key.F8 && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Control or ModifierKeys.Shift)
            {
                e.Handled=true;
                if(e.IsRepeat)return;
                if(Keyboard.Modifiers==ModifierKeys.None)await CaptureSnapshotToClipboardAsync();
                else if(Keyboard.Modifiers==ModifierKeys.Shift)liquidBackdrop?.ToggleSnipping();
                else SaveGlassSnapshot();
                return;
            }
            if(e.Key==Key.Escape&&activePreferences?.CloseOpenChoice()==true){e.Handled=true;return;}
            if(e.Key==Key.F4&&Keyboard.Modifiers==ModifierKeys.Shift){e.Handled=true;if(!e.IsRepeat){actionPanel?.Close();await ToggleWidgets();}return;}
            if(actionPanel?.IsOpen==true)
            {
                if(e.Key==Key.OemComma&&Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;actionPanel.Close();Preferences();}
                return;
            }
            if(e.Key==Key.Escape&&IsDictationActive){e.Handled=true;CancelDictationSynchronously();return;}
            if(internalPageOpen){if(e.Key==Key.Escape){e.Handled=true;BackInternalPage();}return;}
            if(e.Key==Key.OemComma&&Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;Preferences();return;}
            if(e.Key==Key.F4&&Keyboard.Modifiers==ModifierKeys.None){e.Handled=true;ToggleNowPlaying();return;}
            if(e.Key==Key.Escape&&widgetsPanel is {Leaving:false} widgets){e.Handled=true;widgets.Leave();return;}
            if(e.Key==Key.Escape&&!previewOpen&&!webVisible&&LeaveFilters()){e.Handled=true;return;}
            if(e.Key==Key.Escape){e.Handled=true;if(previewOpen){BackFromPreview();return;}if(!webVisible&&LeaveBesideKeyboard())return;if(webVisible)ReturnToLauncher();else if(settings.CompactLauncher&&(QueryBox.Text.Length>0||showSuggestions)){QueryBox.Clear();showSuggestions=false;UpdateLauncherLayout();QueryBox.Focus();}else Hide();return;}
            if(previewOpen)return;
            if((e.Key==Key.Space&&Keyboard.Modifiers==ModifierKeys.Control)||(e.Key==Key.Space&&Results.IsKeyboardFocusWithin)){e.Handled=true;EnsureMediaExtractionConfigured();await ShowPreview();return;}
            if(Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.K){e.Handled=true;ShowActions();return;}
            if(webVisible)
            {
                if(e.Key==Key.Enter && QueryBox.IsKeyboardFocusWithin){e.Handled=true;var text=QueryBox.Text.Trim();if(text.StartsWith("web:",StringComparison.OrdinalIgnoreCase))text=text[4..].Trim();await Navigate(text.Length==0 ? "https://www.google.com/" : Queries.Google(text));}
                else if(Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.L){e.Handled=true;Address.Focus();Address.SelectAll();}
                return;
            }
            if((QueryBox.IsKeyboardFocusWithin || Results.IsKeyboardFocusWithin)&&Keyboard.Modifiers==ModifierKeys.Control&&e.Key==Key.C&&TryCopySelectedResult()){e.Handled=true;return;}
            if(e.Key==Key.Tab&&QueryBox.IsKeyboardFocusWithin&&StepFilter()){e.Handled=true;return;}
            if((QueryBox.IsKeyboardFocusWithin || Results.IsKeyboardFocusWithin)&&TryRunResultShortcut(e))return;
            if(e.Key==Key.Enter && QueryBox.IsKeyboardFocusWithin && LevelPanel.IsVisible && typedLevel is int level)
            {
                e.Handled=true;
                if(!e.IsRepeat)QueueLevel(level);
                return;
            }
            if(e.Key==Key.Enter && (QueryBox.IsKeyboardFocusWithin || Results.IsKeyboardFocusWithin)){e.Handled=true;if(compact){showSuggestions=true;UpdateLauncherLayout();searchTimer.Stop();await RefreshResults();if(showSuggestions&&!compact&&QueryBox.Text.Length==0)Results.Focus();return;}if(searchTimer.IsEnabled){searchTimer.Stop();await RefreshResults();}if(!e.IsRepeat&&QueryBox.IsKeyboardFocusWithin&&await TryWrittenOrder())return;await ExecuteSelected();}
            else if((e.Key is Key.Down or Key.Up) && (QueryBox.IsKeyboardFocusWithin || Results.IsKeyboardFocusWithin))
            {if(compact){showSuggestions=true;UpdateLauncherLayout();searchTimer.Stop();await RefreshResults();if(showSuggestions&&!compact&&QueryBox.Text.Length==0)Results.Focus();e.Handled=true;return;}scroller?.Stop();var delta=e.Key==Key.Down ? 1 : -1;if(Results.Items.Count>0){Results.SelectedIndex=Math.Clamp(Results.SelectedIndex+delta,0,Results.Items.Count-1);Results.ScrollIntoView(Results.SelectedItem);}e.Handled=true;}
        }
        catch(Exception error){FailureLog.RecordTolerated(error,"window-keydown");}
    }
    bool TryCopySelectedResult()
    {
        var selected=Results.SelectedItem as ResultItem;
        if(!DirectPathResolver.ShouldCopySelectedFile(QueryBox.IsKeyboardFocusWithin,QueryBox.SelectionLength,compact,selected?.Hit.Kind,selected?.Hit.Path))return false;
        CopySelectedFile(selected!.Hit.Path,selected.Hit.Kind==HitKinds.Folder).Observe("copy");
        return true;
    }
    async Task CopySelectedFile(string path,bool folder)
    {
        try
        {
            if(!await Task.Run(()=>folder?Directory.Exists(path):File.Exists(path))){NotifyFailure(UiText.Get(folder?UiStrings.FolderNoLongerAvailableOutside:UiStrings.FileNoLongerAvailable));return;}
            await SharedClipboard.SetFile(path);
            NotifyDone(UiText.Get(UiStrings.ClipboardFileCopied));
        }
        catch(Exception ex){NotifyFailure(PlainError.Text(ex,UiText.Language));}
    }
    void ReturnToLauncher()
    {
        if(!webVisible)return;
        webVisible=false;
        browserOverlay?.DetachAndHide();
        BrowserPanel.Visibility=Visibility.Collapsed;LauncherPanel.Visibility=Visibility.Visible;
        OpenButton.Visibility=Visibility.Visible;ActionsButton.Visibility=Visibility.Visible;Title="Scout";

        UpdateLauncherLayout();ClampWindow();QueryBox.Focus();UpdateStatus();
        SuspendBrowserAndScheduleTeardown();
    }
    Rect CurrentWorkArea()
    {
        var handle=new WindowInteropHelper(this).Handle;
        var area=System.Windows.Forms.Screen.FromHandle(handle).WorkingArea;
        var dpi=System.Windows.Media.VisualTreeHelper.GetDpi(this);
        return new Rect(area.Left/dpi.DpiScaleX,area.Top/dpi.DpiScaleY,area.Width/dpi.DpiScaleX,area.Height/dpi.DpiScaleY);
    }
    void ClampWindow()
    {
        if(WindowState!=WindowState.Normal)return;
        var area=CurrentWorkArea();
        Width=Math.Min(Width,area.Width);Height=Math.Min(Height,area.Height);
        Left=Math.Clamp(Left,area.Left,Math.Max(area.Left,area.Right-Width));Top=Math.Clamp(Top,area.Top,Math.Max(area.Top,area.Bottom-Height));
    }
    void SuspendBrowserAndScheduleTeardown(bool immediateSuspend = false)
    {
        if(exiting||(webVisible&&IsVisible))return;
        if(browser is null&&browserInitialization is null&&webTabs.Count==0)return;
        // Never freeze or tear down while any browser/widget tab is actively playing audio.
        foreach(var tab in webTabs.Values)
        {
            if(tab.CoreWebView2 is {IsDocumentPlayingAudio:true})
            {
                webIdleTeardownTimer.Stop();
                return;
            }
        }
        webIdleTeardownTimer.Stop();
        webIdleTeardownTimer.Start();
        if(immediateSuspend&&browser?.CoreWebView2 is {IsDocumentPlayingAudio:false} core)_ = SuspendBrowserCoreAsync(core);
    }
    async Task SuspendBrowserCoreAsync(CoreWebView2 core)
    {
        try
        {
            if(core.IsDocumentPlayingAudio)return;
            await core.TrySuspendAsync();
            if(!exiting&&webVisible&&IsVisible)core.Resume();
        }
        catch(Exception ex)when(ex is System.Runtime.InteropServices.COMException or ObjectDisposedException or InvalidOperationException){}
    }
    void ResumeBrowserAndCancelTeardown()
    {
        webIdleTeardownTimer.Stop();
        if(browser?.CoreWebView2 is {} core)
        {
            try{core.Resume();}
            catch(Exception ex)when(ex is System.Runtime.InteropServices.COMException or ObjectDisposedException or InvalidOperationException){}
        }
    }
    void TeardownIdleBrowser()
    {
        webIdleTeardownTimer.Stop();
        if(exiting||(webVisible&&IsVisible))return;
        // Keep unified browser/widget tabs suspended (~15-25 MiB) instead of destroying
        // active logins or interrupting any background tab that is actively playing audio.
        foreach(var tab in webTabs.Values)
        {
            if(tab.CoreWebView2 is {IsDocumentPlayingAudio:false} core)_ = SuspendBrowserCoreAsync(core);
        }
    }
    void DisposeBrowser()
    {
        browserGeneration++;
        browserInitialization=null;
        browserOverlay?.DetachAndHide();
        browser=null;
        BrowserHost.Children.Clear();
        foreach(var tab in webTabs.Values){try{tab.Dispose();}catch{}}
        webTabs.Clear();webTabInits.Clear();webTabOrder.Clear();activeWebTabId="browser";
        SharedWebEnvironment.Release(Path.Combine(ScoutSettings.DataDirectory,activeWebProfileFolder));
        ShowPageAddress("");SetWebStatus("");
    }
    void SetWebStatus(string? message)
    {
        // With nothing to say, the line tells how to go back.
        WebStatus.Text=string.IsNullOrWhiteSpace(message) ? UiText.Get(UiStrings.BrowserEscapeHint) : message;
    }
    void EvictOldestIdleWebTabIfFull(string incomingTabId)
    {
        while(webTabs.Count>=MaxLiveWebTabs)
        {
            string? victim=webTabOrder.FirstOrDefault(id=>!string.Equals(id,incomingTabId,StringComparison.OrdinalIgnoreCase)
                && webTabs.TryGetValue(id,out var w)&&w.CoreWebView2 is not {IsDocumentPlayingAudio:true});
            if(victim is null)break;
            if(webTabs.Remove(victim,out var disposed))
            {
                try{disposed.Dispose();}catch{}
            }
            webTabInits.Remove(victim);
            webTabOrder.Remove(victim);
        }
    }
    void TouchWebTabOrder(string tabId)
    {
        webTabOrder.RemoveAll(id=>string.Equals(id,tabId,StringComparison.OrdinalIgnoreCase));
        webTabOrder.Add(tabId);
    }
    void AttachBrowserHost(WebView2 webView)
    {
        if(PerPixelAlpha.Owns(this))
        {
            BrowserHost.Children.Clear();
            browserOverlay??=new HwndOverlayWindow(this);
            browserOverlay.AttachTarget(BrowserHost,webView);
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{if(!exiting&&webVisible)browserOverlay?.SyncBounds();}));
        }
        else
        {
            if(!BrowserHost.Children.Contains(webView))
            {
                BrowserHost.Children.Clear();
                BrowserHost.Children.Add(webView);
            }
        }
    }
    async Task EnsureBrowserTabAsync(string tabId,string profileFolder)
    {
        long generation=++browserGeneration;
        activeWebProfileFolder=profileFolder;
        EvictOldestIdleWebTabIfFull(tabId);
        var createdBrowser=new WebView2{DefaultBackgroundColor=System.Drawing.Color.FromArgb(32,32,34)};
        webTabs[tabId]=createdBrowser;
        TouchWebTabOrder(tabId);
        browser=createdBrowser;
        AttachBrowserHost(createdBrowser);
        var environment=await SharedWebEnvironment.GetAsync(Path.Combine(ScoutSettings.DataDirectory,profileFolder));
        if(exiting||!webTabs.TryGetValue(tabId,out var live)||!ReferenceEquals(live,createdBrowser)){try{createdBrowser.Dispose();}catch{}throw new OperationCanceledException();}
        await createdBrowser.EnsureCoreWebView2Async(environment);
        if(exiting||!webTabs.TryGetValue(tabId,out live)||!ReferenceEquals(live,createdBrowser)){try{createdBrowser.Dispose();}catch{}throw new OperationCanceledException();}
        var core=createdBrowser.CoreWebView2;
        await PagePermission.Sync(core);
        if(exiting||!webTabs.TryGetValue(tabId,out live)||!ReferenceEquals(live,createdBrowser)){try{createdBrowser.Dispose();}catch{}throw new OperationCanceledException();}
        core.Settings.AreHostObjectsAllowed=false;core.Settings.IsWebMessageEnabled=false;
        core.Settings.AreDefaultScriptDialogsEnabled=true;
        core.Settings.IsGeneralAutofillEnabled=true;
        core.Settings.IsPasswordAutosaveEnabled=true;
        core.Settings.AreDefaultContextMenusEnabled=true;
        WatchAddress(core,createdBrowser);
        core.DocumentTitleChanged+=(_,_)=>{if(webVisible&&ReferenceEquals(browser,createdBrowser))Title="Scout · "+core.DocumentTitle;};
        core.NavigationStarting+=(_,e)=>{if(!IsAllowedBrowserNavigation(e.Uri)){e.Cancel=true;if(ReferenceEquals(browser,createdBrowser))SetWebStatus(UiText.Get(UiStrings.BrowserBlocked));}};
        core.NewWindowRequested+=(_,e)=>
        {
            if(!BrowserPopupWindow.IsAllowedPopupUri(e.Uri)){e.Handled=true;return;}
            var popup=new BrowserPopupWindow(this,"Scout · "+Title);
            popup.AttachNewWindow(environment,e);
        };
        PagePermission.Watch(core,()=>!exiting&&webVisible&&IsVisible&&ReferenceEquals(browser,createdBrowser)?this:null);
        core.NavigationCompleted+=(_,e)=>
        {
            if(ReferenceEquals(browser,createdBrowser))
            {
                SetWebStatus(e.IsSuccess ? "" : UiText.Get(UiStrings.BrowserLoadError,e.WebErrorStatus));
                if(e.IsSuccess)_ = ApplyAutoFitZoomAsync(createdBrowser,core);
            }
        };
        core.IsDocumentPlayingAudioChanged+=(_,_)=>
        {
            // The next song has started: the silence between the two must not put the page to sleep later.
            if(core.IsDocumentPlayingAudio)webIdleTeardownTimer.Stop();
            if(!exiting&&(!webVisible||!IsVisible||!ReferenceEquals(browser,createdBrowser))&&!core.IsDocumentPlayingAudio)
            {
                SuspendBrowserAndScheduleTeardown(immediateSuspend:false);
            }
        };
        createdBrowser.SizeChanged+=(_,_)=>{if(!exiting&&webVisible&&ReferenceEquals(browser,createdBrowser)&&createdBrowser.CoreWebView2 is {} activeCore)_ = ApplyAutoFitZoomAsync(createdBrowser,activeCore);};
        createdBrowser.PreviewKeyDown+=(_,e)=>
        {
            if(e.Key==Key.Escape){e.Handled=true;ReturnToLauncher();return;}
            if((Keyboard.Modifiers&ModifierKeys.Control)!=0)
            {
                if(e.Key is Key.OemMinus or Key.Subtract){e.Handled=true;manualBrowserZoom=true;createdBrowser.ZoomFactor=Math.Clamp(createdBrowser.ZoomFactor-0.1,0.5,2.0);return;}
                if(e.Key is Key.OemPlus or Key.Add){e.Handled=true;manualBrowserZoom=true;createdBrowser.ZoomFactor=Math.Clamp(createdBrowser.ZoomFactor+0.1,0.5,2.0);return;}
                if(e.Key is Key.D0 or Key.NumPad0){e.Handled=true;manualBrowserZoom=false;createdBrowser.ZoomFactor=1.0;if(createdBrowser.CoreWebView2 is {} activeCore)_ = ApplyAutoFitZoomAsync(createdBrowser,activeCore);return;}
            }
        };
        if(!exiting&&(!webVisible||!IsVisible)&&!core.IsDocumentPlayingAudio)SuspendBrowserAndScheduleTeardown(immediateSuspend:false);
    }
    async Task Navigate(string url,string profileFolder="WebProfile",string? windowTitle=null,bool reuseSameOrigin=false,string tabId="browser")
    {
        if(!Queries.IsWeb(url))return;if(previewOpen)ClosePreview();
        CancelBackgroundBootGrace();
        if(!string.Equals(activeWebProfileFolder,profileFolder,StringComparison.OrdinalIgnoreCase)&&webTabs.Count>0)DisposeBrowser();
        activeWebTabId=tabId;
        webVisible=true;
        if(webTabs.TryGetValue(tabId,out var existingTab))
        {
            browser=existingTab;
            browserInitialization=webTabInits.GetValueOrDefault(tabId);
            TouchWebTabOrder(tabId);
        }
        else
        {
            browser=null;
            browserInitialization=null;
        }
        ResumeBrowserAndCancelTeardown();UpdateLauncherLayout();LauncherPanel.Visibility=Visibility.Collapsed;BrowserPanel.Visibility=Visibility.Visible;OpenButton.Visibility=Visibility.Collapsed;ActionsButton.Visibility=Visibility.Collapsed;if(!string.IsNullOrWhiteSpace(windowTitle))Title="Scout · "+windowTitle;UpdateStatus();ClampWindow();
        if(browser is not null)
        {
            AttachBrowserHost(browser);
            ShowPageAddress(browser.Source?.ToString()??url);
        }
        try
        {
            if(!webTabInits.TryGetValue(tabId,out var initTask)||initTask.IsFaulted||initTask.IsCanceled)
            {
                initTask=EnsureBrowserTabAsync(tabId,profileFolder);
                webTabInits[tabId]=initTask;
            }
            browserInitialization=initTask;
            await initTask;
            if(!exiting&&webTabs.TryGetValue(tabId,out var activeTab)&&ReferenceEquals(browser,activeTab)&&activeTab.CoreWebView2 is {} core)
            {
                if(reuseSameOrigin&&IsSameWebOrigin(core.Source,url))
                {
                    ShowPageAddress(core.Source);
                    _ = ApplyAutoFitZoomAsync(activeTab,core);
                    return;
                }
                manualBrowserZoom=false;
                activeTab.ZoomFactor=1.0;
                core.Navigate(url);
            }
        }
        catch(OperationCanceledException){}
        catch(Exception ex)
        {
            if(webTabs.Remove(tabId,out var broken)){try{broken.Dispose();}catch{}}
            webTabInits.Remove(tabId);webTabOrder.Remove(tabId);
            if(string.Equals(activeWebTabId,tabId,StringComparison.OrdinalIgnoreCase)){browser=null;browserInitialization=null;}
            SetWebStatus(UiText.Get(UiStrings.ErrorBrowser,PlainError.Text(ex,UiText.Language)));
        }
    }
    async Task ApplyAutoFitZoomAsync(WebView2 webView,CoreWebView2 core)
    {
        if(exiting||manualBrowserZoom||!webVisible)return;
        try
        {
            // Give SPAs (Spotify, YouTube, WhatsApp) a brief beat to lay out their top bar.
            await Task.Delay(180);
            if(exiting||manualBrowserZoom||!webVisible||!ReferenceEquals(browser,webView)||webView.CoreWebView2!=core)return;
            double viewportWidth=BrowserHost.ActualWidth;
            if(viewportWidth<240)return;
            string raw=await core.ExecuteScriptAsync("Math.max(document.documentElement?document.documentElement.scrollWidth:0,document.body?document.body.scrollWidth:0)");
            if(!double.TryParse(raw,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double scrollWidth)||scrollWidth<=0)return;
            double currentZoom=webView.ZoomFactor>0?webView.ZoomFactor:1.0;
            double cssViewport=viewportWidth/currentZoom;
            if(scrollWidth>cssViewport+14)
            {
                double targetZoom=Math.Clamp((viewportWidth/(scrollWidth+8)),0.65,1.0);
                if(Math.Abs(targetZoom-currentZoom)>=0.03)webView.ZoomFactor=targetZoom;
            }
            else if(currentZoom<0.99&&scrollWidth<=viewportWidth)
            {
                webView.ZoomFactor=1.0;
            }
        }
        catch{}
    }
    static bool IsSameWebOrigin(string? currentUrl,string targetUrl)
    {
        if(string.IsNullOrWhiteSpace(currentUrl)||string.IsNullOrWhiteSpace(targetUrl))return false;
        if(!Uri.TryCreate(currentUrl,UriKind.Absolute,out var current)||!Uri.TryCreate(targetUrl,UriKind.Absolute,out var target))return false;
        return string.Equals(current.Scheme,target.Scheme,StringComparison.OrdinalIgnoreCase)
            && string.Equals(current.Host,target.Host,StringComparison.OrdinalIgnoreCase)
            && current.Port==target.Port;
    }
    internal static bool IsAllowedBrowserNavigation(string? uri)
    {
        if(string.IsNullOrWhiteSpace(uri))return false;
        return Queries.IsWeb(uri)
            || string.Equals(uri,"about:blank",StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri,"about:srcdoc",StringComparison.OrdinalIgnoreCase)
            || uri.StartsWith("blob:https://",StringComparison.OrdinalIgnoreCase);
    }
    Task OpenWebWidgetAsync(WebWidgetDescriptor widget)
    {
        if(!WebWidgetCatalog.IsAllowedWidgetUrl(widget.Url))return Task.CompletedTask;
        // Dedicated tab per widget (max 3 live tabs sharing WebProfile) so playing music
        // in YouTube Music / Spotify / Apple Music continues uninterrupted when opening WhatsApp or Calendar.
        return Navigate(widget.Url,profileFolder:"WebProfile",windowTitle:widget.Title,reuseSameOrigin:true,tabId:widget.Id);
    }
    bool IsDictationActive=>dictation?.State is DictationState.Starting or DictationState.Listening or DictationState.Transcribing;
    void CancelDictationSynchronously()
    {
        dictation?.Cancel();
        ApplyDictateButtonVisual(DictationState.Idle);
    }
    void EnsureMediaExtractionConfigured()
    {
        if(exiting||mediaContentReader is not null)return;
        ConfigureMediaExtraction();
    }
    void EnsureDictationController()
    {
        if(dictation is not null&&dictationEnhancerEnabled==settings.SpeechEnhancerEnabled)return;
        if(dictation is not null)
        {
            dictation.EventRaised-=OnDictationEvent;
            dictation.AudioLevelChanged-=OnDictationAudioLevelChanged;
            dictation.Dispose();
            dictation=null;
        }
        dictationEnhancer?.Dispose();
        dictationEnhancer=settings.SpeechEnhancerEnabled?new FastDpdfNetEnhancer(new SpeechEnhancerOptions(Enabled:true)):null;
        dictationEnhancerEnabled=settings.SpeechEnhancerEnabled;
        dictation=new DictationController(speechEnhancer:dictationEnhancer);
        dictation.EventRaised+=OnDictationEvent;
        dictation.AudioLevelChanged+=OnDictationAudioLevelChanged;
    }
    async void Dictate_Click(object sender,RoutedEventArgs e)
    {
        try
        {
            CancelBackgroundBootGrace();
            EnsureDictationController();
            if(dictation is null)return;
            if(dictation.State is DictationState.Starting or DictationState.Listening)
            {
                await dictation.StopAndFinalizeAsync();
                return;
            }
            if(dictation.State==DictationState.Transcribing)
            {
                CancelDictationSynchronously();
                return;
            }
            await StartDictationAsync();
        }
        catch(Exception error)
        {
            FailureLog.RecordTolerated(error,"dictation-click");
            ApplyDictateButtonVisual(DictationState.Idle);
            NotifyFailure(UiText.Get(UiStrings.ErrorDictation,PlainError.Text(error,UiText.Language)));
        }
    }
    Task StartDictationAsync(bool fromWakeWord=false)
    {
        EnsureDictationController();
        if(dictation is null)return Task.CompletedTask;
        var options=new DictationOptions(
            Language:string.IsNullOrWhiteSpace(settings.SpeechLanguage)?"auto":settings.SpeechLanguage,
            DeviceId:string.IsNullOrWhiteSpace(settings.MicrophoneId)?null:settings.MicrophoneId);
        wakeDictation=fromWakeWord;
        wakeEndRequested=0;wakeNoiseFloor=1f;voiceSeen=false;
        wakeStartTick=wakeLastVoiceTick=Environment.TickCount64;
        return dictation.StartListeningAsync(options,precedingAudio:fromWakeWord&&wakeWordService is { } listener?listener.SnapshotRecentAudio:null);
    }
    void OnDictationEvent(DictationEvent evt)
    {
        if(exiting||Dispatcher.HasShutdownStarted)return;
        Dispatcher.BeginInvoke(new Action(()=>
        {
            if(exiting)return;
            ApplyDictateButtonVisual(evt.State);
            switch(evt.State)
            {
                case DictationState.Starting:
                    BrandMascot.Typing(true);
                    break;
                case DictationState.Listening:
                    BrandMascot.Typing(true);
                    if(evt.Text.Length==0)
                    {
                        dictationHeard=false;
                    }
                    else
                    {
                        dictationHeard=true;voiceSeen=true;wakeLastVoiceTick=Environment.TickCount64; // New words: still talking.
                    }
                    if(!string.IsNullOrWhiteSpace(evt.Text))
                    {
                        string partial=wakeDictation?WakeWordListenerService.StripWakePhrase(evt.Text):evt.Text.Trim();
                        if(partial.Length==0)break;
                        if(activeVoiceEnrollmentView is not null)
                        {
                            activeVoiceEnrollmentView.SetLiveTranscript(partial);
                        }
                        else if(!string.Equals(QueryBox.Text,partial,StringComparison.Ordinal))
                        {
                            QueryBox.Text=partial;
                            QueryBox.CaretIndex=partial.Length;
                        }
                    }
                    break;
                case DictationState.Finalized:
                    BrandMascot.Typing(false);
                    // Hands-free, silence after the phrase is a change of mind; with the button it is a failure to explain.
                    if(string.IsNullOrWhiteSpace(evt.Text)&&!wakeDictation&&!dictationHeard)SayNothingHeard(evt.ErrorCode);
                    if(!string.IsNullOrWhiteSpace(evt.Text))
                    {
                        if(wakeDictation&&VoiceIntentPolicy.IsBareWakePhrase(evt.Text))break;
                        string finalText=wakeDictation?VoiceIntentPolicy.ExtractCommandAfterWakePhrase(evt.Text):evt.Text.Trim();
                        if(finalText.Length==0)break;
                        if(activeVoiceEnrollmentView is not null)
                        {
                            activeVoiceEnrollmentView.SetLiveTranscript(finalText);
                        }
                        else
                        {
                            if(!string.Equals(QueryBox.Text,finalText,StringComparison.Ordinal))
                                QueryBox.Text=finalText;
                            QueryBox.CaretIndex=QueryBox.Text.Length;
                            QueryBox.Focus();
                            Keyboard.Focus(QueryBox);
                            ResolveVoiceIntentAsync(finalText).Observe("voice-intent");
                        }
                    }
                    break;
                case DictationState.Cancelled:
                case DictationState.Idle:
                    BrandMascot.Typing(false);
                    break;
                case DictationState.Error:
                    BrandMascot.Typing(false);
                    FailureLog.Record(new InvalidOperationException("dictation"),"dictation",component:"dictation",stateTransition:evt.ErrorCode??"error");
                    NotifyFailure(MapDictationError(evt.ErrorCode),RetryDictation);
                    break;
            }
        }));
    }
    bool dictationHeard;
    void RetryDictation()=>StartDictationAsync().Observe("dictation-retry");
    void SayNothingHeard(string? code)
    {
        FailureLog.Record(new InvalidOperationException("dictation"),"dictation",component:"dictation",stateTransition:code??"empty");
        if(code==DictationController.NoAudio)
            NotifyFailure(UiText.Get(UiStrings.VoiceNoAudio,dictation?.MicrophoneName??UiText.Get(UiStrings.SettingsMicrophoneDefault)),RetryDictation);
        else NotifyFailure(UiText.Get(UiStrings.VoiceNoSpeech),RetryDictation);
    }
    bool wakeDictation;
    int wakeEndRequested;
    long wakeStartTick,wakeLastVoiceTick;
    float wakeNoiseFloor;
    bool voiceSeen;
    /// <summary>Nobody has to press Stop: it finishes after a pause, and then the order is understood. Hands-free, after
    /// 15 s at most. With the button, 60 s, and 6 s without a voice end it with the reason.</summary>
    void EndDictationOnSilence(float level)
    {
        if(dictation is null)return;
        long now=Environment.TickCount64;
        wakeNoiseFloor=Math.Min(wakeNoiseFloor*1.002f,Math.Max(level,0.0005f));
        if(level>Math.Max(0.006f,wakeNoiseFloor*3f)){wakeLastVoiceTick=now;voiceSeen=true;}
        bool paused=wakeDictation?now-wakeStartTick>2500&&now-wakeLastVoiceTick>1400
            :voiceSeen?now-wakeStartTick>2500&&now-wakeLastVoiceTick>1800:now-wakeStartTick>6000;
        if(!paused&&now-wakeStartTick<(wakeDictation?15000:58000))return;
        if(Interlocked.Exchange(ref wakeEndRequested,1)!=0)return;
        dictation.StopAndFinalizeAsync().Observe("dictation-end");
    }
    void OnDictationAudioLevelChanged(float level)
    {
        if(!exiting)EndDictationOnSilence(level);
        if(exiting||Dispatcher.HasShutdownStarted||!windowVisible)return;
        float clamped=Math.Clamp(level,0f,1f);
        Volatile.Write(ref pendingDictationLevel,clamped);
        long now=Environment.TickCount64;
        if(now-Volatile.Read(ref lastDictationLevelTick)<50)return;
        if(Interlocked.CompareExchange(ref dictationLevelQueued,1,0)!=0)return;
        Volatile.Write(ref lastDictationLevelTick,now);
        Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(()=>
        {
            Volatile.Write(ref dictationLevelQueued,0);
            if(exiting||DictateButton is null)return;
            if(dictation?.State!=DictationState.Listening)
            {
                ResetDictateButtonLevelVisual();
                return;
            }
            float current=Volatile.Read(ref pendingDictationLevel);
            double boosted=Math.Clamp(Math.Sqrt(current)*1.15,0.0,1.0);
            DictateButton.Opacity=0.72+0.28*boosted;
            if(LiquidSpring.MotionEnabled)
            {
                if(DictateButton.RenderTransform is not System.Windows.Media.ScaleTransform scale)
                {
                    scale=new System.Windows.Media.ScaleTransform(1.0,1.0);
                    DictateButton.RenderTransformOrigin=new Point(0.5,0.5);
                    DictateButton.RenderTransform=scale;
                }
                double factor=1.0+0.12*boosted;
                scale.ScaleX=factor;
                scale.ScaleY=factor;
            }
        }));
    }
    void ResetDictateButtonLevelVisual()
    {
        if(DictateButton is null)return;
        DictateButton.ClearValue(UIElement.OpacityProperty);
        if(DictateButton.RenderTransform is System.Windows.Media.ScaleTransform scale)
        {
            scale.ScaleX=1.0;
            scale.ScaleY=1.0;
        }
    }
    bool dictateShownActive;
    /// <summary>What dictation is doing goes in the empty bar, where the words will be, and not in a notice.</summary>
    void ApplyDictationHint(DictationState state)
    {
        UiString? hint=state switch
        {
            DictationState.Starting or DictationState.Listening=>dictation?.IsEngineReady==false?UiStrings.VoicePreparing:UiStrings.VoiceListening,
            DictationState.Transcribing=>UiStrings.VoiceTranscribing,
            _=>null
        };
        if(hint is {} text)Placeholder.Text=UiText.Get(text);
        else Placeholder.SetResourceReference(TextBlock.TextProperty,"Ui.Search.Placeholder");
    }
    void ApplyDictateButtonVisual(DictationState state)
    {
        ApplyDictationHint(state);
        if(DictateButton is null)return;
        if(state!=DictationState.Listening)ResetDictateButtonLevelVisual();
        bool active=state is DictationState.Starting or DictationState.Listening or DictationState.Transcribing;
        if(active&&!dictateShownActive)Glass.IconBend.Tap(DictateButton);
        dictateShownActive=active;
        DictateButton.ToolTip=UiText.Get(active?UiStrings.VoiceDictateStopHint:UiStrings.VoiceDictateHint);
        if(active)
        {
            DictateButton.SetResourceReference(ContentControl.ContentProperty,"StopIcon");
            DictateButton.ClearValue(ContentControl.ContentTemplateProperty);
            DictateButton.SetResourceReference(Control.BackgroundProperty,"AccentSoft");
            DictateButton.SetResourceReference(Control.BorderBrushProperty,"Accent");
        }
        else
        {
            DictateButton.SetResourceReference(ContentControl.ContentProperty,"MicMaterialIcon");
            DictateButton.SetResourceReference(ContentControl.ContentTemplateProperty,"MaterialSymbolIconTemplate");
            DictateButton.Background=System.Windows.Media.Brushes.Transparent;
            DictateButton.BorderBrush=System.Windows.Media.Brushes.Transparent;
        }
    }
    static string MapDictationError(string? code)=>code switch
    {
        "mic_access_denied" or "mic_permission_denied"=>UiText.Get(UiStrings.VoiceErrorMicDenied),
        "mic_unavailable" or "mic_not_found" or "mic_in_use" or "mic_disconnected"=>UiText.Get(UiStrings.VoiceErrorMicUnavailable),
        "speech_runtime_unavailable"=>UiText.Get(UiStrings.VoiceErrorRuntimeUnavailable),
        "artifact_verification_failed" or "whisper_abi_mismatch"=>UiText.Get(UiStrings.VoiceErrorRuntimeDamaged),
        _=>UiText.Get(UiStrings.VoiceErrorGeneric,string.IsNullOrWhiteSpace(code)?"error":code)
    };
    internal event Action<WakeWordCandidateEvent>? VoiceSessionDetected;
    internal event Action<WakeWordConfirmationEvent>? VoiceSessionConfirmed;
    internal event Action<WakeWordConfirmationEvent>? VoiceSessionCancelled;
    internal event Action<VoiceIntentResult>? VoiceIntentResolved;

    VoiceIntentEngine? voiceIntentEngine;
    string? wakeCandidateShownToken;

    VoiceIntentEngine EnsureVoiceIntentEngine() =>
        voiceIntentEngine ??= new VoiceIntentEngine(embedText: EmbedVoiceIntentTextAsync);

    async Task<float[]?> EmbedVoiceIntentTextAsync(string text,CancellationToken ct)
    {
        if(exiting||!settings.SemanticEnabled)return null;
        try
        {
            var session=semanticWorker;
            if(session is null)return null;
            var vectors=await session.Embed([text],"query",ct).ConfigureAwait(false);
            return vectors.Length>0?vectors[0]:null;
        }
        catch{return null;}
    }

    async Task ResolveVoiceIntentAsync(string utterance)
    {
        try
        {
            if(TryTimerOrder(utterance)||TrySongOrder(utterance))return;
            var intent=await EnsureVoiceIntentEngine().ResolveAsync(utterance,CancellationToken.None).ConfigureAwait(false);
            if(exiting||Dispatcher.HasShutdownStarted)return;
            _=Dispatcher.BeginInvoke(new Action(()=>
            {
                if(exiting)return;
                VoiceIntentResolved?.Invoke(intent);
                // What was written in the meantime is what counts now.
                if(string.Equals(QueryBox.Text.Trim(),utterance.Trim(),StringComparison.Ordinal))RunVoiceOrder(intent).Observe("voice-order");
            }));
        }
        catch(Exception ex){FailureLog.RecordTolerated(ex,"voice-intent");}
    }

    internal void ConfigureWakeWordService()
    {
        if(exiting||ManualInitialization)return;
        AudioCaptureService.EnsureNativeRmsAcceleratorRegistered();
        if(wakeWordService is not null)
        {
            wakeWordService.WakeWordDetected-=OnWakeWordDetected;
            wakeWordService.WakeWordConfirmed-=OnWakeWordConfirmed;
            wakeWordService.WakeWordCancelled-=OnWakeWordCancelled;
            wakeWordService.WakeWordTriggered-=OnWakeWordTriggered;
            wakeWordService.Dispose();
            wakeWordService=null;
        }
        wakeWordEnhancer?.Dispose();
        wakeWordEnhancer=null;
        StopWakeVerifyWorker();
        if(!settings.WakeWordEnabled||string.IsNullOrWhiteSpace(settings.WakeWordProfileJson))return;
        VoiceWakeProfile profile;
        try{profile=VoiceWakeProfile.FromJson(settings.WakeWordProfileJson);}
        catch{return;}
        var engine=new AcousticWakeWordEngine(profile);
        wakeWordEnhancer=settings.SpeechEnhancerEnabled?new FastDpdfNetEnhancer(new SpeechEnhancerOptions(Enabled:true)):null;
        wakeWordService=new WakeWordListenerService(engine,speechEnhancer:wakeWordEnhancer);
        EnsureDictationController();
        var gpuPolicy=ResolveVoiceGpuPolicy();
        var verifyOptions=new DictationOptions(
            Language:string.IsNullOrWhiteSpace(settings.SpeechLanguage)?"auto":settings.SpeechLanguage,
            IdleTimeout:gpuPolicy.IdleTimeout,
            UseGpu:gpuPolicy.UseGpu,
            GpuDevice:gpuPolicy.GpuDevice);
        if(dictation?.AreSpeechAssetsAvailable(verifyOptions)!=true)
        {
            // Without Whisper every acoustic hit would open dictation unconfirmed, only to fail there anyway.
            wakeWordService.Dispose();wakeWordService=null;
            NotifyFailure(UiText.Get(UiStrings.VoiceErrorRuntimeUnavailable));
            return;
        }
        wakeWordService.RequireVerification=true;
        wakeWordService.CandidateTailSeconds=0.4;
        wakeWordService.VerificationWindowSeconds=WakeWordOptions.DefaultPreRollSeconds;
        wakeWordService.Stage2VerificationTimeout=TimeSpan.FromSeconds(4);
        wakeWordService.PhraseVerifier=(pcm16k,ct)=>VerifyWakePhraseWithWhisperAsync(pcm16k,verifyOptions,ct);
        wakeWordService.WakeWordDetected+=OnWakeWordDetected;
        wakeWordService.WakeWordConfirmed+=OnWakeWordConfirmed;
        wakeWordService.WakeWordCancelled+=OnWakeWordCancelled;
        wakeWordService.WakeWordTriggered+=OnWakeWordTriggered;
        wakeWordService.Enable(new WakeWordOptions(
            Enabled:true,
            Phrase:profile.Phrase,
            // Whisper confirms every candidate in parallel, so Stage 1 favours recall on CPU.
            Sensitivity:0.92f,
            PreRollSeconds:WakeWordOptions.DefaultPreRollSeconds,
            DeviceId:string.IsNullOrWhiteSpace(settings.MicrophoneId)?null:settings.MicrophoneId));
    }
    VoiceGpuDeviceChoice ResolveVoiceGpuPolicy() => VoiceGpuPolicy.Resolve(new VoiceGpuEnvironment(
        OnBattery:SemanticPower.OnBattery()==true,
        HasDiscreteGpu:NativeGpuProbe.HasNvidiaGpu(),
        PreferGpu:!string.Equals(settings.SemanticNativeDevice,NativeDevices.Cpu,StringComparison.OrdinalIgnoreCase)));
    async Task<bool> VerifyWakePhraseWithWhisperAsync(float[] pcm16k,DictationOptions options,CancellationToken ct)
    {
        if(exiting||pcm16k.Length==0||!PcmAudioResampler.HasSpeechActivity(pcm16k))return false;
        bool entered=false;
        try
        {
            await wakeVerifyGate.WaitAsync(ct).ConfigureAwait(false);
            entered=true;
            if(exiting)return false;
            var proc=await EnsureWakeVerifyWorkerLockedAsync(options).ConfigureAwait(false);
            if(proc is null)return false;
            byte[] requestBody=DictationFraming.EncodeTranscribe(options.NormalizedLanguage(),pcm16k);
            try
            {
                await DictationFraming.WriteFrameAsync(
                    proc.StandardInput.BaseStream,
                    DictationMessageKind.Transcribe,
                    requestBody,
                    DictationFraming.MaxTranscribeFrameBytes,
                    ct).ConfigureAwait(false);
                var response=await DictationFraming.ReadFrameAsync(
                    proc.StandardOutput.BaseStream,
                    DictationFraming.MaxResponseFrameBytes,
                    ct).ConfigureAwait(false);
                if(response is null)
                {
                    StopWakeVerifyWorkerLocked();
                    return false;
                }
                if(response.Value.Kind!=DictationMessageKind.Transcript)return false;
                string transcript=DictationFraming.DecodeTranscript(response.Value.Body);
                return WakeWordListenerService.MatchesWakePhraseTranscript(transcript);
            }
            catch(OperationCanceledException)
            {
                StopWakeVerifyWorkerLocked();
                return false;
            }
            catch(IOException)
            {
                StopWakeVerifyWorkerLocked();
                return false;
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(requestBody);
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            if(entered)wakeVerifyGate.Release();
        }
    }
    async Task PrewarmWakeVerifierAsync(DictationOptions options)
    {
        await wakeVerifyGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if(exiting)return;
            var proc=await EnsureWakeVerifyWorkerLockedAsync(options).ConfigureAwait(false);
            if(proc is null)return;
            // The first inference compiles GPU shaders; pay for it now rather than on the first real phrase.
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                await DictationFraming.WriteFrameAsync(proc.StandardInput.BaseStream,DictationMessageKind.Transcribe,
                    DictationFraming.EncodeTranscribe(options.NormalizedLanguage(),new float[16000]),DictationFraming.MaxTranscribeFrameBytes,deadline.Token).ConfigureAwait(false);
                await DictationFraming.ReadFrameAsync(proc.StandardOutput.BaseStream,DictationFraming.MaxResponseFrameBytes,deadline.Token).ConfigureAwait(false);
            }
            catch{StopWakeVerifyWorkerLocked();}
        }
        finally{wakeVerifyGate.Release();}
    }
    async Task<System.Diagnostics.Process?> EnsureWakeVerifyWorkerLockedAsync(DictationOptions options)
    {
        // Loading has its own deadline: a phrase timeout must not kill a half-loaded worker, or it never gets warm.
        if(wakeVerifyWorker is { HasExited: false })return wakeVerifyWorker;
        StopWakeVerifyWorkerLocked();
        var gpuPolicy=ResolveVoiceGpuPolicy();
        var effectiveOptions=options with
        {
            UseGpu=gpuPolicy.UseGpu,
            GpuDevice=gpuPolicy.GpuDevice,
            IdleTimeout=gpuPolicy.IdleTimeout
        };
        DictationWorkerInit? init=DictationController.ResolveSpeechAssets(effectiveOptions,speechModelChoice:"whisper-base",dataDirectory:ScoutSettings.DataDirectory);
        if(init is null)return null;
        // Loaded on demand on the discrete GPU (or CPU fallback on battery/no-RTX) and unloaded automatically after idle.
        init=init with { IdleTimeoutSeconds=(int)gpuPolicy.IdleTimeout.TotalSeconds,InitialPrompt="Oye Scout. Hey Scout." };
        using var startup=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct=startup.Token;
        string workerExe=Environment.ProcessPath??Path.Combine(AppContext.BaseDirectory,"Scout.exe");
        var startInfo=new System.Diagnostics.ProcessStartInfo(workerExe)
        {
            UseShellExecute=false,
            CreateNoWindow=true,
            RedirectStandardInput=true,
            RedirectStandardOutput=true,
            RedirectStandardError=true,
            WorkingDirectory=Path.GetDirectoryName(workerExe)??AppContext.BaseDirectory
        };
        startInfo.ArgumentList.Add("--dictation-worker");
        var proc=System.Diagnostics.Process.Start(startInfo);
        if(proc is null)return null;
        wakeVerifyWorker=proc;
        try
        {
            wakeVerifyJob=new ProcessResourceJob(2L*1024*1024*1024,60);
            wakeVerifyJob.Assign(proc);
            _=DrainWakeVerifyStderrAsync(proc.StandardError);
            byte[] initPayload=DictationFraming.EncodeInit(init);
            await DictationFraming.WriteFrameAsync(
                proc.StandardInput.BaseStream,
                DictationMessageKind.Init,
                initPayload,
                DictationFraming.MaxControlFrameBytes,
                ct).ConfigureAwait(false);
            var reply=await DictationFraming.ReadFrameAsync(
                proc.StandardOutput.BaseStream,
                DictationFraming.MaxResponseFrameBytes,
                ct).ConfigureAwait(false);
            if(reply is null||reply.Value.Kind!=DictationMessageKind.Ready)
            {
                StopWakeVerifyWorkerLocked();
                return null;
            }
            return proc;
        }
        catch
        {
            StopWakeVerifyWorkerLocked();
            return null;
        }
    }
    static async Task DrainWakeVerifyStderrAsync(StreamReader reader)
    {
        char[] buf=new char[512];
        try{while(await reader.ReadAsync(buf.AsMemory()).ConfigureAwait(false)>0){}}
        catch{}
    }
    void StopWakeVerifyWorker()
    {
        if(!wakeVerifyGate.Wait(250))
        {
            StopWakeVerifyWorkerLocked();
            return;
        }
        try{StopWakeVerifyWorkerLocked();}
        finally{wakeVerifyGate.Release();}
    }
    void StopWakeVerifyWorkerLocked()
    {
        var proc=Interlocked.Exchange(ref wakeVerifyWorker,null);
        if(proc is not null)
        {
            try{if(!proc.HasExited)proc.Kill(entireProcessTree:true);}catch{}
            try{proc.Dispose();}catch{}
        }
        var job=Interlocked.Exchange(ref wakeVerifyJob,null);
        try{job?.Dispose();}catch{}
    }
    void OnWakeWordDetected(WakeWordCandidateEvent candidate)
    {
        if(exiting||Dispatcher.HasShutdownStarted)return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>
        {
            if(exiting)return;
            VoiceSessionDetected?.Invoke(candidate);
            if(!IsVisible&&!IsDictationActive)
            {
                wakeCandidateShownToken=candidate.SessionToken;
                ShowScout();
            }
        }));
    }
    void OnWakeWordConfirmed(WakeWordConfirmationEvent confirmation)
    {
        if(exiting||Dispatcher.HasShutdownStarted)return;
        Dispatcher.BeginInvoke(new Action(()=>
        {
            if(exiting)return;
            if(string.Equals(wakeCandidateShownToken,confirmation.SessionToken,StringComparison.Ordinal))
                wakeCandidateShownToken=null;
            VoiceSessionConfirmed?.Invoke(confirmation);
        }));
    }
    void OnWakeWordCancelled(WakeWordConfirmationEvent cancellation)
    {
        if(exiting||Dispatcher.HasShutdownStarted)return;
        Dispatcher.BeginInvoke(new Action(()=>
        {
            if(exiting)return;
            VoiceSessionCancelled?.Invoke(cancellation);
            if(string.Equals(wakeCandidateShownToken,cancellation.SessionToken,StringComparison.Ordinal))
            {
                wakeCandidateShownToken=null;
                if(IsVisible&&!IsDictationActive&&string.IsNullOrWhiteSpace(QueryBox.Text))
                    Hide();
            }
        }));
    }
    void OnWakeWordTriggered(WakeWordTriggerEvent trigger)
    {
        if(exiting||Dispatcher.HasShutdownStarted)return;
        Dispatcher.BeginInvoke(new Action(()=>
        {
            if(exiting||IsDictationActive)return;
            wakeCandidateShownToken=null;
            ShowScout();
            StartDictationAsync(fromWakeWord:true).Observe("wakeword-dictation");
        }));
    }
    async Task<string?> TranscribeEnrollmentSnippetAsync(float[] pcm16k,DictationOptions options,CancellationToken ct)
    {
        if(exiting||pcm16k.Length==0||!PcmAudioResampler.HasSpeechActivity(pcm16k))return null;
        bool entered=false;
        try
        {
            await wakeVerifyGate.WaitAsync(ct).ConfigureAwait(false);
            entered=true;
            if(exiting)return null;
            var proc=await EnsureWakeVerifyWorkerLockedAsync(options).ConfigureAwait(false);
            if(proc is null)return null;
            byte[] requestBody=DictationFraming.EncodeTranscribe(options.NormalizedLanguage(),pcm16k);
            try
            {
                await DictationFraming.WriteFrameAsync(
                    proc.StandardInput.BaseStream,
                    DictationMessageKind.Transcribe,
                    requestBody,
                    DictationFraming.MaxTranscribeFrameBytes,
                    ct).ConfigureAwait(false);
                var response=await DictationFraming.ReadFrameAsync(
                    proc.StandardOutput.BaseStream,
                    DictationFraming.MaxResponseFrameBytes,
                    ct).ConfigureAwait(false);
                if(response is null)
                {
                    StopWakeVerifyWorkerLocked();
                    return null;
                }
                if(response.Value.Kind!=DictationMessageKind.Transcript)return null;
                return DictationFraming.DecodeTranscript(response.Value.Body);
            }
            catch(OperationCanceledException)
            {
                StopWakeVerifyWorkerLocked();
                return null;
            }
            catch(IOException)
            {
                StopWakeVerifyWorkerLocked();
                return null;
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(requestBody);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            if(entered)wakeVerifyGate.Release();
        }
    }
    void ShowVoiceEnrollment()
    {
        EnsureDictationController();
        var enrollOptions=new DictationOptions(
            Language:string.IsNullOrWhiteSpace(settings.SpeechLanguage)?"auto":settings.SpeechLanguage,
            IdleTimeout:TimeSpan.FromSeconds(45));
        bool speechAssetsAvailable=dictation?.AreSpeechAssetsAvailable(enrollOptions)==true;

        var view=new VoiceEnrollmentView
        {
            MicrophoneDeviceId=settings.MicrophoneId,
            SpeechEnhancerEnabled=settings.SpeechEnhancerEnabled,
            IsLiveTranscriptionAvailable=speechAssetsAvailable
        };
        if(speechAssetsAvailable)
            view.LiveTranscriber=(pcm16k,ct)=>TranscribeEnrollmentSnippetAsync(pcm16k,enrollOptions,ct);
        view.SetMascotColor(settings.BrandColor);
        activeVoiceEnrollmentView=view;
        view.Unloaded+=(_,_)=>
        {
            if(ReferenceEquals(activeVoiceEnrollmentView,view))
                activeVoiceEnrollmentView=null;
        };
        view.EnrollmentCompleted+=profile=>
        {
            if(ReferenceEquals(activeVoiceEnrollmentView,view))
                activeVoiceEnrollmentView=null;
            try
            {
                settings.WakeWordProfileJson=profile.ToJson();
                settings.WakeWordEnabled=true;
                settings.Save();
                ConfigureWakeWordService();
                if(activePreferencesDialog is not null&&activePreferencesDialog.TryGetTarget(out var dialog))
                    dialog.RefreshVoiceEnrollmentStatus(true);
                CloseInternalPage();
                NotifyDone(UiText.Get(UiStrings.VoiceEnrollmentSaved));
            }
            catch(Exception ex){NotifyFailure(PlainError.Text(ex,UiText.Language));}
        };
        view.Cancelled+=()=>
        {
            if(ReferenceEquals(activeVoiceEnrollmentView,view))
                activeVoiceEnrollmentView=null;
            CloseInternalPage();
        };
        ShowInternalPage(UiText.Get(UiStrings.VoiceEnrollmentTitle),new ScrollViewer{Content=view,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
    }
    static string CurrentAppVersion()
    {
        string? info=System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(MainWindow).Assembly)?.InformationalVersion;
        if(!string.IsNullOrWhiteSpace(info))
        {
            int plus=info.IndexOf('+');
            return (plus>0?info[..plus]:info).Trim();
        }
        return typeof(MainWindow).Assembly.GetName().Version?.ToString(3)??ReleaseNotesCatalog.CurrentBuiltInVersion;
    }
    void HandleFirstInteractiveOpen()
    {
        if(interactiveWelcomeChecked||exiting)return;
        interactiveWelcomeChecked=true;
        string currentVersion=CurrentAppVersion();
        if(string.IsNullOrEmpty(currentVersion))return;
        if(ReleaseNotesCatalog.ShouldShowWhatsNew(settings.LastSeenVersion,currentVersion))
        {
            if(!internalPageOpen)ShowWhatsNew();
            return;
        }
        if(ResumeFirstRun())return;
        if(!settings.OnboardingCompleted&&string.IsNullOrWhiteSpace(settings.LastSeenVersion))
        {
            settings.LastSeenVersion=currentVersion;
            try{settings.Save();}
            catch(Exception ex){FailureLog.RecordTolerated(ex,"first-open-version");}
            if(!ManualInitialization&&!App.SuppressAutomaticStartup&&!internalPageOpen)ShowMascotWizard();
        }
    }
    void ShowMascotWizard(int step)
    {
        if(exiting||(mascotWizardOpen&&internalPageOpen))return;
        var view=new MascotWizardView();
        view.ShortcutCapture=SetHotkeyCapture;
        view.LoadSettings(settings,settings.UILanguage);
        view.SetMascotColor(settings.BrandColor);
        uint prevModifiers=settings.HotkeyModifiers,prevKey=settings.HotkeyKey;
        bool prevUseWindowsKey=settings.UseWindowsKey,prevRefraction=settings.LiquidRefraction;
        bool prevWakeWord=settings.WakeWordEnabled,prevSpeechEnhancer=settings.SpeechEnhancerEnabled;
        string prevTheme=settings.ThemeMode,prevSpeechLanguage=settings.SpeechLanguage;
        void ApplyWizardSettings()
        {
            bool hotkeyChanged=settings.HotkeyModifiers!=prevModifiers||settings.HotkeyKey!=prevKey;
            bool windowsKeyChanged=settings.UseWindowsKey!=prevUseWindowsKey;
            bool themeChanged=!string.Equals(settings.ThemeMode,prevTheme,StringComparison.Ordinal);
            bool refractionChanged=settings.LiquidRefraction!=prevRefraction;
            bool voiceChanged=settings.WakeWordEnabled!=prevWakeWord
                ||settings.SpeechEnhancerEnabled!=prevSpeechEnhancer
                ||!string.Equals(settings.SpeechLanguage,prevSpeechLanguage,StringComparison.Ordinal);
            if(hotkeyChanged)
            {
                if(source is not null&&!hotkeys.ChangePrimary(prevModifiers,prevKey,settings.HotkeyModifiers,settings.HotkeyKey))
                {
                    settings.HotkeyModifiers=prevModifiers;settings.HotkeyKey=prevKey;
                    NotifyFailure(UiText.Get(UiStrings.PreferencesHotkeyBusy));
                }
                else
                {
                    prevModifiers=settings.HotkeyModifiers;prevKey=settings.HotkeyKey;
                    ApplyTypeface();
                }
            }
            if(windowsKeyChanged){prevUseWindowsKey=settings.UseWindowsKey;if(!hotkeyCapture)ApplyWindowsKey();}
            if(themeChanged){prevTheme=settings.ThemeMode;ApplyTheme();view.RefreshTheme();}
            if(refractionChanged){prevRefraction=settings.LiquidRefraction;settings.FrostFromDesktop=false;settings.LiquidGlassIntensity=settings.LiquidRefraction?Math.Max(72,settings.LiquidGlassIntensity):0;ApplyWindowMaterials();}
            if(voiceChanged)
            {
                prevWakeWord=settings.WakeWordEnabled;
                prevSpeechEnhancer=settings.SpeechEnhancerEnabled;
                prevSpeechLanguage=settings.SpeechLanguage;
                ConfigureWakeWordService();
            }
            try{settings.Save();}
            catch(Exception ex){FailureLog.RecordTolerated(ex,"wizard-save");}
        }
        void FinishWizard()
        {
            settings.OnboardingCompleted=true;
            string current=CurrentAppVersion();
            if(string.IsNullOrEmpty(settings.LastSeenVersion)&&!string.IsNullOrEmpty(current))
                settings.LastSeenVersion=current;
            try{settings.Save();}
            catch(Exception ex){FailureLog.RecordTolerated(ex,"wizard-finish");}
            CloseInternalPage();
        }
        view.ShowServices(MakeServices());view.StepChanged+=RememberStep;view.GoTo(step);
        view.SettingsChanged+=ApplyWizardSettings;
        view.RequestVoiceEnrollment+=EnrollFromWizard;
        view.RequestWindowsSearchAction+=disable=>ApplyWindowsSearchFromWizardAsync(view,disable).Observe("wizard-wsearch");
        view.Completed+=FinishWizard;view.Completed+=ForgetFirstRun;
        view.Skipped+=FinishWizard;view.Skipped+=ForgetFirstRun;
        mascotWizardOpen=true;
        ShowInternalPage(UiText.Get(UiStrings.WizardTitle),new ScrollViewer{Content=view,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled},()=>{mascotWizardOpen=false;servicesList=null;SetHotkeyCapture(false);});
    }
    async Task ApplyWindowsSearchFromWizardAsync(MascotWizardView wizard,bool disable)
    {
        try
        {
            var kind=disable?WindowsSearchPlanKind.Disable:WindowsSearchPlanKind.Restore;
            await ApplyWindowsSearchPlanAsync(kind);
        }
        catch(Exception ex){FailureLog.RecordTolerated(ex,"wizard-wsearch");}
        if(!exiting&&!Dispatcher.HasShutdownStarted)
            _ = Dispatcher.BeginInvoke(new Action(wizard.RefreshWindowsSearchStatus));
    }
    internal void ShowWhatsNew(string? rawNotes=null)
    {
        if(exiting)return;
        string version=CurrentAppVersion();
        var view=new WhatsNewView();
        view.LoadForVersion(string.IsNullOrEmpty(version)?ReleaseNotesCatalog.CurrentBuiltInVersion:version,rawNotes,settings.UILanguage);
        view.SetMascotColor(settings.BrandColor);
        bool persisted=false;
        void MarkSeen()
        {
            if(persisted)return;
            persisted=true;
            if(!string.IsNullOrEmpty(version)&&!string.Equals(settings.LastSeenVersion,version,StringComparison.OrdinalIgnoreCase))
            {
                settings.LastSeenVersion=version;
                try{settings.Save();}
                catch(Exception ex){FailureLog.RecordTolerated(ex,"whatsnew-save");}
            }
        }
        view.Dismissed+=()=>{MarkSeen();CloseInternalPage();};
        ShowInternalPage(UiText.Get(UiStrings.WhatsNewTitle),new ScrollViewer{Content=view,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled},MarkSeen);
    }
    void InitializeMediaAndHardwareWidgets()
    {
        if(mediaWidgetService is not null||exiting)return;
        mediaWidgetService=new SystemMediaWidgetService{BeforeTransportActionAsync=ResumeSuspendedWebTabsAsync};
        hardwareSliderService=new HardwareSliderService();
        if(!SystemParameters.HighContrast)LiquidThumb.SetIsEnabled(LevelSlider,true);
        hardwareSliderService.LevelsChanged+=HardwareUpdated;
        UpdateQuickLevel();
        mediaWidgetService.SnapshotChanged+=OnMediaWidgetSnapshotChanged;
        NowPlayingStrip.IsExpanded=false;
        NowPlayingStrip.AttachServices(mediaWidgetService);NowPlayingStrip.AskPage=TryTogglePlayPauseWebTabAsync;
        NowPlayingStrip.OpenSource+=OpenPlayingSource;
        NowPlayingStrip.SeekRefused+=SeekRefused;
        mediaIdle.Tick+=OnMediaIdle;
        mediaStarting=Task.Run(()=>mediaWidgetService.StartAsync());
        _ = Task.Run(async()=>
        {
            try
            {
                await mediaStarting;
                await hardwareSliderService.StartAsync();
            }
            catch(Exception ex){FailureLog.RecordTolerated(ex,"widgets-start");}
        });
    }
    void OnMediaWidgetSnapshotChanged(NowPlayingSnapshot snapshot)
    {
        if(exiting||Dispatcher.HasShutdownStarted)return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(UpdateNowPlayingStripVisibility));
    }
    void NowPlayingToggle_Click(object sender,RoutedEventArgs e)=>ToggleNowPlaying();
    Task? mediaStarting;
    static readonly TimeSpan MediaStartLimit=TimeSpan.FromSeconds(1);
    void ToggleNowPlaying()
    {
        FinishCompactMenu();
        if(!ManualInitialization)InitializeMediaAndHardwareWidgets();
        // Right after Scout starts, Windows may not have said yet what is playing.
        if(mediaStarting is {IsCompleted:false})ToggleWhenReady().Observe("now-playing");
        else ToggleNowPlayingNow();
        async Task ToggleWhenReady()
        {
            try{await mediaStarting.WaitAsync(MediaStartLimit);}
            catch(Exception){}
            // The snapshot arrives through the same queue.
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            if(!exiting&&IsVisible)ToggleNowPlayingNow();
        }
    }
    void ToggleNowPlayingNow()
    {
        if(NowPlayingStrip is null||internalPageOpen||webVisible||actionPanelOpen)return;
        if(!NowPlayingStrip.IsExpanded&&!NowPlayingStrip.HasTrack&&mediaWidgetService is {CurrentSnapshot.IsPlaying:false})
        {
            Notify(UiText.Get(UiStrings.NowPlayingNothing));
            return;
        }
        if(NowPlayingStrip.IsExpanded)
        {
            nowPlayingUserForced=false;
            nowPlayingUserHidden=true;
            mediaIdle.Stop();
            NowPlayingStrip.SetExpanded(false);
        }
        else
        {
            nowPlayingUserHidden=false;
            nowPlayingUserForced=true;
            if(WidgetsShowPlayer)widgetsPanel!.Leave();
            NowPlayingStrip.SetExpanded(true);
            UpdateNowPlayingStripVisibility();
        }
        UpdateNowPlayingToggleVisual();
    }
    void UpdateNowPlayingToggleVisual()
    {
        if(NowPlayingToggleButton is null)return;
        bool open=NowPlayingStrip?.IsExpanded==true;
        bool playing=mediaWidgetService?.CurrentSnapshot?.IsPlaying==true;
        NowPlayingToggleButton.Background=System.Windows.Media.Brushes.Transparent;
        NowPlayingToggleButton.BorderBrush=System.Windows.Media.Brushes.Transparent;
        if(NowPlayingWave is not null)
        {
            string barBrush=(open||playing)&&!LiquidBrushes.IsHighContrast?"Accent":"Ink";
            foreach(var child in NowPlayingWave.Children)
            {
                if(child is Border bar)bar.SetResourceReference(Border.BackgroundProperty,barBrush);
            }
        }
        UpdateNowPlayingWaveAnimation();
    }
    void EnsureNowPlayingWaveScales()
    {
        if(nowPlayingWaveScales is not null||NowPlayingWave is null)return;
        var list=new List<System.Windows.Media.ScaleTransform>(7);
        foreach(var child in NowPlayingWave.Children)
        {
            if(child is not Border bar)continue;
            if(bar.RenderTransform is not System.Windows.Media.ScaleTransform scale)
            {
                scale=new System.Windows.Media.ScaleTransform(1.0,1.0);
                bar.RenderTransformOrigin=new Point(0.5,0.5);
                bar.RenderTransform=scale;
            }
            list.Add(scale);
        }
        nowPlayingWaveScales=list.ToArray();
    }
    void UpdateNowPlayingWaveAnimation()
    {
        if(exiting||NowPlayingWave is null)return;
        EnsureNowPlayingWaveScales();
        if(nowPlayingWaveScales is null||nowPlayingWaveScales.Length==0)return;
        bool playing=mediaWidgetService?.CurrentSnapshot?.IsPlaying==true;
        bool canAnimate=IsVisible&&IsActive&&!exiting&&LiquidSpring.MotionEnabled;
        if(!canAnimate)
        {
            StopNowPlayingWaveAnimation(snapToIdle:true);
            return;
        }
        if(playing)
        {
            if(nowPlayingWaveTimer is null)
            {
                nowPlayingWaveTimer=new DispatcherTimer(DispatcherPriority.Render){Interval=TimeSpan.FromMilliseconds(35)};
                nowPlayingWaveTimer.Tick+=OnNowPlayingWaveTick;
            }
            if(!nowPlayingWaveTimer.IsEnabled)nowPlayingWaveTimer.Start();
        }
        else if(nowPlayingWaveTimer is {IsEnabled:false})
        {
            SnapNowPlayingWaveToIdle();
        }
    }
    void OnNowPlayingWaveTick(object? sender,EventArgs e)
    {
        if(exiting||!IsVisible||!IsActive||!LiquidSpring.MotionEnabled||nowPlayingWaveScales is null)
        {
            StopNowPlayingWaveAnimation(snapToIdle:true);
            return;
        }
        bool playing=mediaWidgetService?.CurrentSnapshot?.IsPlaying==true;
        int count=Math.Min(nowPlayingWaveScales.Length,NowPlayingWaveIdle.Length);
        if(playing)
        {
            nowPlayingWavePhase+=0.035;
            double t=nowPlayingWavePhase;
            for(int i=0;i<count;i++)
            {
                double wave=0.5+0.34*Math.Sin(t*(5.2+i*0.73)+i*1.15)+0.16*Math.Sin(t*(8.9-i*0.45)+i*2.1);
                double target=Math.Clamp(0.24+0.76*wave*NowPlayingWaveEnvelope[i],0.22,1.0);
                nowPlayingWaveCurrent[i]+=(target-nowPlayingWaveCurrent[i])*0.45;
                nowPlayingWaveScales[i].ScaleY=nowPlayingWaveCurrent[i];
            }
        }
        else
        {
            bool settled=true;
            for(int i=0;i<count;i++)
            {
                double target=NowPlayingWaveIdle[i];
                double next=nowPlayingWaveCurrent[i]+(target-nowPlayingWaveCurrent[i])*0.28;
                if(Math.Abs(next-target)>0.01)settled=false;
                else next=target;
                nowPlayingWaveCurrent[i]=next;
                nowPlayingWaveScales[i].ScaleY=next;
            }
            if(settled)nowPlayingWaveTimer?.Stop();
        }
    }
    void StopNowPlayingWaveAnimation(bool snapToIdle)
    {
        nowPlayingWaveTimer?.Stop();
        if(snapToIdle)SnapNowPlayingWaveToIdle();
    }
    void SnapNowPlayingWaveToIdle()
    {
        if(nowPlayingWaveScales is null)return;
        int count=Math.Min(nowPlayingWaveScales.Length,NowPlayingWaveIdle.Length);
        for(int i=0;i<count;i++)
        {
            nowPlayingWaveCurrent[i]=NowPlayingWaveIdle[i];
            nowPlayingWaveScales[i].ScaleY=NowPlayingWaveIdle[i];
        }
    }
    readonly DispatcherTimer mediaIdle=new(){Interval=TimeSpan.FromSeconds(4)};
    string mediaKey="";
    bool mediaWasPlaying;
    void OnMediaIdle(object? sender,EventArgs e)
    {
        if(NowPlayingStrip.IsMouseOver||NowPlayingStrip.IsKeyboardFocusWithin)return;
        mediaIdle.Stop();
        nowPlayingUserHidden=true;
        nowPlayingUserForced=false;
        UpdateNowPlayingStripVisibility();
    }
    void UpdateNowPlayingStripVisibility()
    {
        if(NowPlayingStrip is null)return;
        var snap=mediaWidgetService?.CurrentSnapshot;
        bool hasMedia=snap is {IsAvailable:true}&&(snap.IsPlaying||snap.HasTrackMetadata);
        string key=hasMedia?$"{snap!.SourceAppId}\n{snap.Title}\n{snap.Artist}":"";
        bool playing=snap?.IsPlaying==true;
        bool changed=mediaKey!=key||playing!=mediaWasPlaying;
        if(!hasMedia||changed)nowPlayingUserHidden=false;
        if(changed&&hasMedia)NamePlayingPage(snap!).Observe("now-playing-page");
        mediaKey=key;
        mediaWasPlaying=playing;
        if(changed||!hasMedia)mediaIdle.Stop();
        if((hasMedia||nowPlayingUserForced)&&!playing&&!nowPlayingUserHidden&&!mediaIdle.IsEnabled)mediaIdle.Start();
        bool blocked=internalPageOpen||webVisible||actionPanelOpen||WidgetsShowPlayer;
        bool show=!blocked&&(nowPlayingUserForced||(hasMedia&&!nowPlayingUserHidden));
        NowPlayingStrip.SetExpanded(show);
        UpdateNowPlayingToggleVisual();
    }
    void DisposeVoiceAndWidgetServices()
    {
        mediaIdle.Stop();
        mediaIdle.Tick-=OnMediaIdle;
        NowPlayingStrip.OpenSource-=OpenPlayingSource;
        NowPlayingStrip.SeekRefused-=SeekRefused;
        StopNowPlayingWaveAnimation(snapToIdle:false);
        if(nowPlayingWaveTimer is not null)
        {
            nowPlayingWaveTimer.Tick-=OnNowPlayingWaveTick;
            nowPlayingWaveTimer=null;
        }
        if(dictation is not null)
        {
            dictation.EventRaised-=OnDictationEvent;
            dictation.AudioLevelChanged-=OnDictationAudioLevelChanged;
            dictation.Dispose();
            dictation=null;
        }
        dictationEnhancer?.Dispose();dictationEnhancer=null;
        if(wakeWordService is not null)
        {
            wakeWordService.WakeWordTriggered-=OnWakeWordTriggered;
            wakeWordService.Dispose();
            wakeWordService=null;
        }
        wakeWordEnhancer?.Dispose();wakeWordEnhancer=null;
        StopWakeVerifyWorker();
        NowPlayingStrip?.DetachServices();
        if(mediaWidgetService is not null)
        {
            mediaWidgetService.SnapshotChanged-=OnMediaWidgetSnapshotChanged;
            mediaWidgetService.Dispose();
            mediaWidgetService=null;
        }
        if(hardwareSliderService!=null)hardwareSliderService.LevelsChanged-=HardwareUpdated;
        hardwareSliderService?.Dispose();hardwareSliderService=null;
    }
}
