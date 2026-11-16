using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Scout.Core;
namespace Scout;
public partial class MainWindow : Window
{
    readonly ScoutSettings settings;
    readonly IndexStore store;
    readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    readonly List<FileSystemWatcher> watchers = [];
    readonly System.Windows.Forms.NotifyIcon tray;
    List<Hit> apps = [];
    CancellationTokenSource? indexing;
    string mode = "Todo";
    long searchRevision;
    bool exiting, indexingBusy, paused;
    bool hotkeyAvailable=true;
    int dirty;
    DateTime changedAt = DateTime.UtcNow, lastScan = DateTime.UtcNow;
    HwndSource? source;
    WebWindow? web;
    public MainWindow()
    {
        settings = ScoutSettings.Load();
        store = new IndexStore(Path.Combine(ScoutSettings.DataDirectory,"index.sqlite"));
        InitializeComponent();
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Abrir Scout", null, (_,_) => Dispatcher.Invoke(ShowScout));
        menu.Items.Add("Salir", null, (_,_) => Dispatcher.Invoke(ExitScout));
        tray = new System.Windows.Forms.NotifyIcon { Text = "Scout · Ctrl+Alt+Espacio", Icon = System.Drawing.SystemIcons.Application, Visible = true, ContextMenuStrip = menu };
        tray.DoubleClick += (_,_) => Dispatcher.Invoke(ShowScout);
        searchTimer.Tick += async (_,_) => { searchTimer.Stop(); await RefreshResults(); };
        updateTimer.Tick += async (_,_) =>
        {
            if (!paused && !indexingBusy && ((Volatile.Read(ref dirty) != 0 && DateTime.UtcNow-changedAt > TimeSpan.FromSeconds(3)) || DateTime.UtcNow-lastScan > TimeSpan.FromMinutes(5))) await IndexNow();
        };
        SourceInitialized += (_,_) =>
        {
            source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle); source.AddHook(Hook);
            hotkeyAvailable=Native.RegisterHotKey(source.Handle, 1, 0x4003, 0x20);
            if (!hotkeyAvailable) Status.Text = "El atajo Ctrl+Alt+Espacio está ocupado. Puedes usar el icono de bandeja.";
        };
        Loaded += async (_,_) => { UpdateRoots(); apps = await Task.Run(Launcher.Apps); ResetWatchers(); updateTimer.Start(); await RefreshResults(); if(settings.Roots.Count>0) await IndexNow(); QueryBox.Focus(); };
        Closing += ClosingWindow;
    }
    void ShowScout() { Show(); WindowState = WindowState.Normal; Activate(); QueryBox.Focus(); QueryBox.SelectAll(); }
    IntPtr Hook(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    { if(message==0x0312 && wParam.ToInt32()==1) { if(IsVisible && IsActive) Hide(); else ShowScout(); handled=true; } return IntPtr.Zero; }
    void ClosingWindow(object? sender,CancelEventArgs e) { if(!exiting) { e.Cancel=true; Hide(); } }
    void ExitScout()
    {
        exiting=true; indexing?.Cancel(); searchTimer.Stop(); updateTimer.Stop();
        foreach(var watcher in watchers) watcher.Dispose();
        if(source is not null) { Native.UnregisterHotKey(source.Handle,1); source.RemoveHook(Hook); }
        tray.Dispose(); web?.Close(); Application.Current.Shutdown();
    }
    void UpdateRoots()
    { RootFilter.Items.Clear(); RootFilter.Items.Add("Todas las carpetas"); foreach(var root in settings.Roots) RootFilter.Items.Add(root); RootFilter.SelectedIndex=0; }
    void Query_Changed(object sender,TextChangedEventArgs e) { if(searchTimer is null)return; searchRevision++; searchTimer.Stop(); searchTimer.Start(); }
    void Root_Changed(object sender,SelectionChangedEventArgs e) { if(!IsLoaded)return; searchRevision++; searchTimer.Stop(); searchTimer.Start(); }
    async void Mode_Click(object sender,RoutedEventArgs e) { mode=(string)((Button)sender).Tag; searchRevision++; await RefreshResults(); QueryBox.Focus(); }
    async Task RefreshResults()
    {
        var revision=++searchRevision; var query=QueryBox.Text.Trim();
        var selectedMode=mode; if(query.StartsWith("web:",StringComparison.OrdinalIgnoreCase)) { selectedMode="Internet"; query=query[4..].Trim(); }
        var hits=new List<Hit>();
        if(selectedMode=="Internet")
        { if(query.Length>0) hits.Add(new("Buscar en Google: "+query,Queries.Google(query),"Internet","Página real de Google dentro de Scout.","Web")); }
        else
        {
            bool Match(Hit h) => query.Length==0 || query.Split(' ',StringSplitOptions.RemoveEmptyEntries).All(w => h.Title.Contains(w,StringComparison.OrdinalIgnoreCase));
            if(selectedMode is "Todo" or "Apps") hits.AddRange(apps.Where(Match).Take(25));
            if(selectedMode is "Todo" or "Sistema") hits.AddRange(Launcher.Commands().Where(Match));
            if(selectedMode is "Todo" or "Archivos" && query.Length>0)
            {
                var root=RootFilter.SelectedIndex>0 ? RootFilter.SelectedItem as string : null;
                try { hits.AddRange(await Task.Run(()=>store.Search(query,root))); }
                catch(Exception ex) { Status.Text="Error de búsqueda: "+ex.Message; }
            }
            if(selectedMode=="Todo" && query.Length>0) hits.Add(new("Buscar en Google: "+query,Queries.Google(query),"Internet","Consultar internet","Web"));
        }
        if(revision!=searchRevision || exiting)return;
        var previous=Results.SelectedItem as Hit;
        Results.ItemsSource=hits; if(hits.Count>0) { var index=hits.FindIndex(h=>h.Path==previous?.Path && h.Kind==previous.Kind); Results.SelectedIndex=index>=0 ? index : 0; }
        if(!indexingBusy && !paused)Status.Text=$"{store.Count():N0} archivos · {hits.Count} resultados · {(hotkeyAvailable ? "Ctrl+Alt+Espacio" : "Atajo ocupado: usa la bandeja")}";
    }
    async void Index_Click(object sender,RoutedEventArgs e) { paused=false; await IndexNow(); }
    void Pause_Click(object sender,RoutedEventArgs e) { paused=true; indexing?.Cancel(); }
    async Task IndexNow()
    {
        if(indexingBusy || exiting)return;
        indexingBusy=true; Interlocked.Exchange(ref dirty,0); PauseButton.IsEnabled=true;
        indexing=new CancellationTokenSource(); var token=indexing.Token; var roots=settings.Roots.ToArray();
        try
        {
            await store.IndexAsync(roots,new Progress<IndexProgress>(p=> { if(!exiting) Status.Text=$"Índice: {p.Scanned:N0} revisados · {p.Updated:N0} actualizados · {p.Errors} omitidos/errores"; }),token);
            lastScan=DateTime.UtcNow;
        }
        catch(OperationCanceledException) { Status.Text="Indexación pausada. Pulsa Actualizar índice para continuar."; lastScan=DateTime.UtcNow; }
        catch(Exception ex) { Status.Text="No se pudo actualizar: "+ex.Message; }
        finally { indexingBusy=false; PauseButton.IsEnabled=false; indexing.Dispose(); indexing=null; }
        if(!exiting) await RefreshResults();
    }
    void ResetWatchers()
    {
        foreach(var watcher in watchers)watcher.Dispose(); watchers.Clear();
        foreach(var root in settings.Roots.Where(Directory.Exists))
        {
            try
            {
                var watcher=new FileSystemWatcher(root) { IncludeSubdirectories=true, NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.LastWrite|NotifyFilters.Size };
                void Changed() { Dispatcher.BeginInvoke(new Action(()=> { changedAt=DateTime.UtcNow; Interlocked.Exchange(ref dirty,1); })); }
                watcher.Changed+=(_,_)=>Changed(); watcher.Created+=(_,_)=>Changed(); watcher.Deleted+=(_,_)=>Changed(); watcher.Renamed+=(_,_)=>Changed(); watcher.Error+=(_,_)=>Changed();
                watcher.EnableRaisingEvents=true; watchers.Add(watcher);
            }
            catch(Exception ex) { Status.Text="No se pudo vigilar "+root+": "+ex.Message; }
        }
    }
    async void Folders_Click(object sender,RoutedEventArgs e)
    {
        if(indexingBusy) { MessageBox.Show(this,"Pausa la indexación y espera a que termine antes de cambiar carpetas.","Scout"); return; }
        var dialog=new FoldersWindow(settings.Roots) { Owner=this };
        if(dialog.ShowDialog()==true)
        { paused=false; settings.Roots=dialog.Roots; settings.Save(); UpdateRoots(); ResetWatchers(); await IndexNow(); }
    }
    async Task ExecuteSelected()
    {
        if(Results.SelectedItem is not Hit hit)return;
        try
        {
            if(hit.Kind=="Web")
            {
                if(web is null) { web=new WebWindow(); web.Closed+=(_,_)=>web=null; }
                web.Show(); web.Activate(); await web.Navigate(hit.Path); return;
            }
            if(hit.Path is "shutdown" or "restart")
            {
                var restart=hit.Path=="restart";
                if(MessageBox.Show(this,restart ? "¿Reiniciar el equipo ahora? Guarda tu trabajo antes de continuar." : "¿Apagar el equipo ahora? Guarda tu trabajo antes de continuar.","Scout",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes) Launcher.Power(restart);
            }
            else if(hit.Path=="lock") { if(!Native.LockWorkStation()) throw new InvalidOperationException("Windows no pudo bloquear la sesión."); }
            else Launcher.Open(hit.Path);
        }
        catch(Exception ex) { MessageBox.Show(this,ex.Message,"Scout"); }
    }
    async void Open_Click(object sender,RoutedEventArgs e) => await ExecuteSelected();
    async void Results_Open(object sender,MouseButtonEventArgs e) => await ExecuteSelected();
    void Reveal_Click(object sender,RoutedEventArgs e)
    { if(Results.SelectedItem is Hit h && h.Kind is "Archivo" or "App" or "Carpeta")try { Launcher.Reveal(h.Path); }catch(Exception ex){ MessageBox.Show(this,ex.Message,"Scout"); } }
    async void Window_KeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape) { Hide(); e.Handled=true; }
        else if(e.Key==Key.Enter) { e.Handled=true; searchTimer.Stop(); await RefreshResults(); await ExecuteSelected(); }
        else if((e.Key is Key.Down or Key.Up) && (QueryBox.IsKeyboardFocusWithin || Results.IsKeyboardFocusWithin))
        { var delta=e.Key==Key.Down ? 1 : -1; if(Results.Items.Count>0){ Results.SelectedIndex=Math.Clamp(Results.SelectedIndex+delta,0,Results.Items.Count-1); Results.ScrollIntoView(Results.SelectedItem); } e.Handled=true; }
    }
}
