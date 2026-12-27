using System;
using System.Text.Json;
using System.Collections.Generic;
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
    // The shared browser registers itself here. It goes online, so saved pages have one of their own.
    internal static Func<string,Task<CoreWebView2Environment>>? EnvironmentProvider { get; set; }
    static readonly Dictionary<string,Task<CoreWebView2Environment>> offline=new(StringComparer.OrdinalIgnoreCase);
    /// <summary>A browser where no name or address leads anywhere, so nothing in a page can go out: pictures, scripts, workers or frames.
    /// The files of the page do not need the network. The arguments of a browser belong to its folder, so it is not the one of the web.</summary>
    static Task<CoreWebView2Environment> Offline(string folder)
    {
        if(offline.TryGetValue(folder,out var made)&&!made.IsFaulted&&!made.IsCanceled)return made;
        return offline[folder]=CoreWebView2Environment.CreateAsync(null,folder,new CoreWebView2EnvironmentOptions("--host-resolver-rules=\"MAP * ~NOTFOUND\" --no-proxy-server"));
    }
    internal event Action? CloseRequested;
    /// <summary>Another page is on screen.</summary>
    internal event Action? PageShown;
    /// <summary>There is another way back or forward.</summary>
    internal event Action? HistoryChanged;
    /// <summary>A key pressed inside the page, which is a window of its own.</summary>
    internal event KeyEventHandler? PageKeyDown;
    internal readonly WebView2 Browser=new();
    readonly Grid browserSlot=new();
    HwndOverlayWindow? overlay;
    readonly TextBlock status=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,7,0,0),Visibility=Visibility.Collapsed};
    LocalHtmlDocument? document;bool disposed,hidden,mutedBeforePause,paused;
    readonly CancellationTokenSource lifetime=new();
    void UpdateTheme()
    {
        if(disposed)return;
        // A page that names no background counts on white paper: over a dark one its dark letters are lost.
        Browser.DefaultBackgroundColor=System.Drawing.Color.White;
        if(Browser.CoreWebView2 is {} core)core.Profile.PreferredColorScheme=ThemePalette.GlassIsDark?CoreWebView2PreferredColorScheme.Dark:CoreWebView2PreferredColorScheme.Light;
    }
    internal HtmlPreview()
    {
        ThemePalette.Changed+=UpdateTheme;UpdateTheme();
        var panel=new Grid();panel.RowDefinitions.Add(new());panel.RowDefinitions.Add(new(){Height=GridLength.Auto});Content=panel;
        panel.Children.Add(browserSlot);
        Grid.SetRow(status,1);panel.Children.Add(status);status.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        Loaded+=(_,_)=>AttachBrowserToHost();
        Unloaded+=(_,_)=>overlay?.DetachAndHide();
        Browser.PreviewKeyDown+=(sender,e)=>{PageKeyDown?.Invoke(sender,e);if(!e.Handled&&e.Key==Key.Escape){e.Handled=true;CloseRequested?.Invoke();}};
    }
    internal async Task LoadAsync(string path,string? profileDirectory=null)
    {
        if(disposed)return;
        document=LocalHtmlDocument.Open(path);Tell(UiText.Get(UiStrings.LoadingHTMLDocument));
        string targetProfile=profileDirectory??System.IO.Path.Combine(ScoutSettings.DataDirectory,"PageProfile");
        CoreWebView2Environment environment;
        try
        {
            environment=await Offline(System.IO.Path.GetFullPath(targetProfile)).WaitAsync(lifetime.Token);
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
        core.NavigationStarting+=(_,e)=>
        {
            bool web=LocalHtmlDocument.IsWebAddress(e.Uri);
            if(e.Uri=="about:blank"||web&&string.Equals(new Uri(e.Uri).Host,document.Host,StringComparison.OrdinalIgnoreCase))return;
            e.Cancel=true;Tell(UiText.Get(web?UiStrings.PreviewPageOffline:UiStrings.LinkRequiresAnotherApplication));
        };
        core.NewWindowRequested+=(_,e)=>{e.Handled=true;if(e.IsUserInitiated&&LocalHtmlDocument.IsWebAddress(e.Uri))core.Navigate(e.Uri);};
        core.LaunchingExternalUriScheme+=(_,e)=>e.Cancel=true;
        core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
        core.DownloadStarting+=(_,e)=>{e.Cancel=true;e.Handled=true;Tell(UiText.Get(UiStrings.PreviewDoesNotSave));};
        core.HistoryChanged+=(_,_)=>HistoryChanged?.Invoke();
        // A link that was stopped leaves the same page on screen, with the reason under it.
        core.NavigationCompleted+=(_,e)=>{if(e.WebErrorStatus==CoreWebView2WebErrorStatus.OperationCanceled)return;Tell(e.IsSuccess?"":UiText.Get(UiStrings.CouldNotLoadPage)+e.WebErrorStatus);PageShown?.Invoke();};
        core.ProcessFailed+=(_,_)=>Tell(UiText.Get(UiStrings.ViewerStoppedReturnResults));
        core.Navigate(document.Address.AbsoluteUri);
    }
    void AttachBrowserToHost()
    {
        if(disposed||hidden||paused)return;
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
    /// <summary>Where the page being read is on the disk, or null when it is not one of this document.</summary>
    internal string? SourcePath=>document?.LocalPath(Browser.CoreWebView2?.Source??document.Address.AbsoluteUri);
    internal bool CanGoBack=>!disposed&&Browser.CanGoBack;
    internal bool CanGoForward=>!disposed&&Browser.CanGoForward;
    internal void GoBack(){if(CanGoBack)Browser.GoBack();}
    internal void GoForward(){if(CanGoForward)Browser.GoForward();}
    internal void Reload(){if(!disposed&&Browser.CoreWebView2 is not null)Browser.Reload();}
    internal void GoHome(){if(!disposed&&document is not null&&Browser.CoreWebView2 is {} core&&core.Source!=document.Address.AbsoluteUri)core.Navigate(document.Address.AbsoluteUri);}
    /// <summary>The page goes away while its code is read, and comes back where it was.</summary>
    internal void ShowPage(bool shown)
    {
        if(disposed)return;hidden=!shown;
        if(paused)return;
        if(shown){Browser.Visibility=Visibility.Visible;AttachBrowserToHost();}
        else{overlay?.DetachAndHide();Browser.Visibility=Visibility.Collapsed;}
    }
    internal Task<HtmlMatches> FindAsync(IReadOnlyList<string> terms,bool go)=>AskPage(HtmlFind.Search(terms,go));
    internal Task<HtmlMatches> StepAsync(int by)=>AskPage(HtmlFind.Step(by));
    internal Task<HtmlMatches> GoAsync(int at,int from,int to)=>AskPage(HtmlFind.Go(at,from,to));
    /// <summary>The text of the page as the search read it, or empty.</summary>
    internal async Task<string> TextAsync()
    {
        if(disposed||paused||Browser.CoreWebView2 is not {} core)return "";
        try{return JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(HtmlFind.Read).WaitAsync(lifetime.Token))??"";}
        catch(Exception error) when(error is OperationCanceledException or System.Runtime.InteropServices.COMException or ObjectDisposedException or InvalidOperationException or JsonException){return "";}
    }
    async Task<HtmlMatches> AskPage(string script)
    {
        if(disposed||paused||Browser.CoreWebView2 is not {} core)return HtmlMatches.None;
        try{return HtmlMatches.Read(await core.ExecuteScriptAsync(script).WaitAsync(lifetime.Token));}
        // The page can close, or its process stop, while it answers.
        catch(Exception error) when(error is OperationCanceledException or System.Runtime.InteropServices.COMException or ObjectDisposedException or InvalidOperationException){return HtmlMatches.None;}
    }
    void Tell(string message){status.Text=message;status.Visibility=message.Length>0?Visibility.Visible:Visibility.Collapsed;}
    internal void Pause()
    {
        if(disposed||paused||Browser.CoreWebView2 is null)return;
        paused=true;mutedBeforePause=Browser.CoreWebView2.IsMuted;Browser.CoreWebView2.IsMuted=true;overlay?.DetachAndHide();Browser.Visibility=Visibility.Collapsed;
        _ = SuspendAsync(Browser.CoreWebView2);
    }
    async Task SuspendAsync(CoreWebView2 core){try{await core.TrySuspendAsync();if(!disposed&&!paused)core.Resume();}catch(System.Runtime.InteropServices.COMException){}catch(ObjectDisposedException){}catch(InvalidOperationException){}}
    internal void Resume(){if(!disposed&&Browser.CoreWebView2 is not null){Browser.CoreWebView2.Resume();if(paused)Browser.CoreWebView2.IsMuted=mutedBeforePause;paused=false;if(!hidden){Browser.Visibility=Visibility.Visible;AttachBrowserToHost();}}}
    public void Dispose(){if(disposed)return;disposed=true;ThemePalette.Changed-=UpdateTheme;lifetime.Cancel();overlay?.Dispose();overlay=null;Browser.Dispose();lifetime.Dispose();}
}
