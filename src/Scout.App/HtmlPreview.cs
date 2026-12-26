using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Scout.Core;
using Scout.Glass;
namespace Scout;
internal sealed class HtmlPreview : UserControl,IDisposable
{
    internal static Func<string,Task<CoreWebView2Environment>>? EnvironmentProvider { get; set; }
    internal event Action? CloseRequested;
    internal readonly WebView2 Browser=new();
    readonly Grid browserSlot=new();
    HwndOverlayWindow? overlay;
    readonly TextBlock status=new(){FontSize=11,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,7,0,0)};
    readonly TextBox source=new(){IsReadOnly=true,FontFamily=new FontFamily("Consolas"),FontSize=12,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,Visibility=Visibility.Collapsed};
    readonly Button back=new(){Content=UiText.Get(UiStrings.BrowserBack),IsEnabled=false};
    readonly Button forward=new(){Content=UiText.Get(UiStrings.BrowserForward),IsEnabled=false};
    readonly Button sourceToggle=new(){Content=UiText.Get(UiStrings.ViewSource)};
    LocalHtmlDocument? document;bool disposed,showingSource,mutedBeforePause,paused;
    readonly CancellationTokenSource lifetime=new();
    void UpdateTheme()
    {
        if(disposed)return;Browser.DefaultBackgroundColor=ThemePalette.DrawingSurfaceColor;
        if(Browser.CoreWebView2 is {} core)core.Profile.PreferredColorScheme=ThemePalette.GlassIsDark?CoreWebView2PreferredColorScheme.Dark:CoreWebView2PreferredColorScheme.Light;
    }
    internal HtmlPreview()
    {
        ThemePalette.Changed+=UpdateTheme;UpdateTheme();
        var panel=new Grid();panel.RowDefinitions.Add(new(){Height=GridLength.Auto});panel.RowDefinitions.Add(new());panel.RowDefinitions.Add(new(){Height=GridLength.Auto});Content=panel;
        var tools=new WrapPanel{Margin=new Thickness(0,0,0,8)};panel.Children.Add(tools);
        tools.Children.Add(back);tools.Children.Add(forward);
        var home=new Button{Content=UiText.Get(UiStrings.Document)};var reload=new Button{Content=UiText.Get(UiStrings.BrowserReload)};
        tools.Children.Add(home);tools.Children.Add(reload);tools.Children.Add(sourceToggle);
        var body=new Grid();Grid.SetRow(body,1);panel.Children.Add(body);body.Children.Add(browserSlot);body.Children.Add(source);
        Grid.SetRow(status,2);panel.Children.Add(status);status.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        Loaded+=(_,_)=>AttachBrowserToHost();
        Unloaded+=(_,_)=>overlay?.DetachAndHide();
        back.Click+=(_,_)=>{if(Browser.CanGoBack)Browser.GoBack();};forward.Click+=(_,_)=>{if(Browser.CanGoForward)Browser.GoForward();};
        home.Click+=(_,_)=>{if(document is not null&&Browser.CoreWebView2 is not null){ShowPage();Browser.CoreWebView2.Navigate(document.Address.AbsoluteUri);}};
        reload.Click+=(_,_)=>{if(Browser.CoreWebView2 is not null)Browser.Reload();};
        sourceToggle.Click+=async(_,_)=>await ToggleSource();
        Browser.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;CloseRequested?.Invoke();}};
    }
    internal async Task LoadAsync(string path,string? profileDirectory=null)
    {
        if(disposed)return;
        document=LocalHtmlDocument.Open(path);status.Text=UiText.Get(UiStrings.LoadingHTMLDocument);
        string targetProfile=profileDirectory??System.IO.Path.Combine(ScoutSettings.DataDirectory,"WebProfile");
        CoreWebView2Environment environment;
        try
        {
            var environmentTask=EnvironmentProvider is { } provider
                ? provider(targetProfile)
                : CoreWebView2Environment.CreateAsync(null,targetProfile);
            environment=await environmentTask.WaitAsync(lifetime.Token);
        }
        catch(OperationCanceledException) when(disposed){return;}
        if(disposed)return;
        try{await Browser.EnsureCoreWebView2Async(environment).WaitAsync(lifetime.Token);}
        catch(OperationCanceledException) when(disposed){return;}
        if(disposed)return;
        UpdateTheme();
        var core=Browser.CoreWebView2;
        core.Settings.AreHostObjectsAllowed=false;core.Settings.IsWebMessageEnabled=false;
        core.Settings.AreDefaultScriptDialogsEnabled=false;core.Settings.AreDevToolsEnabled=false;
        core.Settings.IsStatusBarEnabled=false;
        core.SetVirtualHostNameToFolderMapping(document.Host,document.Folder,CoreWebView2HostResourceAccessKind.DenyCors);
        core.NavigationStarting+=(_,e)=>{if(!LocalHtmlDocument.IsWebAddress(e.Uri)&&e.Uri!="about:blank"){e.Cancel=true;status.Text=UiText.Get(UiStrings.LinkRequiresAnotherApplication);}};
        core.NewWindowRequested+=(_,e)=>{e.Handled=true;if(e.IsUserInitiated&&LocalHtmlDocument.IsWebAddress(e.Uri))core.Navigate(e.Uri);};
        core.LaunchingExternalUriScheme+=(_,e)=>e.Cancel=true;
        core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
        core.DownloadStarting+=(_,e)=>{e.Cancel=true;e.Handled=true;status.Text=UiText.Get(UiStrings.PreviewDoesNotSave);};
        core.HistoryChanged+=(_,_)=>{back.IsEnabled=Browser.CanGoBack;forward.IsEnabled=Browser.CanGoForward;};
        core.NavigationCompleted+=(_,e)=>{sourceToggle.IsEnabled=document.LocalPath(core.Source) is not null;status.Text=e.IsSuccess?"HTML · "+(document.LocalPath(core.Source)??core.Source):UiText.Get(UiStrings.CouldNotLoadPage)+e.WebErrorStatus;};
        core.ProcessFailed+=(_,_)=>status.Text=UiText.Get(UiStrings.ViewerStoppedReturnResults);
        core.Navigate(document.Address.AbsoluteUri);
    }
    void AttachBrowserToHost()
    {
        if(disposed||showingSource||paused)return;
        var owner=Window.GetWindow(this);
        if(owner is not null&&PerPixelAlpha.Owns(owner))
        {
            if(browserSlot.Children.Contains(Browser))browserSlot.Children.Remove(Browser);
            overlay??=new HwndOverlayWindow(owner);
            overlay.AttachTarget(browserSlot,Browser);
        }
        else if(!browserSlot.Children.Contains(Browser))
        {
            overlay?.DetachAndHide();
            browserSlot.Children.Add(Browser);
        }
    }
    void ShowPage(){showingSource=false;source.Visibility=Visibility.Collapsed;Browser.Visibility=Visibility.Visible;sourceToggle.Content=UiText.Get(UiStrings.ViewSource);AttachBrowserToHost();}
    async Task ToggleSource()
    {
        if(document is null||disposed)return;
        if(showingSource){ShowPage();return;}
        try
        {
            var path=document.LocalPath(Browser.CoreWebView2?.Source??document.Address.AbsoluteUri);if(path is null)return;
            var text=await Task.Run(()=>{using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);using var reader=new StreamReader(file);var chars=new char[60001];int count=reader.ReadBlock(chars,0,chars.Length);return new string(chars,0,Math.Min(count,60000))+(count>60000?UiText.Get(UiStrings.SourceViewLimited):"");});
            if(disposed)return;source.Text=text;showingSource=true;overlay?.DetachAndHide();Browser.Visibility=Visibility.Collapsed;source.Visibility=Visibility.Visible;sourceToggle.Content=UiText.Get(UiStrings.ViewPage);
        }
        catch(Exception ex){if(!disposed)status.Text=UiText.Get(UiStrings.CouldNotReadSource)+ex.Message;}
    }
    internal void Pause()
    {
        if(disposed||paused||Browser.CoreWebView2 is null)return;
        paused=true;mutedBeforePause=Browser.CoreWebView2.IsMuted;Browser.CoreWebView2.IsMuted=true;overlay?.DetachAndHide();Browser.Visibility=Visibility.Collapsed;
        _ = SuspendAsync(Browser.CoreWebView2);
    }
    async Task SuspendAsync(CoreWebView2 core){try{await core.TrySuspendAsync();if(!disposed&&!paused)core.Resume();}catch(System.Runtime.InteropServices.COMException){}catch(ObjectDisposedException){}catch(InvalidOperationException){}}
    internal void Resume(){if(!disposed&&Browser.CoreWebView2 is not null){Browser.CoreWebView2.Resume();if(paused)Browser.CoreWebView2.IsMuted=mutedBeforePause;paused=false;if(!showingSource){Browser.Visibility=Visibility.Visible;AttachBrowserToHost();}}}
    public void Dispose(){if(disposed)return;disposed=true;ThemePalette.Changed-=UpdateTheme;lifetime.Cancel();overlay?.Dispose();overlay=null;Browser.Dispose();lifetime.Dispose();}
}
