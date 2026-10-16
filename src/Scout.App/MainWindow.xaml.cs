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
    double? searchFirstMs,searchCompleteMs;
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
    bool exiting,indexingBusy,paused,hotkeyAvailable=true,webVisible;
    int dirty,indexCount;
    DateTime changedAt=DateTime.UtcNow,lastScan=DateTime.UtcNow;
    HwndSource? source;
    WindowTarget previous;
    WebView2? browser;
    Task? browserInitialization;
    SmoothScroll? scroller;
    public MainWindow()
    {
        previous=Native.Capture();
        settings=ScoutSettings.Load();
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
            if(!paused && !indexingBusy && ((Volatile.Read(ref dirty)!=0 && DateTime.UtcNow-changedAt>TimeSpan.FromSeconds(1)) || DateTime.UtcNow-lastScan>TimeSpan.FromMinutes(5)))await IndexNow();
        };
        SourceInitialized+=(_,_)=>
        {
            source=HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);source.AddHook(Hook);ApplyAppearance();ApplyBackdrop();
            hotkeyAvailable=Native.RegisterHotKey(source.Handle,1,0x4000|settings.HotkeyModifiers,settings.HotkeyKey);RegisterFavoriteKeys(settings.Favorites);ApplyWindowsKey();UpdateStatus();
        };
        Loaded+=async(_,_)=>
        {
            var viewer=SmoothScroll.Find<ScrollViewer>(Results);if(viewer is not null)scroller=new SmoothScroll(viewer){Enabled=settings.SmoothScrolling};
            RestoreWindow();_ = Dispatcher.BeginInvoke(new Action(ApplyBackdrop),DispatcherPriority.ApplicationIdle);ModeChoice.SelectedIndex=0;UpdateRoots();UpdateLauncherLayout();QueryBox.Focus();
            if(Environment.GetCommandLineArgs().Contains("--background"))Hide();
            await InitializeAfterFirstFrame();
        };
        Activated+=(_,_)=>QueueBackdropRefresh();
        Deactivated+=(_,_)=>QueueBackdropRefresh();
        IsEnabledChanged+=(_,_)=>QueueBackdropRefresh();
        IsVisibleChanged+=(_,_)=>{if(IsVisible)QueueBackdropRefresh();if(!IsVisible){actionPanel?.Close();if(previewOpen)ClosePreview();}};
        Closing+=(_,e)=>{if(!exiting){e.Cancel=true;SaveBounds();Hide();}};
    }
    void ShowScout()
    {
        var target=Native.Capture();if(Native.ValidExternal(target))previous=target;
        Show();WindowState=WindowState.Normal;MoveToPreferredMonitor();ClampWindow();ApplyBackdrop();Activate();ScoutMotion.Reveal(Surface);BrandMascot.Greet();_ = RefreshApps(true);
        if(internalPageOpen){InternalPageHost.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));return;}
        if(webVisible)ReturnToLauncher();if(previewOpen)ClosePreview();showSuggestions=false;UpdateLauncherLayout();QueryBox.Focus();QueryBox.SelectAll();
    }
    IntPtr Hook(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {var frame=FrameMessage(message,wParam,lParam,ref handled);if(handled)return frame;if(message is 0x001A or 0x031A or 0x031E){Dispatcher.BeginInvoke(new Action(ApplyBackdrop),DispatcherPriority.ApplicationIdle);}if(message==0x0312&&favoriteKeys.TryGetValue(wParam.ToInt32(),out var favorite)){_ = ExecuteFavorite(favorite);handled=true;return IntPtr.Zero;}if(message==0x0312 && wParam.ToInt32()==1){if(IsVisible && IsActive)Hide();else ShowScout();handled=true;}return IntPtr.Zero;}
    void ExitScout()
    {
        SaveBounds();StopAppDiscovery();windowsKey?.Dispose();preview?.Dispose();preview=null;exiting=true;queryCancellation?.Cancel();semanticCancellation?.Cancel();semanticWorker?.Dispose();runningTimer.Stop();indexing?.Cancel();searchTimer.Stop();updateTimer.Stop();fileChangesTimer.Stop();searchCancellation?.Cancel();toastTimer.Stop();
        foreach(var watcher in watchers)watcher.Dispose();
        if(source is not null){foreach(var id in favoriteKeys.Keys)Native.UnregisterHotKey(source.Handle,id);Native.UnregisterHotKey(source.Handle,1);source.RemoveHook(Hook);}
        trayMenu?.Dismiss();scroller?.Dispose();shellSmall?.Dispose();shellLarge?.Dispose();tray.Dispose();trayIcon.Dispose();browser?.Dispose();Application.Current.Shutdown();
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
        var dialog=new PreferencesWindow(settings,section){Owner=this};
        dialog.CaptureStarted=()=>SetHotkeyCapture(true);
        dialog.CaptureEnded=()=>SetHotkeyCapture(false);
        ShowInternalWindow(dialog,accepted=>
        {
        SetHotkeyCapture(false);
        if(!accepted)return;
        if(dialog.Modifiers!=settings.HotkeyModifiers || dialog.VirtualKey!=settings.HotkeyKey)
        {
            if(source is null)return;
            Native.UnregisterHotKey(source.Handle,1);
            if(!Native.RegisterHotKey(source.Handle,1,0x4000|dialog.Modifiers,dialog.VirtualKey))
            {
                hotkeyAvailable=Native.RegisterHotKey(source.Handle,1,0x4000|settings.HotkeyModifiers,settings.HotkeyKey);
                Notify("Windows no permite registrar esa combinación. Se conserva el atajo anterior.");UpdateStatus();return;
            }
            hotkeyAvailable=true;settings.HotkeyModifiers=dialog.Modifiers;settings.HotkeyKey=dialog.VirtualKey;
        }
        else hotkeyAvailable=Native.RegisterHotKey(source.Handle,1,0x4000|settings.HotkeyModifiers,settings.HotkeyKey);
        settings.Typeface=dialog.Typeface;settings.SmoothScrolling=dialog.Smooth;
        bool performanceChanged=settings.SemanticMode!=dialog.SemanticMode;
        settings.UseWindowsKey=dialog.UseWindowsKey;settings.StartWithWindows=dialog.Startup;settings.SemanticMode=dialog.SemanticMode;settings.MonitorMode=dialog.MonitorMode;ApplyWindowsKey();
        try{ApplyStartup();}catch(Exception ex){Notify("No se pudo configurar el inicio automático: "+ex.Message);}
        if((settings.SemanticDevice!=dialog.Device||performanceChanged)&& (semanticBusy||queryBusy)){Notify("El dispositivo y el modo se aplicarán al terminar la tarea y volver a cargar el modelo.");}
        else if(settings.SemanticDevice!=dialog.Device||performanceChanged){semanticWorker?.Dispose();semanticWorker=null;}
        settings.SemanticScope=dialog.Scope;settings.SemanticDevice=dialog.Device;settings.AutomaticFavorites=dialog.AutoFavorites;settings.CompactLauncher=dialog.Compact;settings.BackdropTint=dialog.Tint;settings.UseBackdrop=dialog.Backdrop;settings.IconPack=dialog.IconPack;settings.BrandShape=dialog.BrandShape;settings.BrandColor=dialog.BrandColor;settings.SemanticEnabled=dialog.Semantic;
        if(!settings.SemanticEnabled){semanticCancellation?.Cancel();queryCancellation?.Cancel();if(!semanticBusy&&!queryBusy){semanticWorker?.Dispose();semanticWorker=null;}}
        ApplyAppearance();ApplyBackdrop();UpdateLauncherLayout();
        if(scroller is not null){scroller.Stop();scroller.Enabled=dialog.Smooth;}
        try{settings.Save();}catch(Exception ex){Notify("No se pudo guardar la configuración: "+ex.Message);}
        ApplyTypeface();UpdateStatus();
        });
    }
    void Hide_Click(object sender,RoutedEventArgs e)=>Hide();
    void UpdateRoots()
    {RootFilter.Items.Clear();RootFilter.Items.Add("Todas las carpetas");foreach(var root in settings.Roots)RootFilter.Items.Add(root);RootFilter.SelectedIndex=0;}
    void Query_Changed(object sender,TextChangedEventArgs e)
    {if(Placeholder is null||internalPageOpen)return;BrandMascot.Typing(QueryBox.Text.Length>0);Placeholder.Visibility=QueryBox.Text.Length==0 ? Visibility.Visible : Visibility.Collapsed;showSuggestions=false;UpdateLauncherLayout();ScheduleSearch();}
    void ScheduleSearch(){if(internalPageOpen)return;searchInputTimestamp=System.Diagnostics.Stopwatch.GetTimestamp();searchRevision++;searchCancellation?.Cancel();searchTimer.Stop();searchTimer.Start();}
    void Root_Changed(object sender,SelectionChangedEventArgs e){if(IsLoaded)ScheduleSearch();}
    async void Mode_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(ModeChoice.SelectedItem is not ComboBoxItem item || Results is null)return;
        mode=item.Content.ToString()??"Todo";if(previewOpen)ClosePreview();
        FilterBar.Visibility=mode is "Archivos" or "Semántica" ? Visibility.Visible : Visibility.Collapsed;
        if(webVisible)ReturnToLauncher();UpdateLauncherLayout();searchRevision++;await RefreshResults();QueryBox.Focus();
    }
    async Task RefreshResults(bool background=false)
    {
        if(internalPageOpen)return;
        if(!background)foregroundSearches++;
        try
        {
        semanticResultsVisible=false;
        searchCancellation?.Cancel();searchCancellation?.Dispose();searchCancellation=new();var token=searchCancellation.Token;
        var requested=System.Threading.Interlocked.Exchange(ref searchInputTimestamp,0L);
        var debounceMs=requested>0?System.Diagnostics.Stopwatch.GetElapsedTime(requested).TotalMilliseconds:0;
        searchTimingScope=requested>0?"Desde solicitud UI, incluye debounce":"Consulta interna, sin debounce";
        var watch=System.Diagnostics.Stopwatch.StartNew();searchFirstMs=searchCompleteMs=null;
        var revision=++searchRevision;var query=QueryBox.Text.Trim();var selectedMode=mode;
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
                var commands=CommandCatalog.All.Where(c=>ScoutActions.Available(c.Id,semanticBusy,semanticPaused)).Select(ScoutCommandState).Where(c=>!settingsQuery||c.Id.StartsWith("win:")||c.Id=="settings"||c.Category=="Scout").Where(c=>!new[]{"settings-sound","settings-display","settings-wifi","settings-bluetooth","settings-power","settings-apps"}.Contains(c.Id)).Select(c=>(Command:c,Score:ScoutActions.Score(c,query,Uses("cmd:"+c.Id))))
                    .Where(x=>x.Score!=int.MinValue).OrderByDescending(x=>x.Score).ThenBy(x=>x.Command.Title);
                IEnumerable<CommandSpec> selected=commands.Select(x=>x.Command);
                if(selectedMode=="Todo" && query.Length==0)
                    selected=new[]{"scout-status","scout-favorites","scout-preferences","desktop","play-pause"}.Select(id=>CommandCatalog.All.Single(c=>c.Id==id));
                else if(selectedMode=="Todo")selected=selected.Take(12);
                hits.AddRange(selected.Select(c=>new ResultItem(new(c.Title,"cmd:"+c.Id,c.Category,c.Detail,"Sistema"),c.Category=="Scout"?"Scout":selectedMode=="Sistema" ? c.Category : "Comandos",c)));
            }
            if((selectedMode is "Todo" or "Archivos") && query.Length>0)
            {
                var root=RootFilter.SelectedIndex>0 ? RootFilter.SelectedItem as string : null;
                try
                {
                    // Apps and commands are usable before a disk/content query completes.
                    if(!background){PublishResults(hits,selectedMode,query);searchFirstMs=debounceMs+watch.Elapsed.TotalMilliseconds;}
                    if(!await EnsureIndexReady())return;
                    if(revision!=searchRevision||token.IsCancellationRequested)return;
                    var names=await Task.Run(()=>store.SearchNames(query,root,token),token);
                    if(revision!=searchRevision||token.IsCancellationRequested)return;
                    hits.AddRange(names.Take(selectedMode=="Todo"?16:80).Select(h=>new ResultItem(h with{Project=h.Project+" · "+Path.GetFileName(Path.GetDirectoryName(h.Path))},FileResultRules.NameGroup(h,query))));
                    if(!background&&names.Count>0){PublishResults(hits,selectedMode,query);searchFirstMs??=debounceMs+watch.Elapsed.TotalMilliseconds;}
                    List<Hit> files;
                    await fileSearchGate.WaitAsync(token);
                    try{files=await Task.Run(()=>store.Search(query,root,token),token);}
                    finally{fileSearchGate.Release();}
                    if(revision!=searchRevision||token.IsCancellationRequested)return;
                    // Keep name matches first, enrich them with content evidence when available.
                    for(int i=0;i<hits.Count;i++)if(hits[i].Hit.Kind=="Archivo")
                    {
                        var match=files.FirstOrDefault(h=>h.Path.Equals(hits[i].Hit.Path,StringComparison.OrdinalIgnoreCase));
                        if(match is not null)hits[i]=new ResultItem(match with{Project=hits[i].Hit.Project},hits[i].Group);
                    }
                    hits.AddRange(FileResultRules.OrderContent(files.Where(h=>!names.Any(n=>n.Path.Equals(h.Path,StringComparison.OrdinalIgnoreCase)))).Take(selectedMode=="Todo"?Math.Max(0,16-names.Count):80).Select(h=>new ResultItem(h with{Project=h.Project+" · "+Path.GetFileName(Path.GetDirectoryName(h.Path))},FileResultRules.ContentGroup(h))));
                }
                catch(OperationCanceledException){return;}
                catch(Exception ex){if(token.IsCancellationRequested)return;Notify("Error de búsqueda: "+ex.Message);}
            }
            if(selectedMode=="Todo" && query.Length>0)hits.Add(new(new("Buscar «"+query+"» en Google",Queries.Google(query),"Internet","","Web"),"Internet"));
        }
        if(revision!=searchRevision || exiting||token.IsCancellationRequested)return;
        PublishResults(hits,selectedMode,query);
        searchCompleteMs=debounceMs+watch.Elapsed.TotalMilliseconds;searchFirstMs??=searchCompleteMs;
        }
        finally
        {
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
        var prior=!queryChanged ? previousSelection as ResultItem : null;lastQueryKey=queryKey;
        if(queryChanged){scroller?.Stop();SmoothScroll.Find<ScrollViewer>(Results)?.ScrollToTop();}
        bool question=Queries.IsQuestion(query)&&ScoutActions.Intent(query) is null;
        var groupOrder=new ResultGroupComparer(question);
        hits=hits.OrderBy(h=>h.Group,System.Collections.Generic.Comparer<string>.Create((a,b)=>groupOrder.Compare(a,b))).DistinctBy(h=>h.Hit.Path,StringComparer.OrdinalIgnoreCase).ToList();
        if(selectedMode=="Todo"&&query.Length>0)
        {
            // A web action is available on the first UI publish, before disk work.
            // Questions put it first; ordinary launcher searches keep local hits first.
            var url=Queries.Google(query);hits.RemoveAll(h=>h.Hit.Kind=="Web"&&h.Hit.Path==url);
            var web=new ResultItem(new("Buscar «"+query+"» en Google",url,"Internet","","Web"),"Internet");
            if(question)hits.Insert(0,web);else hits.Add(web);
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
    void Result_Changed(object sender,SelectionChangedEventArgs e){if(!reconcilingResults)UpdateResultSelection();}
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
    {Toast.Text=message;ToastHost.Visibility=Visibility.Visible;UpdateLauncherLayout();toastTimer.Stop();toastTimer.Start();}
    async Task RefreshIndexedResults()
    {
        bool CanRefresh()=>!exiting&&IsVisible&&!compact&&!actionPanelOpen&&foregroundSearches==0&&!internalPageOpen&&!webVisible&&!previewOpen&&!queryBusy&&!semanticResultsVisible&&!searchTimer.IsEnabled&&(mode is "Todo" or "Archivos");
        if(exiting||!IsVisible||compact||actionPanelOpen||internalPageOpen||webVisible||previewOpen||queryBusy||semanticResultsVisible||mode is not ("Todo" or "Archivos")){backgroundResultsPending=false;return;}
        backgroundResultsPending=true;if(backgroundResultsRunning||!CanRefresh())return;
        backgroundResultsRunning=true;
        try{while(backgroundResultsPending&&CanRefresh()){backgroundResultsPending=false;await RefreshResults(background:true);}}
        finally{backgroundResultsRunning=false;}
    }
    async Task IndexNow()
    {
        // Filename/content maintenance is independent from model work and queries.
        if(indexingBusy||exiting||!await EnsureIndexReady())return;
        if(indexingBusy)return;
        indexingBusy=true;Interlocked.Exchange(ref dirty,0);indexing=new();var token=indexing.Token;indexPhase="Comprobando cambios · índice guardado disponible";UpdateStatus();
        DateTime lastPublish=DateTime.MinValue;
        try
        {
            await store.IndexAsync(settings.Roots.ToArray(),new Progress<IndexProgress>(p=>
            {
                if(exiting)return;indexPhase=$"{p.Current} · {p.Scanned:N0} revisados · {p.Updated:N0} nuevos/cambios · {p.Errors} omitidos";UpdateStatus();
                if(p.Current=="Nombres disponibles"||(p.Updated>0&&DateTime.UtcNow-lastPublish>TimeSpan.FromSeconds(1)))
                {lastPublish=DateTime.UtcNow;_ = RefreshIndexedResults();}
            }),token);
            lastScan=DateTime.UtcNow;indexCount=store.Count();indexPhase="Índice actualizado · solo se procesaron cambios";
        }
        catch(OperationCanceledException){lastScan=DateTime.UtcNow;indexPhase="Actualización pausada · índice guardado disponible";Notify("Actualización pausada. Tus resultados ya guardados siguen disponibles.");}
        catch(Exception ex){indexPhase="No se pudo comprobar el índice";Notify("No se pudo actualizar: "+ex.Message);}
        finally{indexingBusy=false;indexing.Dispose();indexing=null;UpdateStatus();}
        if(!exiting)await RefreshIndexedResults();
    }
    async Task ApplyFileChanges()
    {
        if(!indexReady||applyingFileChanges||exiting||changedPaths.IsEmpty)return;
        applyingFileChanges=true;var paths=changedPaths.Keys.Take(512).ToArray();foreach(var path in paths)changedPaths.TryRemove(path,out _);
        try
        {
            await store.UpdatePathsAsync(paths,settings.Roots.ToArray());if(exiting)return;
            indexCount=store.Count();await RefreshIndexedResults();UpdateStatus();
        }
        catch(Exception ex){if(!exiting){Interlocked.Exchange(ref dirty,1);indexPhase="Pendiente de comprobar cambios · "+ex.Message;}}
        finally{applyingFileChanges=false;}
    }
    void ResetWatchers()
    {
        foreach(var watcher in watchers)watcher.Dispose();watchers.Clear();changedPaths.Clear();
        foreach(var root in settings.Roots.Where(Directory.Exists))
        {
            try
            {
                var watcher=new FileSystemWatcher(root){IncludeSubdirectories=true,InternalBufferSize=32*1024,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite|NotifyFilters.Size};
                void Changed(string? path=null)
                {
                    if(path is not null)changedPaths[path]=0;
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
        ShowInternalWindow(dialog,async accepted=>{if(accepted){paused=false;settings.Roots=dialog.Roots;settings.ExcludedFolders=dialog.Excluded;store.ExcludedFolders=settings.ExcludedFolders;settings.Save();UpdateRoots();ResetWatchers();await IndexNow();}});await Task.CompletedTask;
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
            if(item.Hit.Path.StartsWith("cmd:")&&item.Command is null){Notify("Este comando ya no está disponible.");return;}
            if(item.Hit.Kind=="Semántica"){await SemanticSearch(item.Hit.Path);return;}
            if(item.Command?.Confirm==true&&!IsVisible)ShowScout();
            if(item.Hit.Kind=="Web"){await Navigate(item.Hit.Path);return;}
            if(item.Command is { } command)
            {
                if(await ExecuteScoutCommand(command.Id))return;
                switch(command.Id)
                {
                    case "scout-folders":await ChooseFolders();return;
                    case "scout-index":paused=false;await IndexNow();return;
                    case "scout-pause":paused=true;indexing?.Cancel();UpdateStatus();return;
                    case "scout-exit":if(ConfirmDialog.Ask(this,"¿Salir de Scout?"))ExitScout();return;
                }
                var message=await SystemActions.Execute(command,this,previous);
                if(message is not null){Remember(item);Notify(message);}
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
            if(!indexingBusy)Add("Actualizar índice","Índice","ReloadIcon",async()=>{paused=false;await IndexNow();});
            Add(paused ? "Reanudar indexación" : "Pausar indexación","Índice",paused ? "PlayIcon" : "PauseIcon",async()=>{if(paused){paused=false;await IndexNow();}else{paused=true;indexing?.Cancel();UpdateStatus();}});
            Add("Actualizar lista de apps","Índice","ReloadIcon",async()=>{await RefreshApps(true);Notify(appDiscoveryError.Length==0?"Lista de aplicaciones actualizada.":"No se pudo actualizar: "+appDiscoveryError);});
            if(settings.SemanticEnabled)
            {
                if(!semanticBusy)Add("Indexar por significado","Semántica","BrainIcon",async()=>await IndexSemantic());
                if(semanticBusy)Add(semanticPaused?"Reanudar semántica":"Pausar semántica","Semántica",semanticPaused?"PlayIcon":"PauseIcon",ToggleSemanticPause);
                if(semanticBusy)Add("Cancelar tarea semántica","Semántica","StopIcon",()=>semanticCancellation?.Cancel());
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
