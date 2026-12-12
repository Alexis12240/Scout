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
namespace Scout;
public partial class MainWindow : Window
{
    readonly ScoutSettings settings;
    IndexStore store=null!;
    readonly DispatcherTimer searchTimer=new(){Interval=TimeSpan.FromMilliseconds(45)};
    readonly DispatcherTimer updateTimer=new(){Interval=TimeSpan.FromSeconds(1)};
    readonly DispatcherTimer toastTimer=new(){Interval=TimeSpan.FromSeconds(7)};
    readonly List<FileSystemWatcher> watchers=[];
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,byte> changedPaths=new(StringComparer.OrdinalIgnoreCase);
    readonly DispatcherTimer fileChangesTimer=new(){Interval=TimeSpan.FromMilliseconds(300)};
    bool applyingFileChanges,startupVisibilityRequested;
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
    bool exiting,indexingBusy,paused,webVisible;
    int dirty,indexCount;
    DateTime changedAt=DateTime.UtcNow,lastScan=DateTime.UtcNow,lastMaintenancePoll=DateTime.MinValue;
    HwndSource? source;
    WindowTarget previous;
    WebView2? browser;
    Task? browserInitialization;
    long browserGeneration;
    static readonly TimeSpan WebIdleTeardownDelay=TimeSpan.FromMinutes(3);
    readonly DispatcherTimer webIdleTeardownTimer=new(){Interval=WebIdleTeardownDelay};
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
        ConfigureMediaExtraction();
        Application.Current.Resources["UseAnimations"]=settings.UseAnimations;
        InitializeComponent();Language=System.Windows.Markup.XmlLanguage.GetLanguage(UiText.Language);ApplyTypeface();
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
        searchTimer.Tick+=async(_,_)=>{searchTimer.Stop();await RefreshResults();};
        toastTimer.Tick+=(_,_)=>{toastTimer.Stop();ToastHost.Visibility=Visibility.Collapsed;UpdateLauncherLayout();};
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
            source=HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);source.AddHook(Hook);hotkeys.Attach(new WindowHotkeyRegistrar(source.Handle));
            if(ManualInitialization){ApplyAppearance();ApplyBackdrop();return;}
            hotkeys.RegisterPrimary(settings.HotkeyModifiers,settings.HotkeyKey);RegisterFavoriteKeys(settings.Favorites);ApplyWindowsKey();UpdateStatus();
            ApplyAppearance();ApplyBackdrop();
        };
        Loaded+=async(_,_)=>
        {
            var viewer=resultsScrollViewer=SmoothScroll.Find<ScrollViewer>(Results);if(viewer is not null)scroller=new SmoothScroll(viewer){Enabled=settings.SmoothScrolling};
            if(!startedHidden&&!initialLayoutPrepared)RestoreWindow();
            _ = Dispatcher.BeginInvoke(new Action(ApplyBackdrop),DispatcherPriority.ApplicationIdle);
            if(ModeChoice.SelectedIndex<0)ModeChoice.SelectedIndex=0;
            UpdateRoots();ApplyLauncherLayout(allowMotion:false);
            if(pendingSelectAllRevision!=0&&pendingSelectAllRevision==shortcutActivationRevision)SelectQueryTextForActivation(pendingSelectAllRevision);
            else QueryBox.Focus();
            if(Environment.GetCommandLineArgs().Contains("--background")&&!startupVisibilityRequested){if(!startedHidden)ArmBackgroundBootGrace();Hide();}
            StartUiStallMonitor();
            if(!ManualInitialization)await StartInitializationOnce();
        };
        Activated+=(_,_)=>
        {
            QueueBackdropRefresh();
            if(pendingSelectAllRevision!=0&&pendingSelectAllRevision==shortcutActivationRevision&&ScoutOwnsForeground)
            {
                SelectQueryTextForActivation(pendingSelectAllRevision);
                pendingSelectAllRevision=0;
            }
        };
        Deactivated+=(_,_)=>QueueBackdropRefresh();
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
            }
            else
            {
                pendingSelectAllRevision=0;actionPanel?.Close();if(previewOpen)ClosePreview();thumbnailCache=null;thumbnailPath=null;
                SuspendBrowserAndScheduleTeardown();
            }
        };
        Closing+=(_,e)=>{if(!exiting){e.Cancel=true;pendingSelectAllRevision=0;SaveBounds();Hide();}};
        Closed+=(_,_)=>UnregisterSystemPowerNotification();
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
        CancelBackgroundBootGrace();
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
            Show();WindowState=WindowState.Normal;
            // Use the foreground grant before monitor/backdrop/catalogue work can
            // spend it. WPF IsActive may be true while another process is foreground.
            foreground=TryActivateScout();
        }
        finally{suppressAutoBackdropQueue=false;}
        RetryScoutActivation(activation);BrandMascot.Greet();_ = RefreshApps();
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
        catch(Exception error){MessageBox.Show(UiText.Get(UiStrings.ExitFailed,error.Message),"Scout");}
    }
    internal Task ExitScoutAsync()=>scoutExit??=ExitScoutCore();
    async Task ExitScoutCore()
    {
        if(exiting)return;
        SaveBounds();exiting=true;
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
        // An integration host owns its dispatcher; the ordinary app owns shutdown.
        if(!App.SuppressAutomaticStartup)Application.Current.Shutdown();
    }
    void Header_Drag(object sender,MouseButtonEventArgs e)
    {
        if(ReferenceEquals(sender,Status)&&e.ClickCount==2){e.Handled=true;ShowDiagnostics();return;}
        DependencyObject? node=e.OriginalSource as DependencyObject;
        while(node is not null && node!=sender)
        {
            if(node is TextBox or Button or ComboBox)return;
            node=node is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        if(e.LeftButton==MouseButtonState.Pressed&&sender is UIElement source){BeginPendingDrag(source,e);e.Handled=true;}
    }
    void Window_MouseDown(object sender,MouseButtonEventArgs e)
    {if((Keyboard.Modifiers&ModifierKeys.Alt)!=0 && e.LeftButton==MouseButtonState.Pressed){e.Handled=true;MoveScoutWindow();}}
    void MoveScoutWindow()
    {
        var before=new Point(Left,Top);DragMove();ClampWindow();
        // Closing a temporary menu must retain the user's deliberate movement.
        if(actionPanelOpen&&actionPanelWasCompact)actionPanelBounds.Offset(Left-before.X,Top-before.Y);
    }
    void ApplyTypeface()
    {
        var font=settings.Typeface=="Inter" ? new System.Windows.Media.FontFamily(new Uri("pack://application:,,,/"),"./Assets/Fonts/#Inter") : new System.Windows.Media.FontFamily(settings.Typeface);
        Application.Current.Resources["UiFont"]=font;FontFamily=font;
        if(tray is not null)tray.Text="Scout · "+PrimaryShortcut;
    }
    void Preferences()=>OpenPreferences(PreferenceSection.General);
    void OpenPreferences(PreferenceSection section)
        =>OpenPreferenceTarget(section,null);
    void OpenPreferenceTarget(PreferenceSection section,UiString? settingTitle)
    {
        if(source is null)return;
        var dialog=new PreferencesWindow(settings,section,ReadOcrLanguages(),()=>new StorageView()){Owner=this};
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
        dialog.IsKeyBridgeInstalled=IsKeyBridgeInstalledForCurrentApp;
        dialog.CanPrepareKeyBridge=CanPrepareKeyBridgeFromCurrentApp;
        dialog.ToggleKeyBridge=ToggleKeyBridgeOptInAsync;
        dialog.ForgetQueryPreferences=()=>ForgetQueryPreferencesAsync().Observe("forget-query-preferences");
        dialog.SectionChanged=section=>{if(internalPageOpen)PageTitle.Text=UiText.Get(PreferenceSections.Label(section));};
        ShowInternalWindow(dialog,_=>
        {
            dialog.Changed=null;dialog.SectionChanged=null;
            BackdropChanged-=updateBackdrop;
            SetHotkeyCapture(false);
        });
    }
    void Hide_Click(object sender,RoutedEventArgs e)=>Hide();
    void UpdateRoots()
    {RootFilter.Items.Clear();RootFilter.Items.Add(UiText.Get(UiStrings.SearchAllFolders));foreach(var root in settings.Roots)RootFilter.Items.Add(root);RootFilter.SelectedIndex=0;}
    void SearchHeader_MouseDown(object sender,MouseButtonEventArgs e){QueryBox.Focus();Keyboard.Focus(QueryBox);e.Handled=true;}
    void Query_Changed(object sender,TextChangedEventArgs e)
    {if(Placeholder is null||internalPageOpen)return;pendingSelectAllRevision=0;ResetResultPages();BrandMascot.Typing(QueryBox.Text.Length>0);Placeholder.Visibility=QueryBox.Text.Length==0 ? Visibility.Visible : Visibility.Collapsed;showSuggestions=false;UpdateLauncherLayout();ScheduleSearch();}
    bool ForegroundRecentlyActive=>resultRefresh.RecentlyActive(searchTimer.IsEnabled);
    void ScheduleSearch(bool userTyped=true){long now=System.Diagnostics.Stopwatch.GetTimestamp();resultRefresh.NoteInput(now);ResourceGovernor.Process.NotifyInput();if(internalPageOpen)return;results.ResetUserSelection();if(userTyped)searchTiming.NoteInput(now);InvalidateSearch();searchTimer.Stop();searchTimer.Start();}
    void Root_Changed(object sender,SelectionChangedEventArgs e){ResetResultPages();if(IsLoaded)ScheduleSearch(userTyped:false);}
    async void Mode_Changed(object sender,SelectionChangedEventArgs e)
    {
        try
        {
            ResetResultPages();
            if(ModeChoice.SelectedItem is not ComboBoxItem item || Results is null)return;
            mode=item.Tag?.ToString()??SearchModes.All;if(previewOpen)ClosePreview();
            FilterBar.Visibility=mode is SearchModes.Files or SearchModes.Semantic ? Visibility.Visible : Visibility.Collapsed;
            if(webVisible)ReturnToLauncher();UpdateLauncherLayout();InvalidateSearch();await RefreshResults();QueryBox.Focus();
        }
        catch(Exception error){FailureLog.RecordTolerated(error,"mode-changed");Notify(error.Message);}
    }
    void InvalidateSearch(){semanticViewRefresh=null;searchRevision=searchCoordinator.Invalidate();}
    Task RefreshResults(bool background=false)=>backendActivities.RunAsync(()=>RefreshResultsCore(background));
    async Task RefreshResultsCore(bool background)
    {
        if(internalPageOpen||exiting)return;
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
        if(CreateQuickCalculationItem(plan.Calculation) is {} calculationItem)hits.Add(calculationItem);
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
                        hits.RemoveAll(h=>h.Hit.Kind is HitKinds.File or HitKinds.Folder);
                        hits.AddRange(documents.Where(h=>queryPlan.Matches(h.Path)).Select(h=>new ResultItem(h with{Project=h.Project+" · "+Path.GetFileName(Path.GetDirectoryName(h.Path))},MediaQuery.WantsAudio(query)?h.Media?.Channel=="audio_native"?ResultGroups.AudioVideo:ResultGroups.TextMatches:ResultGroups.Documents)));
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
                        new SearchDocumentOptions(settings.SemanticEnabled&&!plan.LocalUtility,hits.Any(h=>h.Hit.Kind==HitKinds.App||h.Command is not null),TimeSpan.FromMilliseconds(450)){DocumentDelay=(!background&&!ExpandingCurrentResults&&hits.Count>0)?TimeSpan.FromMilliseconds(55):TimeSpan.Zero},Progress);
                    if(initialDocumentsTracked)resultRefresh.CompleteInitialDocuments(searchSession.Revision);
                    if(!searchSession.IsCurrent)return;
                    var personalized=await ApplyQueryAffinityAsync(query,documents.Documents,token);
                    if(!searchSession.IsCurrent)return;
                    Documents(personalized);semanticResultsVisible=documents.Semantic;
                    RegisterDocumentRefresh(searchSession,documentRequest,documentSources,documents.Semantic,updated=>{Documents(updated);PublishResults(hits,selectedMode,query);});
                    if(documents.Semantic)RegisterSemanticViewRefresh(searchSession,false,updated=>
                    {Documents(updated);semanticResultsVisible=true;PublishResults(hits,selectedMode,query);});
                    if(documents.SemanticError is {} semanticFailure)
                    {semanticError=semanticFailure.Message;Notify(UiText.Get(UiStrings.SearchMeaningUnavailableText));}
                }
                catch(OperationCanceledException){return;}
                catch(Exception ex){if(!searchSession.IsCurrent)return;documentFailure=true;BrandMascot.SearchFailed(searchRevision);ReportSearchFailure(ex);}
            }
            if(plan.TrailingWeb)hits.Add(new(new(UiText.Get(UiStrings.SearchGoogle,query),Queries.Google(query),SearchModes.Web,"",HitKinds.Web),ResultGroups.Web));
        }
        if(exiting||!searchSession.TryPublish(SearchPublicationStage.Complete,()=>PublishResults(hits,selectedMode,query,true)))return;
        timingRun.Completed(Now());
        observationCandidates=hits.Count(h=>h.Hit.Kind is HitKinds.File or HitKinds.Folder);observationOutcome=documentFailure?SearchOutcome.Failed:SearchOutcome.Completed;
        }
        catch(OperationCanceledException){observationOutcome=SearchOutcome.Cancelled;}
        catch { observationOutcome=SearchOutcome.Failed;throw; }
        finally
        {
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
        var plan=results.Plan(bestMatch.Apply(hits,selectedMode,query),new(selectedMode,RootFilter.SelectedIndex,query),Comparer<string>.Create((a,b)=>groupOrder.Compare(a,b)),previousSelection as ResultItem);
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
        var empty=LauncherSurface.Empty(SurfaceState(),complete);
        EmptyStateTitle.Text=UiText.Get(empty.Title);
        EmptyStateDetail.Text=UiText.Get(empty.Detail);
        UpdateStatus();
    }
    void EmptyWeb_Click(object sender,RoutedEventArgs e)
    {
        ModeChoice.SelectedIndex=5;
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
            footer.Children.Add(new Border{Style=(Style)FindResource("KeyChip"),Child=new TextBlock{Text="↵",FontSize=10}.UseTheme(TextBlock.ForegroundProperty,"Muted")});OpenButton.Content=footer;
        }
        OpenButton.IsEnabled=item is not null;UpdateStatus();RefreshSelectionPreview();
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
    void Notify(string message)
    {if(exiting)return;Toast.Text=message;ToastHost.Visibility=Visibility.Visible;UpdateLauncherLayout();toastTimer.Stop();toastTimer.Start();}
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
        catch(Exception ex){indexPhase=UiStrings.CouldNotCheckIndex;Notify(UiText.Get(UiStrings.CouldNotRefresh)+ex.Message);}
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
            catch(Exception ex){Notify(UiText.Get(UiStrings.FolderWatchFailed,ex.Message));}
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
        try{settings.Save();}catch(Exception ex){Notify(UiText.Get(UiStrings.RecentUseSaveFailed,ex.Message));}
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
            if(TryExecuteQuickCalculation(item))return;
            var selectionQuery=SearchQuery.Parse(QueryBox.Text.Trim()).Text;
            if(item.Hit.Kind==HitKinds.Folder&&(!await EnsureIndexReady()||!await Task.Run(()=>store.CanAccessDirectory(item.Hit.Path))))
            {Notify(UiText.Get(UiStrings.FolderNoLongerAvailableOutside));return;}
            if(item.Hit.Kind==HitKinds.File&&(!await EnsureIndexReady()||!await Task.Run(()=>store.CanAccessPath(item.Hit.Path))))
            {Notify(UiText.Get(UiStrings.FileNoLongerAvailable));return;}
            if(item.Hit.Path.StartsWith("cmd:")&&item.Command is null){Notify(UiText.Get(UiStrings.CommandNoLongerAvailable));return;}
            if(item.Hit.Kind==HitKinds.Semantic){await SemanticSearch(item.Hit.Path);return;}
            if(item.Command?.Confirm==true&&!IsVisible)ShowScout();
            if(item.Hit.Kind==HitKinds.Web){await Navigate(item.Hit.Path);return;}
            if(item.Command is { } command)
            {
                if(await ExecuteScoutCommand(command.Id))return;
                switch(command.Id)
                {
                    case "scout-exit":if(ConfirmDialog.Ask(this,UiText.Get(UiStrings.QuitScout)))ExitScout();return;
                }
                var message=await SystemActions.Execute(command,this,previous);
                if(message is not null){Remember(item);if(command.Id.StartsWith("volume-")||command.Id=="mute"){foreach(var row in results.Visible.Where(r=>r.Command?.Id.StartsWith("volume-")==true||r.Command?.Id=="mute"))row.SetFeedback(message);}else if(command.Id.StartsWith("brightness-")||QuickToggles.ReportsInRow(command.Id))item.SetFeedback(message);else if(message.Length>0)Notify(message);else Hide();}
                return;
            }
            if(OpensInPreview(item.Hit)){await ShowPreview();Remember(item);if(previewOpen&&string.Equals(previewPath,item.Hit.Path,StringComparison.OrdinalIgnoreCase))await LearnQuerySelectionAsync(selectionQuery,item);return;}
            BrandMascot.Launch();
            string? appTarget=item.Hit.Kind==HitKinds.App
                ? (ShortcutMetadata.CachedTarget(item.Hit.Path) is {Length:>0} cachedTarget ? cachedTarget : await Task.Run(()=>ShortcutMetadata.Read(item.Hit.Path).Target))
                : null;
            if(item.Hit.Kind!=HitKinds.App || !RunningApps.TryMatch(runningApps,appTarget!,out var running) || !RunningApps.Activate(running))Launcher.Open(item.Hit.Path);Remember(item);await LearnQuerySelectionAsync(selectionQuery,item);Hide();
        }
        catch(Exception ex){Notify(ex.Message);}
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
            Notify(ex.Message);
            BindingOperations.GetBindingExpression(toggle,System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty)?.UpdateTarget();
        }
    }
    void Actions_Click(object sender,RoutedEventArgs e)=>ShowActions(false);
    void Settings_Click(object sender,RoutedEventArgs e)=>ShowActions(true);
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
    void ShowActions(bool settingsOnly)
    {
        CancelBackgroundBootGrace();
        if(actionPanel?.IsOpen==true){actionPanel.Close();return;}
        var entries=new List<PanelAction>();
        // A result's own actions come first; Scout-wide actions stay reachable by filtering.
        bool forResult=!settingsOnly && !compact && !internalPageOpen && !webVisible && Results.SelectedItem is ResultItem;
        if(forResult)entries.AddRange(ResultActions((ResultItem)Results.SelectedItem));
        void Add(UiString title,UiString group,string icon,Action run,string shortcut="",bool always=false)=>entries.Add(new(UiText.Get(title),UiText.Get(group),icon,run,shortcut,null,forResult&&!always));
        {
            if(settings.QueryLearningEnabled&&indexReady)
            {var currentQuery=SearchQuery.Parse(QueryBox.Text.Trim()).Text;if(currentQuery.Length>0)Add(UiStrings.MenuForgetQuery,UiStrings.MenuPrivacy,"CloseIcon",async()=>await ForgetQueryPreferencesAsync(currentQuery),always:true);}
            Add(UiStrings.TrayFavorites,UiStrings.MenuGeneral,"PinIcon",async()=>await ManageFavorites());
            Add(UiStrings.MenuDiagnostics,UiStrings.MenuGeneral,"ActivityIcon",ShowDiagnostics);
            Add(UiStrings.MenuStorage,UiStrings.MenuGeneral,"MemoryIcon",()=>OpenPreferences(PreferenceSection.Storage));
            Add(UiStrings.MenuPreferences,UiStrings.MenuGeneral,"SettingsIcon",Preferences);
            Add(UiStrings.MenuCenter,UiStrings.MenuGeneral,"CenterIcon",()=>{WindowState=WindowState.Normal;var area=CurrentWorkArea();Width=Math.Min(Width,area.Width);Height=Math.Min(Height,area.Height);Left=area.Left+(area.Width-Width)/2;Top=area.Top+(area.Height-Height)/2;});
            Add(UiStrings.TrayFolders,UiStrings.MenuIndex,"FolderIcon",async()=>await ChooseFolders());
            Add(UiStrings.MenuNtfs,UiStrings.MenuIndex,"FolderIcon",ShowNtfsSettings);
            if(!indexingBusy)Add(UiStrings.TrayUpdate,UiStrings.MenuIndex,"ReloadIcon",async()=>{paused=false;await IndexNow();});
            Add(paused ? UiStrings.MenuResume : UiStrings.MenuPause,UiStrings.MenuIndex,paused ? "PlayIcon" : "PauseIcon",async()=>{if(paused){paused=false;await IndexNow();}else{paused=true;indexing?.Cancel();UpdateStatus();}});
            Add(UiStrings.MenuRefreshApps,UiStrings.MenuIndex,"ReloadIcon",async()=>{await RefreshApps(true);Notify(appDiscoveryError.Length==0?UiText.Get(UiStrings.ApplicationListRefreshed):UiText.Get(UiStrings.CouldNotRefresh)+appDiscoveryError);});
            foreach(var control in SemanticControls())Add(control.Label,UiStrings.ModeSemantic,control.Icon,control.Run);
            Add(UiStrings.AboutTitle,UiStrings.KindApplication,"InfoIcon",ShowScoutInformation);
            Add(UiStrings.TrayExit,UiStrings.KindApplication,"ExitIcon",ExitScout);
        }
        var subject=forResult?(ResultItem)Results.SelectedItem:null;
        actionPanel=new ActionPanel(settingsOnly||compact ? SettingsButton : ActionsButton,settingsOnly ? UiText.Get(UiStrings.MenuOptionsTitle) : subject?.Title ?? UiText.Get(UiStrings.MenuActionsTitle),entries,settingsOnly,
            subject is null?"":ResultLocation.Short(subject.Hit.Kind,subject.Hit.Path) is { Length: >0 } location?location:subject.Command is null?"":subject.Subtitle,subject?.Icon);
    }
    async void Window_KeyDown(object sender,KeyEventArgs e)
    {
        try
        {
            if(actionPanel?.IsOpen==true)return;
            if(internalPageOpen){if(e.Key==Key.Escape){e.Handled=true;BackInternalPage();}return;}
            if(e.Key==Key.Escape){e.Handled=true;if(previewOpen){ClosePreview();return;}if(webVisible)ReturnToLauncher();else if(settings.CompactLauncher&&(QueryBox.Text.Length>0||showSuggestions)){QueryBox.Clear();showSuggestions=false;UpdateLauncherLayout();QueryBox.Focus();}else Hide();return;}
            if(previewOpen)return;
            if((e.Key==Key.Space&&Keyboard.Modifiers==ModifierKeys.Control)||(e.Key==Key.Space&&Results.IsKeyboardFocusWithin)){e.Handled=true;await ShowPreview();return;}
            if(Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.K){e.Handled=true;ShowActions(false);return;}
            if(webVisible)
            {
                if(e.Key==Key.Enter && QueryBox.IsKeyboardFocusWithin){e.Handled=true;var text=QueryBox.Text.Trim();if(text.StartsWith("web:",StringComparison.OrdinalIgnoreCase))text=text[4..].Trim();await Navigate(text.Length==0 ? "https://www.google.com/" : Queries.Google(text));}
                else if(Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.L){e.Handled=true;Address.Focus();Address.SelectAll();}
                return;
            }
            if((QueryBox.IsKeyboardFocusWithin || Results.IsKeyboardFocusWithin)&&TryRunResultShortcut(e))return;
            if(e.Key==Key.Enter && (QueryBox.IsKeyboardFocusWithin || Results.IsKeyboardFocusWithin)){e.Handled=true;if(compact){showSuggestions=true;UpdateLauncherLayout();Results.Focus();return;}if(searchTimer.IsEnabled){searchTimer.Stop();await RefreshResults();}await ExecuteSelected();}
            else if((e.Key is Key.Down or Key.Up) && (QueryBox.IsKeyboardFocusWithin || Results.IsKeyboardFocusWithin))
            {if(compact){showSuggestions=true;UpdateLauncherLayout();Results.Focus();e.Handled=true;return;}scroller?.Stop();var delta=e.Key==Key.Down ? 1 : -1;if(Results.Items.Count>0){Results.SelectedIndex=Math.Clamp(Results.SelectedIndex+delta,0,Results.Items.Count-1);Results.ScrollIntoView(Results.SelectedItem);}e.Handled=true;}
        }
        catch(Exception error){FailureLog.RecordTolerated(error,"window-keydown");}
    }
    void ReturnToLauncher()
    {
        if(!webVisible)return;
        webVisible=false;BrowserPanel.Visibility=Visibility.Collapsed;LauncherPanel.Visibility=Visibility.Visible;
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
    void SuspendBrowserAndScheduleTeardown()
    {
        if(exiting||(webVisible&&IsVisible))return;
        if(browser is null&&browserInitialization is null)return;
        webIdleTeardownTimer.Stop();
        webIdleTeardownTimer.Start();
        if(browser?.CoreWebView2 is {} core)_ = SuspendBrowserCoreAsync(core);
    }
    async Task SuspendBrowserCoreAsync(CoreWebView2 core)
    {
        try
        {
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
        DisposeBrowser();
    }
    void DisposeBrowser()
    {
        browserGeneration++;
        browserInitialization=null;
        var current=browser;browser=null;
        BrowserHost.Children.Clear();
        try{current?.Dispose();}catch{}
        SharedWebEnvironment.Release(Path.Combine(ScoutSettings.DataDirectory,"WebProfile"));
        PageFavicon.Source=null;Address.Text="";BrowserBackButton.IsEnabled=false;WebStatus.Text="";
    }
    async Task EnsureBrowser()
    {
        long generation=++browserGeneration;
        var createdBrowser=new WebView2{DefaultBackgroundColor=System.Drawing.Color.FromArgb(32,32,34)};
        browser=createdBrowser;BrowserHost.Children.Add(createdBrowser);
        var environment=await SharedWebEnvironment.GetAsync(Path.Combine(ScoutSettings.DataDirectory,"WebProfile"));
        if(exiting||generation!=browserGeneration||!ReferenceEquals(browser,createdBrowser)){try{createdBrowser.Dispose();}catch{}throw new OperationCanceledException();}
        await createdBrowser.EnsureCoreWebView2Async(environment);
        if(exiting||generation!=browserGeneration||!ReferenceEquals(browser,createdBrowser)){try{createdBrowser.Dispose();}catch{}throw new OperationCanceledException();}
        var core=createdBrowser.CoreWebView2;
        core.Settings.AreHostObjectsAllowed=false;core.Settings.IsWebMessageEnabled=false;
        core.SourceChanged+=(_,_)=>Address.Text=createdBrowser.Source?.ToString()??"";
        core.HistoryChanged+=(_,_)=>BrowserBackButton.IsEnabled=createdBrowser.CanGoBack;
        core.DocumentTitleChanged+=(_,_)=>{if(webVisible)Title="Scout · "+core.DocumentTitle;};
        core.NavigationStarting+=(_,e)=>{if(!Queries.IsWeb(e.Uri) && e.Uri!="about:blank"){e.Cancel=true;WebStatus.Text=UiText.Get(UiStrings.BrowserBlocked);}};
        core.NewWindowRequested+=(_,e)=>{e.Handled=true;if(Queries.IsWeb(e.Uri))core.Navigate(e.Uri);};
        core.NavigationCompleted+=(_,e)=>WebStatus.Text=e.IsSuccess ? UiText.Get(UiStrings.BrowserReady) : UiText.Get(UiStrings.BrowserLoadError,e.WebErrorStatus);
        core.FaviconChanged+=async(_,_)=>
        {
            try{using var stream=await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);var icon=new BitmapImage();icon.BeginInit();icon.CacheOption=BitmapCacheOption.OnLoad;icon.StreamSource=stream;icon.EndInit();icon.Freeze();PageFavicon.Source=icon;}catch{PageFavicon.Source=null;}
        };
        createdBrowser.PreviewKeyDown+=(_,e)=>
        {if(e.Key==Key.Escape){e.Handled=true;ReturnToLauncher();}};
        if(!exiting&&(!webVisible||!IsVisible))SuspendBrowserAndScheduleTeardown();
    }
    async Task Navigate(string url)
    {
        if(!Queries.IsWeb(url))return;if(previewOpen)ClosePreview();
        CancelBackgroundBootGrace();
        // Navigation preserves the window bounds; only the user changes the size.
        webVisible=true;ResumeBrowserAndCancelTeardown();UpdateLauncherLayout();LauncherPanel.Visibility=Visibility.Collapsed;BrowserPanel.Visibility=Visibility.Visible;OpenButton.Visibility=Visibility.Collapsed;ActionsButton.Visibility=Visibility.Collapsed;UpdateStatus();ClampWindow();
        try{browserInitialization??=EnsureBrowser();await browserInitialization;if(!exiting&&browser?.CoreWebView2 is {} core)core.Navigate(url);}
        catch(OperationCanceledException){}
        catch(Exception ex){DisposeBrowser();WebStatus.Text=UiText.Get(UiStrings.BrowserInitError,ex.Message);}
    }
    void Browser_Return(object sender,RoutedEventArgs e)=>ReturnToLauncher();
    void Browser_Back(object sender,RoutedEventArgs e){if(browser?.CanGoBack==true)browser.GoBack();}
    void Browser_Reload(object sender,RoutedEventArgs e){if(browser?.CoreWebView2 is not null)browser.Reload();}
    void Browser_External(object sender,RoutedEventArgs e)
    {try{if(Queries.IsWeb(Address.Text))Launcher.Open(Address.Text);}catch(Exception ex){WebStatus.Text=ex.Message;}}
    async void Address_KeyDown(object sender,KeyEventArgs e)
    {if(e.Key==Key.Enter){e.Handled=true;try{var text=Address.Text.Trim();await Navigate(Queries.IsWeb(text) ? text : Queries.Google(text));}catch(Exception error){FailureLog.RecordTolerated(error,"address-navigate");}}}
}
