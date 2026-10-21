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
    bool applyingFileChanges;
    CancellationTokenSource? searchCancellation;
    readonly SemaphoreSlim fileSearchGate=new(1);
    readonly System.Collections.ObjectModel.ObservableCollection<ResultItem> visibleResults=new();
    ListCollectionView? visibleResultsView;
    bool reconcilingResults,backgroundResultsRunning,backgroundResultsPending;
    int foregroundSearches;
    long resultPublications,resultChanges,previewCardBuilds,backdropApplications;
    double? searchFirstMs,searchLocalFirstMs,searchCompleteMs;
    long searchInputTimestamp;
    string searchTimingScope="Consulta interna";
    string indexPhase="Índice guardado disponible";
    bool semanticResultsVisible;
    readonly System.Windows.Forms.NotifyIcon tray;
    System.Drawing.Icon trayIcon;
    List<Hit> apps=[];
    readonly DispatcherTimer runningTimer=new(){Interval=TimeSpan.FromSeconds(2)};
    Dictionary<string,WindowTarget> runningApps=new(StringComparer.OrdinalIgnoreCase);
    bool refreshingRunning;
    CancellationTokenSource? indexing;
    string mode="Todo";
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
        previous=Native.Capture();
        settings=ScoutSettings.Load();
        ConfigureMediaExtraction();
        Application.Current.Resources["UseAnimations"]=settings.UseAnimations;
        InitializeComponent();ApplyTypeface();
        ResultItem.OverridePath=null;
        ResultItem.Running=path=>runningApps.ContainsKey(ShortcutMetadata.CachedTarget(path));
        using(var stream=Application.GetResourceStream(new Uri("pack://application:,,,/Assets/scout.ico"))!.Stream)trayIcon=new System.Drawing.Icon(stream);
        tray=new(){Text="Scout · "+PrimaryShortcut,Icon=trayIcon,Visible=true};
        tray.MouseUp+=(_,e)=>{if(e.Button==System.Windows.Forms.MouseButtons.Right)Dispatcher.BeginInvoke(new Action(ShowTrayMenu));};
        ApplyAppearance();
        runningTimer.Tick+=async(_,_)=>await RefreshRunning();
        tray.DoubleClick+=(_,_)=>Dispatcher.Invoke(ShowScout);
        searchTimer.Tick+=async(_,_)=>{searchTimer.Stop();await RefreshResults();};
        toastTimer.Tick+=(_,_)=>{toastTimer.Stop();ToastHost.Visibility=Visibility.Collapsed;UpdateLauncherLayout();};
        fileChangesTimer.Tick+=async(_,_)=>await ApplyFileChanges();
        updateTimer.Tick+=async(_,_)=>
        {
            _ = RunPdfTextMaintenance();
            _ = RunMftContinuation();
            _ = RunAutomaticSemantics();
            if(!paused && !indexingBusy && ((Volatile.Read(ref dirty)!=0 && DateTime.UtcNow-changedAt>TimeSpan.FromSeconds(1)) || DateTime.UtcNow-lastScan>TimeSpan.FromMinutes(5)))await IndexNow();
        };
        SourceInitialized+=(_,_)=>
        {
            source=HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);source.AddHook(Hook);ApplyAppearance();ApplyBackdrop();
            if(ManualInitialization)return;
            hotkeyAvailable=Native.RegisterHotKey(source.Handle,1,0x4000|settings.HotkeyModifiers,settings.HotkeyKey);RegisterFavoriteKeys(settings.Favorites);ApplyWindowsKey();UpdateStatus();
        };
        Loaded+=async(_,_)=>
        {
            var viewer=SmoothScroll.Find<ScrollViewer>(Results);if(viewer is not null)scroller=new SmoothScroll(viewer){Enabled=settings.SmoothScrolling};
            RestoreWindow();_ = Dispatcher.BeginInvoke(new Action(ApplyBackdrop),DispatcherPriority.ApplicationIdle);ModeChoice.SelectedIndex=0;UpdateRoots();UpdateLauncherLayout();QueryBox.Focus();
            if(Environment.GetCommandLineArgs().Contains("--background"))Hide();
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
        Show();WindowState=WindowState.Normal;MoveToPreferredMonitor();ClampWindow();ApplyBackdrop();Activate();ScoutMotion.Reveal(Surface);BrandMascot.Greet();_ = RefreshApps(true);
        if(internalPageOpen){InternalPageHost.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));return;}
        if(webVisible)ReturnToLauncher();if(previewOpen)ClosePreview();showSuggestions=false;UpdateLauncherLayout();QueryBox.Focus();QueryBox.SelectAll();
    }
    IntPtr Hook(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {var frame=FrameMessage(message,wParam,lParam,ref handled);if(handled)return frame;if(message is 0x001A or 0x031A or 0x031E){Dispatcher.BeginInvoke(new Action(ApplyBackdrop),DispatcherPriority.ApplicationIdle);}if(message==0x0312&&favoriteKeys.TryGetValue(wParam.ToInt32(),out var favorite)){_ = ExecuteFavorite(favorite);handled=true;return IntPtr.Zero;}if(message==0x0312 && wParam.ToInt32()==1){if(IsVisible && IsActive)Hide();else ShowScout();handled=true;}return IntPtr.Zero;}
    Task? scoutExit;
    async void ExitScout()
    {
        try{await ExitScoutAsync();}
        catch(Exception error){MessageBox.Show("No se pudo completar el cierre: "+error.Message,"Scout");}
    }
    Task ExitScoutAsync()=>scoutExit??=ExitScoutCore();
    async Task ExitScoutCore()
    {
        if(exiting)return;
        SaveBounds();exiting=true;
        ntfsAccessLifetime.Cancel();
        pdfTextLifetime.Cancel();StopAppDiscovery();windowsKey?.Dispose();preview?.Dispose();preview=null;
        queryCancellation?.Cancel();semanticCancellation?.Cancel();indexing?.Cancel();searchCancellation?.Cancel();
        runningTimer.Stop();searchTimer.Stop();updateTimer.Stop();fileChangesTimer.Stop();toastTimer.Stop();
        foreach(var watcher in watchers)watcher.Dispose();
        // Retire the owned engine off the dispatcher to interrupt requests, then
        // wait for leases, checkpoint writers and already admitted store work.
        var drained=backendActivities.DrainAsync();ReleaseWorker();
        await drained;await semanticRelease;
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
    void Preferences()=>OpenPreferences("General");
    void OpenPreferences(string section)
    {
        if(source is null)return;
        var dialog=new PreferencesWindow(settings,section,ReadOcrLanguages()){Owner=this};
        dialog.SetEngineBusy(semanticBusy||queryBusy);
        dialog.CaptureStarted=()=>SetHotkeyCapture(true);
        dialog.CaptureEnded=()=>SetHotkeyCapture(false);
        dialog.Changed=()=>ApplyPreferences(dialog);
        dialog.OpenNtfs=ShowNtfsSettings;
        dialog.SectionChanged=title=>{if(internalPageOpen)PageTitle.Text=title;};
        ShowInternalWindow(dialog,_=>
        {
            dialog.Changed=null;dialog.SectionChanged=null;
            SetHotkeyCapture(false);ApplyPreferences(dialog);
        });
    }
    void ApplyPreferences(PreferencesWindow dialog)
    {
        try
        {
            if(source is null)return;
            bool mediaChanged=System.Text.Json.JsonSerializer.Serialize(settings.Media)!=System.Text.Json.JsonSerializer.Serialize(dialog.Media);
            if(mediaChanged&&(indexingBusy||applyingFileChanges||semanticBusy||queryBusy))
            {dialog.SetSaveStatus(false,"Espera a que termine la tarea antes de cambiar la lectura de imágenes o audio.");return;}
            bool nativeChanged=settings.SemanticBackend!=dialog.Backend||settings.SemanticNativeDevice!=dialog.NativeDevice||settings.SemanticNativeRuntimePath!=dialog.NativeRuntimePath||settings.SemanticNativeModelPath!=dialog.NativeModelPath;
            if((nativeChanged||settings.SemanticDevice!=dialog.Device||settings.SemanticMode!=dialog.SemanticMode||settings.SemanticScope!=dialog.Scope)&&(semanticBusy||queryBusy))
            {dialog.RestoreEngineSettings(settings);dialog.SetEngineBusy(true);dialog.SetSaveStatus(false,"Detén la tarea o espera a que termine antes de cambiar el motor o su dispositivo.");return;}
            bool keyChanged=dialog.Modifiers!=settings.HotkeyModifiers||dialog.VirtualKey!=settings.HotkeyKey;
            if(keyChanged)
            {
                Native.UnregisterHotKey(source.Handle,1);
                if(!Native.RegisterHotKey(source.Handle,1,0x4000|dialog.Modifiers,dialog.VirtualKey))
                {
                    if(!hotkeyCapture)hotkeyAvailable=Native.RegisterHotKey(source.Handle,1,0x4000|settings.HotkeyModifiers,settings.HotkeyKey);
                    dialog.RestoreHotkey(settings.HotkeyModifiers,settings.HotkeyKey);
                    dialog.SetSaveStatus(false,"La combinación está ocupada. Se conserva el atajo anterior.");return;
                }
                settings.HotkeyModifiers=dialog.Modifiers;settings.HotkeyKey=dialog.VirtualKey;hotkeyAvailable=true;
                if(hotkeyCapture){Native.UnregisterHotKey(source.Handle,1);hotkeyAvailable=false;}
            }
            bool windowsKeyChanged=settings.UseWindowsKey!=dialog.UseWindowsKey;
            bool startupChanged=settings.StartWithWindows!=dialog.Startup;
            bool previousStartup=settings.StartWithWindows;
            bool engineChanged=settings.SemanticMode!=dialog.SemanticMode||settings.SemanticDevice!=dialog.Device||nativeChanged;
            bool appearanceChanged=settings.BrandColor!=dialog.BrandColor||settings.IconPack!=dialog.IconPack;
            bool glassChanged=settings.UseBackdrop!=dialog.Backdrop||settings.BackdropTint!=dialog.Tint;
            bool fontChanged=settings.Typeface!=dialog.Typeface;
            bool animationsChanged=settings.UseAnimations!=dialog.Animations;
            bool disablingSemantics=settings.SemanticEnabled&&!dialog.Semantic;
            settings.Typeface=dialog.Typeface;settings.SmoothScrolling=dialog.Smooth;settings.UseAnimations=dialog.Animations;
            settings.UseWindowsKey=dialog.UseWindowsKey;settings.StartWithWindows=dialog.Startup;
            settings.SemanticMode=dialog.SemanticMode;settings.MonitorMode=dialog.MonitorMode;
            settings.SemanticScope=dialog.Scope;settings.SemanticDevice=dialog.Device;
            settings.SemanticBackend=dialog.Backend;settings.SemanticNativeDevice=dialog.NativeDevice;settings.SemanticNativeRuntimePath=dialog.NativeRuntimePath;settings.SemanticNativeModelPath=dialog.NativeModelPath;
            if(mediaChanged){settings.Media=System.Text.Json.JsonSerializer.Deserialize<MediaOptions>(System.Text.Json.JsonSerializer.Serialize(dialog.Media))??new();ConfigureMediaExtraction();Interlocked.Exchange(ref dirty,1);changedAt=DateTime.UtcNow;}
            settings.AutomaticFavorites=dialog.AutoFavorites;settings.CompactLauncher=dialog.Compact;
            settings.BackdropTint=dialog.Tint;settings.UseBackdrop=dialog.Backdrop;
            settings.IconPack=dialog.IconPack;settings.BrandShape="Scout";settings.BrandColor=dialog.BrandColor;settings.SemanticEnabled=dialog.Semantic;
            if(windowsKeyChanged&&!hotkeyCapture)ApplyWindowsKey();
            if(startupChanged)
            {
                try{ApplyStartup();}
                catch{settings.StartWithWindows=previousStartup;throw;}
            }
            if(engineChanged&&!semanticBusy&&!queryBusy)ReleaseWorker();
            if(disablingSemantics){semanticCancellation?.Cancel();queryCancellation?.Cancel();if(!semanticBusy&&!queryBusy){semanticWorker?.Dispose();semanticWorker=null;}}
            if(appearanceChanged)ApplyAppearance();
            if(glassChanged)ApplyBackdrop();
            if(fontChanged)ApplyTypeface();
            if(animationsChanged){Application.Current.Resources["UseAnimations"]=settings.UseAnimations;BrandMascot.RefreshMotion();}
            if(scroller is not null){scroller.Stop();scroller.Enabled=dialog.Smooth;}
            foreach(var scroll in pageScrollers){scroll.Stop();scroll.Enabled=dialog.Smooth;}
            settings.Save();automaticSemanticFailed=false;RequestAutomaticSemantics();UpdateLauncherLayout();UpdateStatus();dialog.SetSaveStatus(true);
        }
        catch(Exception ex){dialog.SetSaveStatus(false,"No se pudo aplicar el cambio: "+ex.Message);}
    }
    void Hide_Click(object sender,RoutedEventArgs e)=>Hide();
    void UpdateRoots()
    {RootFilter.Items.Clear();RootFilter.Items.Add("Todas las carpetas");foreach(var root in settings.Roots)RootFilter.Items.Add(root);RootFilter.SelectedIndex=0;}
    void Query_Changed(object sender,TextChangedEventArgs e)
    {if(Placeholder is null||internalPageOpen)return;BrandMascot.Typing(QueryBox.Text.Length>0);Placeholder.Visibility=QueryBox.Text.Length==0 ? Visibility.Visible : Visibility.Collapsed;showSuggestions=false;UpdateLauncherLayout();ScheduleSearch();}
    void ScheduleSearch(){ResourceGovernor.Process.NotifyInput();if(internalPageOpen)return;userSelectedResult=false;searchInputTimestamp=System.Diagnostics.Stopwatch.GetTimestamp();searchRevision++;searchCancellation?.Cancel();searchTimer.Stop();searchTimer.Start();}
    void Root_Changed(object sender,SelectionChangedEventArgs e){if(IsLoaded)ScheduleSearch();}
    async void Mode_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(ModeChoice.SelectedItem is not ComboBoxItem item || Results is null)return;
        mode=item.Content.ToString()??"Todo";if(previewOpen)ClosePreview();
        FilterBar.Visibility=mode is "Archivos" or "Semántica" ? Visibility.Visible : Visibility.Collapsed;
        if(webVisible)ReturnToLauncher();UpdateLauncherLayout();searchRevision++;await RefreshResults();QueryBox.Focus();
    }
    Task RefreshResults(bool background=false)=>backendActivities.RunAsync(()=>RefreshResultsCore(background));
    async Task RefreshResultsCore(bool background)
    {
        if(internalPageOpen)return;
        if(!background)foregroundSearches++;
        var observationWatch=System.Diagnostics.Stopwatch.StartNew();
        var observationOutcome=SearchOutcome.Cancelled;
        double observationDebounce=0;int? observationCandidates=null;bool observe=false;
        try
        {
        semanticResultsVisible=false;
        searchCancellation?.Cancel();searchCancellation?.Dispose();searchCancellation=new();var token=searchCancellation.Token;
        var requested=System.Threading.Interlocked.Exchange(ref searchInputTimestamp,0L);
        var debounceMs=requested>0?System.Diagnostics.Stopwatch.GetElapsedTime(requested).TotalMilliseconds:0;
        observationDebounce=debounceMs;
        searchTimingScope=requested>0?"Desde solicitud UI, incluye debounce":"Consulta interna, sin debounce";
        var watch=System.Diagnostics.Stopwatch.StartNew();searchFirstMs=searchLocalFirstMs=searchCompleteMs=null;
        var revision=++searchRevision;var query=QueryBox.Text.Trim();var selectedMode=mode;
        var queryPlan=SearchQuery.Parse(query);query=queryPlan.Text;
        if(queryPlan.HasFilters)selectedMode=queryPlan.Target switch{"apps"=>"Apps","system"=>"Sistema","web"=>"Internet",_=>"Archivos"};
        observe=query.Length>0&&(selectedMode is "Todo" or "Archivos");
        if(query.StartsWith("web:",StringComparison.OrdinalIgnoreCase)){selectedMode="Internet";query=query[4..].Trim();}
        bool settingsQuery=SettingsCatalog.IsCategoryQuery(query);
        if(selectedMode=="Todo"&&settingsQuery)selectedMode="Sistema";
        var hits=new List<ResultItem>();
        if(selectedMode is "Todo" or "Favoritos")
        {
            var matches=settings.Favorites.Where(f=>query.Length==0||(!string.IsNullOrWhiteSpace(f.Alias)&&FavoriteRules.Alias(f.Alias).StartsWith(FavoriteRules.Alias(query)))||Ranking.Score(f.Title,query)>int.MinValue).OrderByDescending(f=>query.Length>0&&FavoriteRules.Alias(f.Alias)==FavoriteRules.Alias(query));
            hits.AddRange(matches.Select(FavoriteItem));
        }
        if(selectedMode is "Todo" or "Favoritos")
            hits.AddRange(SmartSuggestions().Where(u=>query.Length==0||Ranking.Score(u.Title,query)>int.MinValue).Select(u=>new ResultItem(new(u.Title,u.Target,u.Project,"",u.Kind),"Favoritos automáticos")));
        int Uses(string key)=>settings.UseCounts.GetValueOrDefault(key);
        if(selectedMode=="Semántica")
        {
            if(query.Length>0)hits.Add(new(new("Buscar por significado: «"+query+"»",query,"Semántica","","Semántica"),"Pulsa Enter para consultar el modelo local"));
        }
        else if(selectedMode=="Internet")
        {
            var url=query.Length==0 ? "https://www.google.com/" : Queries.Google(query);
            hits.Add(new(new(query.Length==0 ? "Abrir Google" : "Buscar «"+query+"» en Google",url,"Internet","","Web"),"Internet"));
        }
        else
        {
            if(selectedMode is "Todo" or "Apps")
            {
                int Score(Hit h)
                {
                    var score=ApplicationSearch.Score(h.Title,query,Uses(h.Path));
                    if(h.Title=="PowerShell 7" && Ranking.Normalize(query)=="pwsh")return 1500;
                    if(score==int.MinValue)return score;
                    if(h.Title=="PowerShell 7" && (query.Length==0 || Ranking.Normalize(query).Contains("powershell")))score+=180;
                    if(query.Length==0 && new[]{"chatgpt","matlab","arduino","notepad","bloc de notas","visual studio code"}.Any(n=>Ranking.Normalize(h.Title).StartsWith(n)))score+=150;
                    if(query.Length==0 && settings.RecentPaths.Contains(h.Path))score+=250;
                    return score;
                }
                hits.AddRange(apps.Select(h=>(Hit:h,Score:Score(h))).Where(x=>x.Score!=int.MinValue)
                    .OrderByDescending(x=>x.Score).ThenBy(x=>x.Hit.Title).Take(selectedMode=="Apps" ? 60 : query.Length==0 ? 7 : 10)
                    .Select(x=>new ResultItem(x.Hit,query.Length==0 ? "Sugerencias" : "Aplicaciones")));
            }
            if(selectedMode is "Todo" or "Sistema")
            {
                var commands=CommandCatalog.All.Where(c=>ScoutActions.Available(c.Id,semanticBusy,semanticPaused,indexingBusy,paused,queryBusy,semanticWorker is not null)).Select(ScoutCommandState).Where(c=>!settingsQuery||c.Id.StartsWith("win:")||c.Id=="settings"||c.Category=="Scout").Where(c=>!new[]{"settings-sound","settings-display","settings-wifi","settings-bluetooth","settings-power","settings-apps"}.Contains(c.Id)).Select(c=>(Command:c,Score:ScoutActions.Score(c,query,Uses("cmd:"+c.Id))))
                    .Where(x=>x.Score!=int.MinValue).OrderByDescending(x=>x.Score).ThenBy(x=>x.Command.Title);
                IEnumerable<CommandSpec> selected=commands.Select(x=>x.Command);
                if(selectedMode=="Todo" && query.Length==0)
                    selected=new[]{"scout-status","scout-favorites","scout-preferences","desktop","play-pause"}.Select(id=>CommandCatalog.All.Single(c=>c.Id==id));
                else if(selectedMode=="Todo")selected=selected.Take(12);
                hits.AddRange(selected.Select(c=>new ResultItem(new(c.Title,"cmd:"+c.Id,c.Category,c.Detail,"Sistema"),c.Category=="Scout"?"Scout":selectedMode=="Sistema" ? c.Category : "Comandos",c)));
            }
            if((selectedMode is "Todo" or "Archivos") && (query.Length>0||queryPlan.HasFilters))
            {
                var root=RootFilter.SelectedIndex>0 ? RootFilter.SelectedItem as string : null;
                try
                {
                    // Apps and commands are usable before a disk/content query completes.
                    if(!background){PublishResults(hits,selectedMode,query);searchFirstMs=debounceMs+watch.Elapsed.TotalMilliseconds;}
                    if(!await EnsureIndexReady())return;
                    if(revision!=searchRevision||token.IsCancellationRequested)return;
                    var names=await MeasureSearch(SearchStage.Names,()=>Task.Run(()=>store.SearchNames(query,root,token,queryPlan),token));
                    if(revision!=searchRevision||token.IsCancellationRequested)return;
                    void Documents(IEnumerable<Hit> documents)
                    {
                        hits.RemoveAll(h=>h.Hit.Kind=="Archivo");
                        hits.AddRange(documents.Where(h=>queryPlan.Matches(h.Path)).Select(h=>new ResultItem(h with{Project=h.Project+" · "+Path.GetFileName(Path.GetDirectoryName(h.Path))},MediaQuery.WantsAudio(query)?h.Media?.Channel=="audio_native"?"Audio y video":"Coincidencias de texto":"Documentos")));
                        if(hits.Any(h=>h.Hit.Kind=="Archivo"))searchLocalFirstMs??=debounceMs+watch.Elapsed.TotalMilliseconds;
                    }
                    Documents(names);
                    if(!background&&names.Count>0){PublishResults(hits,selectedMode,query);searchFirstMs??=debounceMs+watch.Elapsed.TotalMilliseconds;}
                    List<Hit> files;
                    var phraseWatch=System.Diagnostics.Stopwatch.StartNew();bool phrasePhaseFinished=false;
                    files=await MeasureSearch(SearchStage.Lexical,async()=>
                    {
                        await fileSearchGate.WaitAsync(token);
                        try{return await Task.Run(()=>store.SearchContent(query,root,token,partial=>
                        {
                            searchTelemetry.Record(SearchStage.LexicalFirst,phraseWatch.Elapsed.TotalMilliseconds,partial.Count);
                            if(background)return;
                            Dispatcher.BeginInvoke(new Action(()=>
                            {
                                if(phrasePhaseFinished||exiting||revision!=searchRevision||token.IsCancellationRequested)return;
                                Documents(HybridSearch.Fuse(query,partial.ToList(),names).Select(h=>h.Hit));
                                PublishResults(hits,selectedMode,query);searchFirstMs??=debounceMs+watch.Elapsed.TotalMilliseconds;
                            }));
                        },queryPlan),token);}
                        finally{fileSearchGate.Release();}
                    });
                    phrasePhaseFinished=true;
                    if(revision!=searchRevision||token.IsCancellationRequested)return;
                    Documents(HybridSearch.Fuse(query,files,names).Select(h=>h.Hit));
                    if(!background){PublishResults(hits,selectedMode,query);searchFirstMs??=debounceMs+watch.Elapsed.TotalMilliseconds;}
                    // Keep launcher prefixes instant; natural file searches enrich the
                    // already visible lexical results after the user pauses typing.
                    bool launcherMatch=hits.Any(h=>h.Hit.Kind=="App"||h.Command is not null);
                    bool phrase=System.Text.RegularExpressions.Regex.Matches(query,@"[\p{L}\p{N}]+").Count>1;
                    if(!background&&settings.SemanticEnabled&&HybridSearch.ShouldUseSemantic(query)&&(!launcherMatch||phrase))
                    {
                        await Task.Delay(300,token);
                        try
                        {
                            var semantic=await MeasureSearch(SearchStage.Semantic,()=>FindSemanticHitsProgressive(query,root,token,textHits=>
                            {
                                if(exiting||revision!=searchRevision||token.IsCancellationRequested||textHits.Count==0)return;
                                Documents(HybridSearch.Fuse(query,files,names,textHits.ToArray()).Select(h=>h.Hit));
                                PublishResults(hits,selectedMode,query);
                                semanticResultsVisible=true;
                            }));
                            if(exiting||revision!=searchRevision||token.IsCancellationRequested)return;
                            Documents(HybridSearch.Fuse(query,files,names,semantic).Select(h=>h.Hit));
                            semanticResultsVisible=true;
                        }
                        catch(OperationCanceledException){return;}
                        catch(Exception ex){if(exiting||revision!=searchRevision||token.IsCancellationRequested)return;semanticError=ex.Message;Notify("La búsqueda por significado no está disponible. Se conservan los resultados de texto.");}
                    }
                }
                catch(OperationCanceledException){return;}
                catch(Exception ex){if(token.IsCancellationRequested)return;Notify("Error de búsqueda: "+ex.Message);}
            }
            if(selectedMode=="Todo" && query.Length>0)hits.Add(new(new("Buscar «"+query+"» en Google",Queries.Google(query),"Internet","","Web"),"Internet"));
        }
        if(revision!=searchRevision || exiting||token.IsCancellationRequested)return;
        PublishResults(hits,selectedMode,query);
        searchCompleteMs=debounceMs+watch.Elapsed.TotalMilliseconds;searchFirstMs??=searchCompleteMs;
        observationCandidates=hits.Count(h=>h.Hit.Kind=="Archivo");observationOutcome=SearchOutcome.Completed;
        }
        catch { observationOutcome=SearchOutcome.Failed;throw; }
        finally
        {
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
    void PublishResults(List<ResultItem> hits,string selectedMode,string query)
    {
        var queryKey=selectedMode+"|"+RootFilter.SelectedIndex+"|"+query;
        bool queryChanged=queryKey!=lastQueryKey;
        var previousSelection=Results.SelectedItem;
        var prior=!queryChanged&&userSelectedResult ? previousSelection as ResultItem : null;lastQueryKey=queryKey;
        if(queryChanged){scroller?.Stop();SmoothScroll.Find<ScrollViewer>(Results)?.ScrollToTop();}
        var groupOrder=new ResultGroupComparer();
        hits=hits.OrderBy(h=>h.Group,System.Collections.Generic.Comparer<string>.Create((a,b)=>groupOrder.Compare(a,b))).DistinctBy(h=>h.Hit.Path,StringComparer.OrdinalIgnoreCase).ToList();
        if(selectedMode=="Todo"&&query.Length>0)
        {
            // Local results remain first, including natural-language questions.
            var url=Queries.Google(query);hits.RemoveAll(h=>h.Hit.Kind=="Web"&&h.Hit.Path==url);
            var web=new ResultItem(new("Buscar «"+query+"» en Google",url,"Internet","","Web"),"Internet");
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
        EmptyState.Visibility=hits.Count==0 ? Visibility.Visible : Visibility.Collapsed;UpdateStatus();
    }
    void Result_Changed(object sender,SelectionChangedEventArgs e){if(!reconcilingResults){userSelectedResult=true;UpdateResultSelection();}}
    void UpdateResultSelection()
    {
        if(OpenButton is null)return;
        var item=Results.SelectedItem as ResultItem;
        var label=item?.Command is not null ? "Ejecutar" : item?.Hit.Kind is "Web" or "Semántica" ? "Buscar" : "Abrir";
        var footer=new StackPanel{Orientation=Orientation.Horizontal};footer.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0)});
        footer.Children.Add(new Border{BorderBrush=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(85,87,96)),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(3),Padding=new Thickness(4,1,4,1),Child=new TextBlock{Text="↵",FontSize=10,Foreground=System.Windows.Media.Brushes.LightGray}});OpenButton.Content=footer;
        OpenButton.IsEnabled=item is not null;UpdateStatus();RefreshSelectionPreview();
    }
    void UpdateStatus()
    {
        if(Status is null)return;UpdateProgressChip();
        Status.Text=(semanticBusy||queryBusy) ? SemanticSummary() : webVisible ? "Internet integrado" : indexingBusy ? indexPhase : paused ? "Indexación pausada" : !indexReady ? indexPhase : $"{indexCount:N0} archivos · {(windowsKey is not null||hotkeyAvailable ? PrimaryShortcut : "Atajo ocupado: usa la bandeja")}";
    }
    void Notify(string message)
    {if(exiting)return;Toast.Text=message;ToastHost.Visibility=Visibility.Visible;UpdateLauncherLayout();toastTimer.Stop();toastTimer.Start();}
    async Task RefreshIndexedResults()
    {
        bool CanRefresh()=>!exiting&&IsVisible&&!compact&&!actionPanelOpen&&foregroundSearches==0&&!internalPageOpen&&!webVisible&&!previewOpen&&!queryBusy&&!semanticResultsVisible&&!searchTimer.IsEnabled&&(mode is "Todo" or "Archivos");
        if(exiting||!IsVisible||compact||actionPanelOpen||internalPageOpen||webVisible||previewOpen||queryBusy||semanticResultsVisible||mode is not ("Todo" or "Archivos")){backgroundResultsPending=false;return;}
        backgroundResultsPending=true;if(backgroundResultsRunning||!CanRefresh())return;
        backgroundResultsRunning=true;
        try{while(backgroundResultsPending&&CanRefresh()){backgroundResultsPending=false;await RefreshResults(background:true);}}
        finally{backgroundResultsRunning=false;}
    }
    Task IndexNow()=>backendActivities.RunAsync(IndexNowCore);
    async Task IndexNowCore()
    {
        // Filename/content maintenance is independent from model work and queries.
        if(indexingBusy||exiting||!await EnsureIndexReady())return;
        if(indexingBusy)return;
        indexingBusy=true;fileScanElapsed.Restart();Interlocked.Exchange(ref dirty,0);indexing=new();var token=indexing.Token;indexPhase="Comprobando cambios · índice guardado disponible";UpdateStatus();
        DateTime lastPublish=DateTime.MinValue;int publishedUpdates=-1,scanOmitted=0;
        RequestAutomaticSemantics();_ = RunAutomaticSemantics();
        try
        {
            var changeScan=await CaptureChangeReconciliationAsync();
            await store.IndexAsync(settings.Roots.ToArray(),new Progress<IndexProgress>(p=>
            {
                if(exiting)return;scanOmitted=p.Errors;
                fileProgressPercent=p.Total>0?Math.Min(p.Estimated||p.Completed<p.Total?99.9:100,100.0*p.Completed/p.Total):null;
                indexPhase=$"{p.Current} · "+(fileProgressPercent is double percent?$"{percent:F1}%{(p.Estimated?" estimado":"")} · ":"total en descubrimiento · ")+ $"{p.Scanned:N0} revisados · {p.Updated:N0} nuevos/cambios · {p.Errors} con error";
                if(p.Updated!=publishedUpdates||p.Current.StartsWith("Actualizando contenido",StringComparison.Ordinal)||p.Current=="Listo")
                {publishedUpdates=p.Updated;RequestAutomaticSemantics();_ = RunAutomaticSemantics();}
                UpdateStatus();
                if(p.Current=="Nombres disponibles"||(p.Updated>0&&DateTime.UtcNow-lastPublish>TimeSpan.FromSeconds(1)))
                {lastPublish=DateTime.UtcNow;_ = RefreshIndexedResults();}
            }),token);
            await CompleteChangeReconciliationAsync(changeScan);
            lastScan=DateTime.UtcNow;indexCount=store.Count();indexPhase=$"Comprobación 100% · {scanOmitted} con error · índice actualizado";fileProgressPercent=100;RequestAutomaticSemantics();
        }
        catch(OperationCanceledException){lastScan=DateTime.UtcNow;indexPhase="Actualización pausada · índice guardado disponible";Notify("Actualización pausada. Tus resultados ya guardados siguen disponibles.");}
        catch(Exception ex){indexPhase="No se pudo comprobar el índice";Notify("No se pudo actualizar: "+ex.Message);}
        finally{indexingBusy=false;fileScanElapsed.Stop();indexing.Dispose();indexing=null;UpdateStatus();}
        if(!exiting)await RefreshIndexedResults();
    }
    Task ApplyFileChanges()=>backendActivities.RunAsync(ApplyFileChangesCore);
    async Task ApplyFileChangesCore()
    {
        if(changeJournal is not null){await ApplyJournalChangesAsync();return;}
        if(!indexReady||applyingFileChanges||exiting||changedPaths.IsEmpty)return;
        applyingFileChanges=true;var paths=changedPaths.Keys.Take(512).ToArray();foreach(var path in paths)changedPaths.TryRemove(path,out _);
        try
        {
            await store.UpdatePathsAsync(paths,settings.Roots.ToArray());if(exiting)return;
            indexCount=store.Count();RequestAutomaticSemantics();await RefreshIndexedResults();UpdateStatus();
        }
        catch(Exception ex){if(!exiting){Interlocked.Exchange(ref dirty,1);indexPhase="Pendiente de comprobar cambios · "+ex.Message;}}
        finally{applyingFileChanges=false;}
    }
    void ResetWatchers()
    {
        foreach(var watcher in watchers)watcher.Dispose();watchers.Clear();changedPaths.Clear();
        foreach(var root in settings.Roots)QueueJournalGap(root,"watcher-reset");
        foreach(var root in settings.Roots.Where(Directory.Exists))
        {
            try
            {
                var watcher=new FileSystemWatcher(root){IncludeSubdirectories=true,InternalBufferSize=32*1024,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite|NotifyFilters.Size};
                void Changed(string? path=null)
                {
                    if(path is not null)QueueJournalChange(root,path);else QueueJournalGap(root,"watcher-overflow");
                    if(path is not null&&changeJournal is null)changedPaths[path]=0;
                    Dispatcher.BeginInvoke(new Action(()=>{changedAt=DateTime.UtcNow;Interlocked.Exchange(ref dirty,1);}));
                }
                watcher.Changed+=(_,e)=>Changed(e.FullPath);watcher.Created+=(_,e)=>Changed(e.FullPath);watcher.Deleted+=(_,e)=>Changed(e.FullPath);
                watcher.Renamed+=(_,e)=>{Changed(e.OldFullPath);Changed(e.FullPath);};watcher.Error+=(_,_)=>Changed();
                watcher.EnableRaisingEvents=true;watchers.Add(watcher);
            }
            catch(Exception ex){Notify("No se pudo vigilar la carpeta: "+ex.Message);}
        }
    }
    async Task ChooseFolders()
    {
        if(!await EnsureIndexReady())return;
        if(indexingBusy || semanticBusy || queryBusy){Notify("Pausa la indexación y espera a que termine antes de cambiar carpetas.");return;}
        var dialog=new FoldersWindow(settings.Roots,settings.ExcludedFolders){Owner=this};
        ShowInternalWindow(dialog,async accepted=>{if(accepted){paused=false;settings.Roots=dialog.Roots;settings.ExcludedFolders=dialog.Excluded;store.ConfigureAccess(settings.Roots,settings.ExcludedFolders);settings.Save();UpdateRoots();ResetWatchers();try{await ApplyExplicitRetention();}catch{Notify("Las exclusiones ya se aplican a la búsqueda; queda pendiente limpiar derivados de algún perfil.");}await IndexNow();}});await Task.CompletedTask;
    }
    void Remember(ResultItem item)
    {
        if(item.Hit.Kind=="Web")return; // Web queries are not added to the launcher history.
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
            if(item.Hit.Kind=="Archivo"&&(!await EnsureIndexReady()||!await Task.Run(()=>store.CanAccessPath(item.Hit.Path))))
            {Notify("Este archivo ya no está disponible o está fuera de las carpetas permitidas.");return;}
            if(item.Hit.Path.StartsWith("cmd:")&&item.Command is null){Notify("Este comando ya no está disponible.");return;}
            if(item.Hit.Kind=="Semántica"){await SemanticSearch(item.Hit.Path);return;}
            if(item.Command?.Confirm==true&&!IsVisible)ShowScout();
            if(item.Hit.Kind=="Web"){await Navigate(item.Hit.Path);return;}
            if(item.Command is { } command)
            {
                if(await ExecuteScoutCommand(command.Id))return;
                switch(command.Id)
                {
                    case "scout-exit":if(ConfirmDialog.Ask(this,"¿Salir de Scout?"))ExitScout();return;
                }
                var message=await SystemActions.Execute(command,this,previous);
                if(message is not null){Remember(item);if(command.Id.StartsWith("volume-")||command.Id=="mute"){foreach(var row in visibleResults.Where(r=>r.Command?.Id.StartsWith("volume-")==true||r.Command?.Id=="mute"))row.SetFeedback(message);}else if(command.Id.StartsWith("brightness-"))item.SetFeedback(message);else if(message.Length>0)Notify(message);else Hide();}
                return;
            }
            if(item.Hit.Kind=="Archivo"&&(Path.GetExtension(item.Hit.Path).Equals(".pdf",StringComparison.OrdinalIgnoreCase)||LocalHtmlDocument.Supports(item.Hit.Path))){await ShowPreview();Remember(item);return;}
            if(item.Hit.Kind!="App" || !runningApps.TryGetValue(ShortcutMetadata.Read(item.Hit.Path).Target,out var running) || !RunningApps.Activate(running))Launcher.Open(item.Hit.Path);Remember(item);Hide();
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
        void Add(string title,string group,string icon,Action run,string shortcut="")=>entries.Add(new(title,group,icon,run,shortcut));
        if(!settingsOnly && !compact && !internalPageOpen && !webVisible && Results.SelectedItem is ResultItem result)
        {
            Add(settings.Favorites.Any(f=>f.Target.Equals(result.Hit.Path,StringComparison.OrdinalIgnoreCase))?"Editar favorito…":"Fijar en favoritos…","Personalizar","PaintIcon",async()=>await PinSelected(result));
            if(result.Group=="Favoritos automáticos")Add("Ocultar sugerencia automática","Personalizar","CloseIcon",async()=>{settings.HiddenSuggestions.Add(result.Hit.Path);settings.Save();await RefreshResults();});
            if(settings.Favorites.Any(f=>f.Target.Equals(result.Hit.Path,StringComparison.OrdinalIgnoreCase)))Add("Quitar de favoritos","Personalizar","CloseIcon",async()=>{if(CommitFavorites(settings.Favorites.Where(f=>!f.Target.Equals(result.Hit.Path,StringComparison.OrdinalIgnoreCase)).ToList()))await RefreshResults();});
            if(result.Hit.Kind is "Archivo" or "App" or "Carpeta")Add("Vista previa","Resultado","SearchIcon",async()=>await ShowPreview(),"Ctrl Espacio");
            Add("Abrir / ejecutar","Resultado","ExternalIcon",async()=>await ExecuteSelected(),"↵");
            if(result.Hit.Kind is "App" or "Archivo" or "Carpeta")
            {
                Add("Mostrar ubicación","Resultado","FolderIcon",()=>{try{Launcher.Reveal(result.Hit.Path);}catch(Exception ex){Notify(ex.Message);}});
                Add("Ver información","Resultado","InfoIcon",()=>ShowResultDetails(result));
                Add("Copiar ruta","Resultado","CopyIcon",()=>{try{Clipboard.SetText(result.Hit.Path);Notify("Ruta copiada.");}catch(Exception ex){Notify(ex.Message);}});


            }
        }
        {
            Add("Gestionar favoritos…","General","PaintIcon",async()=>await ManageFavorites());
            Add("Progreso y diagnóstico…","General","InfoIcon",ShowDiagnostics);
            Add("Almacenamiento…","General","MemoryIcon",()=>ShowInternalPage("Almacenamiento",new StorageView()));
            Add("Preferencias · Apariencia y atajo…","General","SettingsIcon",Preferences);
            Add("Centrar ventana","General","CenterIcon",()=>{WindowState=WindowState.Normal;var area=CurrentWorkArea();Width=Math.Min(Width,area.Width);Height=Math.Min(Height,area.Height);Left=area.Left+(area.Width-Width)/2;Top=area.Top+(area.Height-Height)/2;});
            Add("Carpetas de proyectos…","Índice","FolderIcon",async()=>await ChooseFolders());
            Add("Indexación rápida NTFS…","Índice","FolderIcon",ShowNtfsSettings);
            if(!indexingBusy)Add("Actualizar índice","Índice","ReloadIcon",async()=>{paused=false;await IndexNow();});
            Add(paused ? "Reanudar indexación" : "Pausar indexación","Índice",paused ? "PlayIcon" : "PauseIcon",async()=>{if(paused){paused=false;await IndexNow();}else{paused=true;indexing?.Cancel();UpdateStatus();}});
            Add("Actualizar lista de apps","Índice","ReloadIcon",async()=>{await RefreshApps(true);Notify(appDiscoveryError.Length==0?"Lista de aplicaciones actualizada.":"No se pudo actualizar: "+appDiscoveryError);});
            if(settings.SemanticEnabled)
            {
                if(!semanticBusy)Add("Indexar por significado","Semántica","BrainIcon",async()=>await IndexSemantic());
                if(semanticBusy)Add(semanticPaused?"Reanudar semántica":"Pausar semántica","Semántica",semanticPaused?"PlayIcon":"PauseIcon",ToggleSemanticPause);
                if(semanticBusy)Add("Cancelar tarea semántica","Semántica","StopIcon",StopSemanticIndexing);
                if(!semanticBusy && !queryBusy && semanticWorker is not null)Add("Liberar modelo de memoria","Semántica","MemoryIcon",()=>{ReleaseWorker();Notify("Modelo liberado.");});
            }
            Add("Acerca de Scout","Aplicación","InfoIcon",ShowScoutInformation);
            Add("Salir de Scout","Aplicación","ExitIcon",ExitScout);
        }
        actionPanel=new ActionPanel(settingsOnly||compact ? SettingsButton : ActionsButton,settingsOnly ? "Scout · Opciones" : !compact&&Results.SelectedItem is ResultItem selected ? selected.Title : "Scout · Acciones",entries,settingsOnly);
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
        browser.CoreWebView2.NavigationStarting+=(_,e)=>{if(!Queries.IsWeb(e.Uri) && e.Uri!="about:blank"){e.Cancel=true;WebStatus.Text="Enlace externo bloqueado. Usa Mi navegador si necesitas abrir otra aplicación.";}};
        browser.CoreWebView2.NewWindowRequested+=(_,e)=>{e.Handled=true;if(Queries.IsWeb(e.Uri))browser.CoreWebView2.Navigate(e.Uri);};
        browser.CoreWebView2.NavigationCompleted+=(_,e)=>WebStatus.Text=e.IsSuccess ? "Google integrado · El acceso a tu cuenta requiere tu navegador habitual." : "No se pudo cargar la página: "+e.WebErrorStatus;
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
        catch(Exception ex){browserInitialization=null;browser?.Dispose();BrowserHost.Children.Clear();browser=null;WebStatus.Text="No se pudo iniciar WebView2: "+ex.Message;}
    }
    void Browser_Return(object sender,RoutedEventArgs e)=>ReturnToLauncher();
    void Browser_Back(object sender,RoutedEventArgs e){if(browser?.CanGoBack==true)browser.GoBack();}
    void Browser_Reload(object sender,RoutedEventArgs e){if(browser?.CoreWebView2 is not null)browser.Reload();}
    void Browser_External(object sender,RoutedEventArgs e)
    {try{if(Queries.IsWeb(Address.Text))Launcher.Open(Address.Text);}catch(Exception ex){WebStatus.Text=ex.Message;}}
    async void Address_KeyDown(object sender,KeyEventArgs e)
    {if(e.Key==Key.Enter){e.Handled=true;var text=Address.Text.Trim();await Navigate(Queries.IsWeb(text) ? text : Queries.Google(text));}}
}
