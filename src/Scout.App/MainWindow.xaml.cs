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
    readonly System.Collections.ObjectModel.ObservableCollection<ResultItem> visibleResults=new();
    ListCollectionView? visibleResultsView;
    bool reconcilingResults,backgroundResultsRunning,backgroundResultsPending;
    int foregroundSearches;
    long resultPublications,resultChanges,previewCardBuilds,backdropApplications;
    double? searchFirstMs,searchLocalFirstMs,searchCompleteMs;
    long searchInputTimestamp;
    UiString searchTimingScope=UiStrings.InternalQuery;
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
    string lastQueryKey="";
    bool userSelectedResult;
    bool exiting,indexingBusy,paused,hotkeyAvailable=true,webVisible;
    int dirty,indexCount;
    DateTime changedAt=DateTime.UtcNow,lastScan=DateTime.UtcNow;
    HwndSource? source;
    WindowTarget previous;
    WebView2? browser;
    Task? browserInitialization;
    SmoothScroll? scroller;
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
        ResultItem.Running=path=>runningApps.ContainsKey(ShortcutMetadata.CachedTarget(path));
        using(var stream=Application.GetResourceStream(new Uri("pack://application:,,,/Assets/scout.ico"))!.Stream)trayIcon=new System.Drawing.Icon(stream);
        tray=new(){Text="Scout · "+PrimaryShortcut,Icon=trayIcon,Visible=true};
        tray.MouseUp+=(_,e)=>{if(e.Button==System.Windows.Forms.MouseButtons.Right)Dispatcher.BeginInvoke(new Action(ShowTrayMenu));};
        if(!App.SuppressAutomaticStartup)InitializeReleaseUpdates();
        runningTimer.Tick+=async(_,_)=>await RefreshRunning();
        tray.DoubleClick+=(_,_)=>Dispatcher.Invoke(ShowScout);
        searchTimer.Tick+=async(_,_)=>{searchTimer.Stop();await RefreshResults();};
        toastTimer.Tick+=(_,_)=>{toastTimer.Stop();ToastHost.Visibility=Visibility.Collapsed;UpdateLauncherLayout();};
        fileChangesTimer.Tick+=async(_,_)=>await ApplyFileChanges();
        updateTimer.Tick+=async(_,_)=>
        {
            _ = RunNtfsRuntimeMaintenance();
            _ = RunPdfTextMaintenance();
            _ = RunMftContinuation();
            _ = RunContentHashMaintenance();
            _ = RunContentExtractionMaintenance();
            _ = RunMediaRelocationMaintenance();
            _ = RunAutomaticSemantics();
            if(!paused&&!indexingBusy&&DateTime.UtcNow-changedAt>TimeSpan.FromSeconds(1)&&(changeJournal is null?(Volatile.Read(ref dirty)!=0||DateTime.UtcNow-lastScan>TimeSpan.FromMinutes(5)):catalogRefreshRequested))await IndexNow();
        };
        SourceInitialized+=(_,_)=>
        {
            source=HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);source.AddHook(Hook);
            if(ManualInitialization){ApplyAppearance();ApplyBackdrop();return;}
            hotkeyAvailable=Native.RegisterHotKey(source.Handle,1,0x4000|settings.HotkeyModifiers,settings.HotkeyKey);RegisterFavoriteKeys(settings.Favorites);ApplyWindowsKey();UpdateStatus();
            ApplyAppearance();ApplyBackdrop();
        };
        Loaded+=async(_,_)=>
        {
            var viewer=SmoothScroll.Find<ScrollViewer>(Results);if(viewer is not null)scroller=new SmoothScroll(viewer){Enabled=settings.SmoothScrolling};
            RestoreWindow();_ = Dispatcher.BeginInvoke(new Action(ApplyBackdrop),DispatcherPriority.ApplicationIdle);ModeChoice.SelectedIndex=0;UpdateRoots();UpdateLauncherLayout();QueryBox.Focus();
            if(Environment.GetCommandLineArgs().Contains("--background")&&!startupVisibilityRequested)Hide();
            if(!ManualInitialization)await InitializeAfterFirstFrame();
        };
        Activated+=(_,_)=>QueueBackdropRefresh();
        Deactivated+=(_,_)=>QueueBackdropRefresh();
        IsEnabledChanged+=(_,_)=>QueueBackdropRefresh();
        IsVisibleChanged+=(_,_)=>{if(IsVisible)QueueBackdropRefresh();if(!IsVisible){actionPanel?.Close();if(previewOpen)ClosePreview();}};
        Closing+=(_,e)=>{if(!exiting){e.Cancel=true;SaveBounds();Hide();}};
    }
    internal void ActivateExisting()=>ShowScout();
    void ShowScout()
    {
        var target=Native.Capture();if(Native.ValidExternal(target))previous=target;
        long activation=++shortcutActivationRevision;
        startupVisibilityRequested=true;ShowActivated=true;Show();WindowState=WindowState.Normal;
        // Use the foreground grant before monitor/backdrop/catalogue work can
        // spend it. WPF IsActive may be true while another process is foreground.
        TryActivateScout();MoveToPreferredMonitor();ClampWindow();QueueBackdropRefresh();
        RetryScoutActivation(activation);ScoutMotion.Reveal(Surface);BrandMascot.Greet();_ = RefreshApps();
        if(internalPageOpen){InternalPageHost.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));return;}
        if(webVisible)ReturnToLauncher();if(previewOpen)ClosePreview();showSuggestions=false;UpdateLauncherLayout();QueryBox.Focus();QueryBox.SelectAll();
    }
    IntPtr Hook(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {if(localRegisteredShortcut?.Receive(message,wParam,lParam)==true){handled=true;return IntPtr.Zero;}var frame=FrameMessage(message,wParam,lParam,ref handled);if(handled)return frame;if(message is 0x001A or 0x031A or 0x031E){Dispatcher.BeginInvoke(new Action(ApplyBackdrop),DispatcherPriority.ApplicationIdle);}if(message==0x0312&&favoriteKeys.TryGetValue(wParam.ToInt32(),out var favorite)){ExecuteFavorite(favorite).Observe("favorite-hotkey");handled=true;return IntPtr.Zero;}if(message==0x0312 && wParam.ToInt32()==1){ToggleFromShortcut(false);handled=true;}return IntPtr.Zero;}
    Task? scoutExit;
    async void ExitScout()
    {
        try{await ExitScoutAsync();}
        catch(Exception error){MessageBox.Show("No se pudo completar el cierre: "+error.Message,"Scout");}
    }
    internal Task ExitScoutAsync()=>scoutExit??=ExitScoutCore();
    async Task ExitScoutCore()
    {
        if(exiting)return;
        SaveBounds();exiting=true;
        if(Application.Current is App closingApp&&closingApp.StartupReceipt is {} closingReceipt)await closingReceipt.RecordAsync("closing");
        await StopReleaseUpdates();
        ntfsAccessLifetime.Cancel();
        pdfTextLifetime.Cancel();StopAppDiscovery();StopKeyBridge();StopLocalWindowsKey();var closingPreview=preview;closingPreview?.Dispose();var previewDrained=closingPreview?.DrainPdfRendering()??Task.CompletedTask;preview=null;
        queryCancellation?.Cancel();semanticCancellation?.Cancel();indexing?.Cancel();searchCoordinator.Dispose();
        runningTimer.Stop();searchTimer.Stop();updateTimer.Stop();fileChangesTimer.Stop();toastTimer.Stop();
        foreach(var watcher in watchers)watcher.Dispose();
        // Retire the owned engine off the dispatcher to interrupt requests, then
        // wait for leases, checkpoint writers and already admitted store work.
        var backgroundDrained=backgroundMaintenance.CloseAsync();
        var maintenanceDrained=DrainMaintenanceAsync();
        var catalogDrained=catalogCoordinator?.DrainAsync()??Task.CompletedTask;
        var pdfTextDrained=pdfTextCoordinator?.DisposeAsync().AsTask()??Task.CompletedTask;
        var drained=backendActivities.DrainAsync();ReleaseWorker();
        var modelsDrained=modelSessions?.CloseAsync()??Task.CompletedTask;
        await catalogDrained;await pdfTextDrained;await maintenanceDrained;await backgroundDrained;await drained;await semanticRelease;await modelsDrained;await previewDrained;
        if(changeJournal is not null)
        {
            try{await changeJournal.DisposeAsync();}
            catch(Exception error){changeJournalError="Cierre del diario incompleto; se reconciliará al iniciar: "+error.Message;}
            changeJournal=null;
        }
        if(source is not null){foreach(var id in favoriteKeys.Keys)Native.UnregisterHotKey(source.Handle,id);Native.UnregisterHotKey(source.Handle,1);source.RemoveHook(Hook);}
        trayMenu?.Dismiss();scroller?.Dispose();shellSmall?.Dispose();shellLarge?.Dispose();tray.Dispose();trayIcon.Dispose();browser?.Dispose();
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
        if(e.LeftButton==MouseButtonState.Pressed){MoveScoutWindow();e.Handled=true;}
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
        dialog.SetBackdropStatus(settings.UseBackdrop,backdropActive,backdropStatus);
        Action<bool,string> updateBackdrop=(active,status)=>dialog.SetBackdropStatus(settings.UseBackdrop,active,status);
        BackdropChanged+=updateBackdrop;
        dialog.SetEngineBusy(semanticBusy||queryBusy);
        dialog.CaptureStarted=()=>SetHotkeyCapture(true);
        dialog.CaptureEnded=()=>SetHotkeyCapture(false);
        dialog.Changed=()=>ApplyPreferences(dialog);
        dialog.OpenNtfs=ShowNtfsSettings;
        dialog.OpenUpdates=ShowReleaseUpdates;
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
    void Query_Changed(object sender,TextChangedEventArgs e)
    {if(Placeholder is null||internalPageOpen)return;ResetResultPages();BrandMascot.Typing(QueryBox.Text.Length>0);Placeholder.Visibility=QueryBox.Text.Length==0 ? Visibility.Visible : Visibility.Collapsed;showSuggestions=false;UpdateLauncherLayout();ScheduleSearch();}
    long lastSearchInput;
    bool ForegroundRecentlyActive=>foregroundSearches>0||searchTimer.IsEnabled||lastSearchInput>0&&System.Diagnostics.Stopwatch.GetElapsedTime(lastSearchInput)<TimeSpan.FromMilliseconds(600);
    void ScheduleSearch(){lastSearchInput=System.Diagnostics.Stopwatch.GetTimestamp();ResourceGovernor.Process.NotifyInput();if(internalPageOpen)return;userSelectedResult=false;searchInputTimestamp=System.Diagnostics.Stopwatch.GetTimestamp();InvalidateSearch();searchTimer.Stop();searchTimer.Start();}
    void Root_Changed(object sender,SelectionChangedEventArgs e){ResetResultPages();if(IsLoaded)ScheduleSearch();}
    async void Mode_Changed(object sender,SelectionChangedEventArgs e)
    {
        ResetResultPages();
        if(ModeChoice.SelectedItem is not ComboBoxItem item || Results is null)return;
        mode=item.Tag?.ToString()??SearchModes.All;if(previewOpen)ClosePreview();
        FilterBar.Visibility=mode is SearchModes.Files or SearchModes.Semantic ? Visibility.Visible : Visibility.Collapsed;
        if(webVisible)ReturnToLauncher();UpdateLauncherLayout();InvalidateSearch();await RefreshResults();QueryBox.Focus();
    }
    void InvalidateSearch(){semanticViewRefresh=null;searchRevision=searchCoordinator.Invalidate();}
    Task RefreshResults(bool background=false)=>backendActivities.RunAsync(()=>RefreshResultsCore(background));
    async Task RefreshResultsCore(bool background)
    {
        if(internalPageOpen||exiting)return;
        if(!background)foregroundSearches++;
        var observationWatch=System.Diagnostics.Stopwatch.StartNew();
        var observationOutcome=SearchOutcome.Cancelled;
        double observationDebounce=0;int? observationCandidates=null;bool observe=false,documentFailure=false;
        SearchCoordinator.SearchSession? searchSession=null;
        try
        {
        semanticResultsVisible=false;semanticViewRefresh=null;refreshCurrentDocuments=null;
        searchSession=searchCoordinator.Begin();searchRevision=searchSession.Revision;var token=searchSession.Token;
        var requested=System.Threading.Interlocked.Exchange(ref searchInputTimestamp,0L);
        var debounceMs=requested>0?System.Diagnostics.Stopwatch.GetElapsedTime(requested).TotalMilliseconds:0;
        observationDebounce=debounceMs;
        searchTimingScope=requested>0?UiStrings.FromUIRequestIncluding:UiStrings.InternalQueryExcludingDebounce;
        var watch=System.Diagnostics.Stopwatch.StartNew();searchFirstMs=searchLocalFirstMs=searchCompleteMs=null;
        var query=QueryBox.Text.Trim();var selectedMode=mode;
        if(!background&&query.Length>0)BrandMascot.SearchBegin(searchRevision,ExpandingCurrentResults);
        var queryPlan=SearchQuery.Parse(query);query=queryPlan.Text;
        if(queryPlan.HasFilters)selectedMode=queryPlan.Target switch{"apps"=>SearchModes.Apps,"system"=>SearchModes.System,"web"=>SearchModes.Web,_=>SearchModes.Files};
        observe=query.Length>0&&(selectedMode is SearchModes.All or SearchModes.Files);
        if(query.StartsWith("web:",StringComparison.OrdinalIgnoreCase)){selectedMode=SearchModes.Web;query=query[4..].Trim();}
        bool settingsQuery=SettingsCatalog.IsCategoryQuery(query);
        if(selectedMode==SearchModes.All&&settingsQuery)selectedMode=SearchModes.System;
        var hits=new List<ResultItem>();
        var calculation=selectedMode is SearchModes.All or SearchModes.System?QuickCalculator.Evaluate(query):QuickCalculator.Evaluate(null);
        if(CreateQuickCalculationItem(calculation) is {} calculationItem)hits.Add(calculationItem);
        bool localUtility=calculation.IsExpression||!queryPlan.HasFilters&&(WindowsSystemCommands.IsToolQuery(query)||ScoutActions.Intent(query)=="scout-updates");
        if(selectedMode is SearchModes.All or SearchModes.Favorites)
        {
            var matches=LauncherSelection.Favorites(settings.Favorites,query);
            hits.AddRange(matches.Select(FavoriteItem));
        }
        if(selectedMode is SearchModes.All or SearchModes.Favorites)
            hits.AddRange(LauncherSelection.Suggestions(SmartSuggestions(),query).Select(u=>new ResultItem(new(u.Title,u.Target,u.Project,"",u.Kind),ResultGroups.Frequent)));
        if(selectedMode==SearchModes.Semantic)
        {
            if(query.Length>0)hits.Add(new(new(UiText.Get(UiStrings.SearchMeaning,query),query,SearchModes.Semantic,"",HitKinds.Semantic),ResultGroups.SemanticPrompt));
        }
        else if(selectedMode==SearchModes.Web)
        {
            var url=query.Length==0 ? "https://www.google.com/" : Queries.Google(query);
            hits.Add(new(new(query.Length==0 ? UiText.Get(UiStrings.OpenGoogle) : UiText.Get(UiStrings.SearchGoogle,query),url,SearchModes.Web,"",HitKinds.Web),ResultGroups.Web));
        }
        else
        {
            if(selectedMode is SearchModes.All or SearchModes.Apps)
            {
                hits.AddRange(LauncherSelection.Applications(apps,query,selectedMode,settings.UseCounts,settings.RecentPaths)
                    .Select(hit=>new ResultItem(hit,ResultGroups.Applications)));
            }
            if(selectedMode is SearchModes.All or SearchModes.System)
            {
                var selected=LauncherSelection.Commands(query,selectedMode,settingsQuery,
                    new(semanticBusy,semanticPaused,indexingBusy,paused,queryBusy,semanticWorker is not null,settings.SemanticMode),settings.UseCounts);
                hits.AddRange(selected.Select(c=>new ResultItem(new(c.Title,"cmd:"+c.Id,c.Category,c.Detail,HitKinds.Command),c.Category==CommandCategories.Scout?ResultGroups.Scout:selectedMode==SearchModes.System ? c.Category : ResultGroups.Commands,c)));
            }
            if(!calculation.IsExpression&&(selectedMode is SearchModes.All or SearchModes.Files) && (query.Length>0||queryPlan.HasFilters))
            {
                var root=RootFilter.SelectedIndex>0 ? RootFilter.SelectedItem as string : null;
                try
                {
                    // Apps and commands are usable before a disk/content query completes.
                    if(!background&&!ExpandingCurrentResults&&searchSession.TryPublish(SearchPublicationStage.Launcher,()=>PublishResults(hits,selectedMode,query)))searchFirstMs=debounceMs+watch.Elapsed.TotalMilliseconds;
                    if(!await EnsureIndexReady())
                    {searchSession.TryPublish(SearchPublicationStage.Complete,()=>PublishResults(hits,selectedMode,query,true));return;}
                    if(!searchSession.IsCurrent)return;
                    void Documents(IEnumerable<Hit> documents)
                    {
                        hits.RemoveAll(h=>h.Hit.Kind is HitKinds.File or HitKinds.Folder);
                        hits.AddRange(documents.Where(h=>queryPlan.Matches(h.Path)).Select(h=>new ResultItem(h with{Project=h.Project+" · "+Path.GetFileName(Path.GetDirectoryName(h.Path))},MediaQuery.WantsAudio(query)?h.Media?.Channel=="audio_native"?ResultGroups.AudioVideo:ResultGroups.TextMatches:ResultGroups.Documents)));
                        if(hits.Any(h=>h.Hit.Kind is HitKinds.File or HitKinds.Folder))searchLocalFirstMs??=debounceMs+watch.Elapsed.TotalMilliseconds;
                    }
                    void Progress(SearchDocumentSnapshot snapshot)
                    {
                        void Apply()=>searchSession.TryPublish(snapshot.Stage,()=>
                        {
                            if(exiting)return;
                            Documents(snapshot.Documents);PublishResults(hits,selectedMode,query);
                            searchFirstMs??=debounceMs+watch.Elapsed.TotalMilliseconds;
                            if(snapshot.Semantic)semanticResultsVisible=true;
                        });
                        if(Dispatcher.CheckAccess())Apply();else Dispatcher.BeginInvoke(new Action(Apply));
                    }
                    var documentRequest=new SearchDocumentRequest(query,root,queryPlan,background){ResultLimit=documentResultLimit};
                    var documentSources=new WindowSearchSources(this,searchSession);
                    var documents=await searchCoordinator.SearchDocumentsAsync(searchSession,
                        documentRequest,documentSources,
                        new SearchDocumentOptions(settings.SemanticEnabled&&!localUtility,hits.Any(h=>h.Hit.Kind==HitKinds.App||h.Command is not null),TimeSpan.FromMilliseconds(300)),Progress);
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
            if(!calculation.IsExpression&&selectedMode==SearchModes.All && query.Length>0)hits.Add(new(new(UiText.Get(UiStrings.SearchGoogle,query),Queries.Google(query),SearchModes.Web,"",HitKinds.Web),ResultGroups.Web));
        }
        if(exiting||!searchSession.TryPublish(SearchPublicationStage.Complete,()=>PublishResults(hits,selectedMode,query,true)))return;
        searchCompleteMs=debounceMs+watch.Elapsed.TotalMilliseconds;searchFirstMs??=searchCompleteMs;
        observationCandidates=hits.Count(h=>h.Hit.Kind is HitKinds.File or HitKinds.Folder);observationOutcome=documentFailure?SearchOutcome.Failed:SearchOutcome.Completed;
        }
        catch(OperationCanceledException){observationOutcome=SearchOutcome.Cancelled;}
        catch { observationOutcome=SearchOutcome.Failed;throw; }
        finally
        {
            searchSession?.Complete(observationOutcome);
            if(observe)
            {
                searchTelemetry.Record(background?SearchStage.Background:SearchStage.Interactive,observationDebounce+observationWatch.Elapsed.TotalMilliseconds,observationCandidates,observationOutcome);
                SaveSearchTelemetry();
            }
            if(!background)
            {
                foregroundSearches--;
                if(foregroundSearches==0&&backgroundResultsPending)_ = RefreshIndexedResults();
            }
        }
    }
    void PublishResults(List<ResultItem> hits,string selectedMode,string query,bool complete=false)
    {
        var queryKey=selectedMode+"|"+RootFilter.SelectedIndex+"|"+query;
        bool queryChanged=queryKey!=lastQueryKey;
        var previousSelection=Results.SelectedItem;
        var prior=!queryChanged&&userSelectedResult ? previousSelection as ResultItem : null;lastQueryKey=queryKey;
        if(queryChanged){scroller?.Stop();SmoothScroll.Find<ScrollViewer>(Results)?.ScrollToTop();}
        var groupOrder=new ResultGroupComparer(home:query.Length==0);
        hits=hits.OrderBy(h=>h.Group,System.Collections.Generic.Comparer<string>.Create((a,b)=>groupOrder.Compare(a,b))).DistinctBy(h=>h.Hit.Path,StringComparer.OrdinalIgnoreCase).ToList();
        if(selectedMode==SearchModes.All&&query.Length>0)
        {
            // Local results remain first, including natural-language questions.
            var url=Queries.Google(query);hits.RemoveAll(h=>h.Hit.Kind==HitKinds.Web&&h.Hit.Path==url);
            var web=new ResultItem(new(UiText.Get(UiStrings.SearchGoogle,query),url,SearchModes.Web,"",HitKinds.Web),ResultGroups.Web);
            hits.Add(web);
        }

        var viewer=SmoothScroll.Find<ScrollViewer>(Results);var offset=viewer?.VerticalOffset??0;
        reconcilingResults=true;bool changed;
        try
        {
            if(visibleResultsView is null){visibleResultsView=new ListCollectionView(visibleResults);visibleResultsView.GroupDescriptions.Add(new PropertyGroupDescription("Group"){CustomSort=groupOrder});}
            if(queryChanged)((PropertyGroupDescription)visibleResultsView.GroupDescriptions[0]).CustomSort=groupOrder;
            if(!ReferenceEquals(Results.ItemsSource,visibleResultsView))Results.ItemsSource=visibleResultsView;
            changed=ResultReconciler.Apply(visibleResults,hits,h=>h.Hit.Path,(a,b)=>a.Hit==b.Hit&&a.Group==b.Group&&a.Command==b.Command);
            var selected=visibleResults.FirstOrDefault(h=>h.Hit.Path.Equals(prior?.Hit.Path,StringComparison.OrdinalIgnoreCase));
            Results.SelectedItem=selected??visibleResults.FirstOrDefault();
        }
        finally{reconcilingResults=false;}
        resultPublications++;if(changed)resultChanges++;
        BrandMascot.SearchPublished(searchRevision,hits.Count(item=>item.Hit.Kind is not (HitKinds.Web or HitKinds.Semantic)),changed,complete);
        UpdateMoreResults(hits.Count(item=>item.Hit.Kind is HitKinds.File or HitKinds.Folder),complete);
        if(queryChanged)
        {
            var publishedRevision=searchRevision;
            Dispatcher.BeginInvoke(new Action(()=>{if(searchRevision==publishedRevision&&lastQueryKey==queryKey)SmoothScroll.Find<ScrollViewer>(Results)?.ScrollToTop();}),DispatcherPriority.Loaded);
        }
        if(!ReferenceEquals(previousSelection,Results.SelectedItem)||queryChanged)UpdateResultSelection();
        else RefreshSelectionPreview();
        if(changed&&!queryChanged&&viewer is not null)
        {
            var publishedRevision=searchRevision;
            Dispatcher.BeginInvoke(new Action(()=>{if(searchRevision==publishedRevision&&lastQueryKey==queryKey)viewer.ScrollToVerticalOffset(offset);}),DispatcherPriority.Loaded);
        }
        bool noLocal=query.Length>0&&selectedMode is not (SearchModes.Web or SearchModes.Semantic)&&!hits.Any(h=>h.Hit.Kind is not (HitKinds.Web or HitKinds.Semantic));
        EmptyState.Visibility=noLocal?Visibility.Visible:Visibility.Collapsed;
        EmptyWebButton.Visibility=hits.Any(h=>h.Hit.Kind==HitKinds.Web)?Visibility.Collapsed:Visibility.Visible;
        EmptyStateTitle.Text=UiText.Get(!indexReady&&startupError.Length>0?UiStrings.EmptyIndexUnavailable:complete?UiStrings.EmptyTitle:UiStrings.EmptySearching);
        EmptyStateDetail.Text=UiText.Get(!indexReady?UiStrings.EmptyIndexHint:indexingBusy||mediaProcessing?UiStrings.EmptyPendingHint:UiStrings.EmptyScopeHint);
        UpdateStatus();
    }
    void EmptyWeb_Click(object sender,RoutedEventArgs e)
    {
        ModeChoice.SelectedIndex=5;
    }
    void Result_Changed(object sender,SelectionChangedEventArgs e){if(!reconcilingResults){userSelectedResult=true;if(Results.SelectedItem is not null)BrandMascot.Selection();UpdateResultSelection();}}
    void UpdateResultSelection()
    {
        if(OpenButton is null)return;
        var item=Results.SelectedItem as ResultItem;
        var label=UiText.Get(item?.Command is not null ? UiStrings.ActionRun : item?.Hit.Kind is HitKinds.Web or HitKinds.Semantic ? UiStrings.ActionSearch : UiStrings.ActionOpen);
        var footer=new StackPanel{Orientation=Orientation.Horizontal};footer.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0)});
        footer.Children.Add(new Border{BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(3),Padding=new Thickness(4,1,4,1),Child=new TextBlock{Text="↵",FontSize=10}.UseTheme(TextBlock.ForegroundProperty,"Muted")}.UseTheme(Border.BorderBrushProperty,"BorderBrush"));OpenButton.Content=footer;
        OpenButton.IsEnabled=item is not null;UpdateStatus();RefreshSelectionPreview();
    }
    void UpdateStatus()
    {
        if(Status is null)return;UpdateProgressChip();
        Status.ToolTip=UiText.Get(UiStrings.FooterDiagnosticsHint)+"\n"+indexPhase.Show()+"\n"+NtfsRuntimeSummary();
        // Routine background work belongs in Estado; keep the search surface stable.
        Status.Text=queryBusy ? UiText.Get(UiStrings.FooterSearching) : webVisible ? UiText.Get(UiStrings.FooterWeb) : paused ? UiText.Get(UiStrings.FooterPaused) : !indexReady ? UiText.Get(UiStrings.FooterPreparing) : UiText.Get(UiStrings.FooterCount,indexCount,windowsKey is not null||hotkeyAvailable ? PrimaryShortcut : UiText.Get(UiStrings.FooterShortcutBusy));
        if(indexReady&&!indexingBusy&&!semanticBusy&&!queryBusy&&(ntfsRuntime.Snapshot.State is NtfsRuntimeState.AuthorizationRequired or NtfsRuntimeState.ComponentMissing or NtfsRuntimeState.Degraded or NtfsRuntimeState.Faulted))
            Status.Text+=" · "+UiText.Get(UiStrings.FooterNtfsPending);
    }
    void Notify(string message)
    {if(exiting)return;Toast.Text=message;ToastHost.Visibility=Visibility.Visible;UpdateLauncherLayout();toastTimer.Stop();toastTimer.Start();}
    async Task RefreshIndexedResults()
    {
        bool CanRefresh()=>!exiting&&IsVisible&&!compact&&!actionPanelOpen&&foregroundSearches==0&&!internalPageOpen&&!webVisible&&!previewOpen&&!queryBusy&&!searchTimer.IsEnabled&&(mode is SearchModes.All or SearchModes.Files);
        if(exiting||!IsVisible||compact||actionPanelOpen||internalPageOpen||webVisible||previewOpen||mode is not (SearchModes.All or SearchModes.Files)){backgroundResultsPending=false;return;}
        backgroundResultsPending=true;if(backgroundResultsRunning||!CanRefresh())return;
        backgroundResultsRunning=true;
        try{while(backgroundResultsPending&&CanRefresh()){backgroundResultsPending=false;if(refreshCurrentDocuments is not {} refresh||!await refresh())await RefreshResults(background:true);}}
        catch(OperationCanceledException){}
        catch(Exception ex){changeJournalError="Resultados pendientes: "+ex.Message;}
        finally{backgroundResultsRunning=false;}
    }
    Task IndexNow()=>backendActivities.RunAsync(IndexNowCore);
    async Task IndexNowCore()
    {
        // Filename/content maintenance is independent from model work and queries.
        if(indexingBusy||catalogConfigurationChanging||exiting||!await EnsureIndexReady())return;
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
            lastScan=DateTime.UtcNow;indexCount=store.Count();if(workChanges.Complete(countBefore,indexCount))RequestAutomaticSemantics();indexPhase=scanOmitted>0?UiText.Get(UiStrings.NameCatalogUpDateIssues,scanOmitted):UiStrings.NameCatalogUpDate;fileProgressPercent=100;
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
            indexCount=store.Count();RequestAutomaticSemantics();await RefreshIndexedResults();UpdateStatus();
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
            catch(Exception ex){Notify("No se pudo vigilar la carpeta: "+ex.Message);}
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
        try{settings.Save();}catch(Exception ex){Notify("No se pudo guardar el uso reciente: "+ex.Message);}
    }
    async Task ExecuteSelected()
    {
        if(Results.SelectedItem is ResultItem item)await ExecuteItem(item);
    }
    async Task ExecuteItem(ResultItem item)
    {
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
                if(message is not null){Remember(item);if(command.Id.StartsWith("volume-")||command.Id=="mute"){foreach(var row in visibleResults.Where(r=>r.Command?.Id.StartsWith("volume-")==true||r.Command?.Id=="mute"))row.SetFeedback(message);}else if(command.Id.StartsWith("brightness-"))item.SetFeedback(message);else if(message.Length>0)Notify(message);else Hide();}
                return;
            }
            if(item.Hit.Kind==HitKinds.File&&(Path.GetExtension(item.Hit.Path).Equals(".pdf",StringComparison.OrdinalIgnoreCase)||LocalHtmlDocument.Supports(item.Hit.Path))){await ShowPreview();Remember(item);if(previewOpen&&string.Equals(previewPath,item.Hit.Path,StringComparison.OrdinalIgnoreCase))await LearnQuerySelectionAsync(selectionQuery,item);return;}
            BrandMascot.Launch();
            if(item.Hit.Kind!=HitKinds.App || !runningApps.TryGetValue(ShortcutMetadata.Read(item.Hit.Path).Target,out var running) || !RunningApps.Activate(running))Launcher.Open(item.Hit.Path);Remember(item);await LearnQuerySelectionAsync(selectionQuery,item);Hide();
        }
        catch(Exception ex){Notify(ex.Message);}
    }
    async void Open_Click(object sender,RoutedEventArgs e)=>await ExecuteSelected();
    async void Results_Open(object sender,MouseButtonEventArgs e)=>await ExecuteSelected();
    void Actions_Click(object sender,RoutedEventArgs e)=>ShowActions(false);
    void Settings_Click(object sender,RoutedEventArgs e)=>ShowActions(true);
    internal void RestoreQueryFocus(){if(IsActive&&IsVisible&&!webVisible&&!internalPageOpen)QueryBox.Focus();}
    ActionPanel? actionPanel;
    void ShowActions(bool settingsOnly)
    {
        if(actionPanel?.IsOpen==true){actionPanel.Close();return;}
        var entries=new List<PanelAction>();
        void Add(UiString title,UiString group,string icon,Action run,string shortcut="")=>entries.Add(new(UiText.Get(title),UiText.Get(group),icon,run,shortcut));
        if(!settingsOnly && !compact && !internalPageOpen && !webVisible && Results.SelectedItem is ResultItem result)
        {
            Add(settings.Favorites.Any(f=>f.Target.Equals(result.Hit.Path,StringComparison.OrdinalIgnoreCase))?UiStrings.MenuEditFavorite:UiStrings.MenuPinFavorite,UiStrings.MenuPersonalize,"PaintIcon",async()=>await PinSelected(result));
            if(result.Group==ResultGroups.Frequent)Add(UiStrings.MenuHideSuggestion,UiStrings.MenuPersonalize,"CloseIcon",async()=>{settings.HiddenSuggestions.Add(result.Hit.Path);settings.Save();await RefreshResults();});
            if(settings.Favorites.Any(f=>f.Target.Equals(result.Hit.Path,StringComparison.OrdinalIgnoreCase)))Add(UiStrings.MenuRemoveFavorite,UiStrings.MenuPersonalize,"CloseIcon",async()=>{if(CommitFavorites(settings.Favorites.Where(f=>!f.Target.Equals(result.Hit.Path,StringComparison.OrdinalIgnoreCase)).ToList()))await RefreshResults();});
            if(result.Hit.Kind is HitKinds.File or HitKinds.App or HitKinds.Folder)Add(UiStrings.MenuPreview,UiStrings.MenuResult,"SearchIcon",async()=>await ShowPreview(),UiText.Get(UiStrings.ShortcutPreview));
            Add(UiStrings.MenuOpenRun,UiStrings.MenuResult,"ExternalIcon",async()=>await ExecuteSelected(),"↵");
            if(result.Hit.Kind is HitKinds.App or HitKinds.File or HitKinds.Folder)
            {
                Add(UiStrings.MenuLocation,UiStrings.MenuResult,"FolderIcon",()=>{try{Launcher.Reveal(result.Hit.Path);}catch(Exception ex){Notify(ex.Message);}});
                Add(UiStrings.MenuInformation,UiStrings.MenuResult,"InfoIcon",()=>ShowResultDetails(result));
                if(result.Hit.Kind==HitKinds.File)Add(UiStrings.MenuIndexState,UiStrings.MenuResult,"InfoIcon",async()=>await ShowDocumentInspection(result.Hit.Path));
                Add(UiStrings.MenuCopyPath,UiStrings.MenuResult,"CopyIcon",()=>{try{Clipboard.SetText(result.Hit.Path);Notify(UiText.Get(UiStrings.ClipboardPathCopied));}catch(Exception ex){Notify(ex.Message);}});


            }
        }
        {
            if(settings.QueryLearningEnabled&&indexReady)
            {var currentQuery=SearchQuery.Parse(QueryBox.Text.Trim()).Text;if(currentQuery.Length>0)Add(UiStrings.MenuForgetQuery,UiStrings.MenuPrivacy,"CloseIcon",async()=>await ForgetQueryPreferencesAsync(currentQuery));}
            Add(UiStrings.TrayFavorites,UiStrings.MenuGeneral,"PaintIcon",async()=>await ManageFavorites());
            Add(UiStrings.MenuDiagnostics,UiStrings.MenuGeneral,"InfoIcon",ShowDiagnostics);
            Add(UiStrings.MenuStorage,UiStrings.MenuGeneral,"MemoryIcon",()=>OpenPreferences(PreferenceSection.Storage));
            Add(UiStrings.MenuPreferences,UiStrings.MenuGeneral,"SettingsIcon",Preferences);
            Add(UiStrings.MenuCenter,UiStrings.MenuGeneral,"CenterIcon",()=>{WindowState=WindowState.Normal;var area=CurrentWorkArea();Width=Math.Min(Width,area.Width);Height=Math.Min(Height,area.Height);Left=area.Left+(area.Width-Width)/2;Top=area.Top+(area.Height-Height)/2;});
            Add(UiStrings.TrayFolders,UiStrings.MenuIndex,"FolderIcon",async()=>await ChooseFolders());
            Add(UiStrings.MenuNtfs,UiStrings.MenuIndex,"FolderIcon",ShowNtfsSettings);
            if(!indexingBusy)Add(UiStrings.TrayUpdate,UiStrings.MenuIndex,"ReloadIcon",async()=>{paused=false;await IndexNow();});
            Add(paused ? UiStrings.MenuResume : UiStrings.MenuPause,UiStrings.MenuIndex,paused ? "PlayIcon" : "PauseIcon",async()=>{if(paused){paused=false;await IndexNow();}else{paused=true;indexing?.Cancel();UpdateStatus();}});
            Add(UiStrings.MenuRefreshApps,UiStrings.MenuIndex,"ReloadIcon",async()=>{await RefreshApps(true);Notify(appDiscoveryError.Length==0?UiText.Get(UiStrings.ApplicationListRefreshed):UiText.Get(UiStrings.CouldNotRefresh)+appDiscoveryError);});
            if(settings.SemanticEnabled)
            {
                if(!semanticBusy)Add(UiStrings.TraySemanticIndex,UiStrings.ModeSemantic,"BrainIcon",async()=>await IndexSemantic());
                if(semanticBusy)Add(semanticPaused?UiStrings.MenuResumeSemantic:UiStrings.MenuPauseSemantic,UiStrings.ModeSemantic,semanticPaused?"PlayIcon":"PauseIcon",ToggleSemanticPause);
                if(semanticBusy)Add(UiStrings.TrayCancelSemantic,UiStrings.ModeSemantic,"StopIcon",StopSemanticIndexing);
                if(!semanticBusy && !queryBusy && semanticWorker is not null)Add(UiStrings.TrayReleaseModel,UiStrings.ModeSemantic,"MemoryIcon",()=>{ReleaseWorker();Notify(UiText.Get(UiStrings.ModelReleased));});
            }
            Add(UiStrings.AboutTitle,UiStrings.KindApplication,"InfoIcon",ShowScoutInformation);
            Add(UiStrings.TrayExit,UiStrings.KindApplication,"ExitIcon",ExitScout);
        }
        actionPanel=new ActionPanel(settingsOnly||compact ? SettingsButton : ActionsButton,settingsOnly ? UiText.Get(UiStrings.MenuOptionsTitle) : !compact&&Results.SelectedItem is ResultItem selected ? selected.Title : UiText.Get(UiStrings.MenuActionsTitle),entries,settingsOnly);
    }
    async void Window_KeyDown(object sender,KeyEventArgs e)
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
        if(e.Key==Key.Enter && (QueryBox.IsKeyboardFocusWithin || Results.IsKeyboardFocusWithin)){e.Handled=true;if(compact){showSuggestions=true;UpdateLauncherLayout();Results.Focus();return;}if(searchTimer.IsEnabled){searchTimer.Stop();await RefreshResults();}await ExecuteSelected();}
        else if((e.Key is Key.Down or Key.Up) && (QueryBox.IsKeyboardFocusWithin || Results.IsKeyboardFocusWithin))
        {if(compact){showSuggestions=true;UpdateLauncherLayout();Results.Focus();e.Handled=true;return;}scroller?.Stop();var delta=e.Key==Key.Down ? 1 : -1;if(Results.Items.Count>0){Results.SelectedIndex=Math.Clamp(Results.SelectedIndex+delta,0,Results.Items.Count-1);Results.ScrollIntoView(Results.SelectedItem);}e.Handled=true;}
    }
    void ReturnToLauncher()
    {
        if(!webVisible)return;
        webVisible=false;BrowserPanel.Visibility=Visibility.Collapsed;LauncherPanel.Visibility=Visibility.Visible;
        OpenButton.Visibility=Visibility.Visible;ActionsButton.Visibility=Visibility.Visible;Title="Scout";

        UpdateLauncherLayout();ClampWindow();QueryBox.Focus();UpdateStatus();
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
    async Task EnsureBrowser()
    {
        browser=new WebView2{DefaultBackgroundColor=System.Drawing.Color.FromArgb(32,32,34)};BrowserHost.Children.Add(browser);
        var environment=await CoreWebView2Environment.CreateAsync(null,Path.Combine(ScoutSettings.DataDirectory,"WebProfile"));
        await browser.EnsureCoreWebView2Async(environment);
        browser.CoreWebView2.Settings.AreHostObjectsAllowed=false;browser.CoreWebView2.Settings.IsWebMessageEnabled=false;
        browser.CoreWebView2.SourceChanged+=(_,_)=>Address.Text=browser.Source?.ToString()??"";
        browser.CoreWebView2.HistoryChanged+=(_,_)=>BrowserBackButton.IsEnabled=browser.CanGoBack;
        browser.CoreWebView2.DocumentTitleChanged+=(_,_)=>{if(webVisible)Title="Scout · "+browser.CoreWebView2.DocumentTitle;};
        browser.CoreWebView2.NavigationStarting+=(_,e)=>{if(!Queries.IsWeb(e.Uri) && e.Uri!="about:blank"){e.Cancel=true;WebStatus.Text=UiText.Get(UiStrings.BrowserBlocked);}};
        browser.CoreWebView2.NewWindowRequested+=(_,e)=>{e.Handled=true;if(Queries.IsWeb(e.Uri))browser.CoreWebView2.Navigate(e.Uri);};
        browser.CoreWebView2.NavigationCompleted+=(_,e)=>WebStatus.Text=e.IsSuccess ? UiText.Get(UiStrings.BrowserReady) : UiText.Get(UiStrings.BrowserLoadError,e.WebErrorStatus);
        browser.CoreWebView2.FaviconChanged+=async(_,_)=>
        {
            try{using var stream=await browser.CoreWebView2.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);var icon=new BitmapImage();icon.BeginInit();icon.CacheOption=BitmapCacheOption.OnLoad;icon.StreamSource=stream;icon.EndInit();icon.Freeze();PageFavicon.Source=icon;}catch{PageFavicon.Source=null;}
        };
        browser.PreviewKeyDown+=(_,e)=>
        {if(e.Key==Key.Escape){e.Handled=true;ReturnToLauncher();}};
    }
    async Task Navigate(string url)
    {
        if(!Queries.IsWeb(url))return;if(previewOpen)ClosePreview();
        // Navigation preserves the window bounds; only the user changes the size.
        webVisible=true;UpdateLauncherLayout();LauncherPanel.Visibility=Visibility.Collapsed;BrowserPanel.Visibility=Visibility.Visible;OpenButton.Visibility=Visibility.Collapsed;ActionsButton.Visibility=Visibility.Collapsed;UpdateStatus();ClampWindow();
        try{browserInitialization??=EnsureBrowser();await browserInitialization;if(!exiting)browser!.CoreWebView2.Navigate(url);}
        catch(Exception ex){browserInitialization=null;browser?.Dispose();BrowserHost.Children.Clear();browser=null;WebStatus.Text=UiText.Get(UiStrings.BrowserInitError,ex.Message);}
    }
    void Browser_Return(object sender,RoutedEventArgs e)=>ReturnToLauncher();
    void Browser_Back(object sender,RoutedEventArgs e){if(browser?.CanGoBack==true)browser.GoBack();}
    void Browser_Reload(object sender,RoutedEventArgs e){if(browser?.CoreWebView2 is not null)browser.Reload();}
    void Browser_External(object sender,RoutedEventArgs e)
    {try{if(Queries.IsWeb(Address.Text))Launcher.Open(Address.Text);}catch(Exception ex){WebStatus.Text=ex.Message;}}
    async void Address_KeyDown(object sender,KeyEventArgs e)
    {if(e.Key==Key.Enter){e.Handled=true;var text=Address.Text.Trim();await Navigate(Queries.IsWeb(text) ? text : Queries.Google(text));}}
}
