using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Scout.Core;
namespace Scout;

/// <summary>The browser of one web widget, in a plain window above the glass: a browser cannot draw inside a transparent
/// one. Hidden it sleeps, and after a while it closes; the session stays on disk.</summary>
internal sealed class WebWidgetPage : IDisposable
{
    const int EscapeKey=0x1B;
    static readonly TimeSpan PlayingCheck=TimeSpan.FromSeconds(30);

    readonly WebWidgetDescriptor page;
    readonly string profile;
    readonly PageIcons icons;
    readonly HwndSource host;
    readonly DispatcherTimer idle=new(DispatcherPriority.Background);
    CoreWebView2Controller? controller;
    Task? starting;
    bool shown,awake,disposed;

    internal event Action<WebPageState>? StateChanged;
    internal event Action? IconChanged,EscapePressed,Unloaded;

    internal WebPageState State{get;private set;}=WebPageState.Opening;
    internal IntPtr Handle=>host.Handle;

    internal WebWidgetPage(WebWidgetDescriptor page,string profile,PageIcons icons,IntPtr frame)
    {
        this.page=page;this.profile=profile;this.icons=icons;
        host=new(new HwndSourceParameters("Scout · "+page.Title,1,1)
        {
            WindowStyle=Popup|ClipChildren,ExtendedWindowStyle=ToolWindow|AlwaysOnTop,ParentWindow=frame,
            PositionX=-32000,PositionY=-32000
        });
        if(OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))
        {
            int round=2;
            _=DwmSetWindowAttribute(host.Handle,33,ref round,sizeof(int));
        }
        idle.Tick+=(_,_)=>UnloadWhenQuiet();
    }

    internal Task Start()=>starting??=StartCore();

    async Task StartCore()
    {
        Set(WebPageState.Opening);
        CoreWebView2Controller? made=null;
        try
        {
            var environment=await SharedWebEnvironment.GetAsync(profile);
            if(disposed)return;
            made=await environment.CreateCoreWebView2ControllerAsync(host.Handle);
            if(disposed){made.Close();return;}
            controller=made;
            made.DefaultBackgroundColor=Color.FromArgb(25,26,29);
            Listen(made);
            Fit();
            made.IsVisible=awake;
            made.CoreWebView2.Navigate(page.Url);
        }
        catch(Exception error) when(error is COMException or InvalidOperationException or IOException or UnauthorizedAccessException or WebView2RuntimeNotFoundException)
        {
            FailureLog.RecordTolerated(error,"web-widget-start");
            try{made?.Close();}catch(Exception closing) when(closing is COMException or InvalidOperationException){}
            controller=null;starting=null;
            if(!disposed)Set(WebPageState.Failed);
        }
    }

    void Listen(CoreWebView2Controller made)
    {
        var core=made.CoreWebView2;
        core.Settings.AreHostObjectsAllowed=false;core.Settings.IsWebMessageEnabled=false;
        core.NavigationStarting+=(_,e)=>{if(!Queries.IsWeb(e.Uri)&&e.Uri!="about:blank")e.Cancel=true;};
        core.NavigationCompleted+=(_,e)=>
        {
            // Leaving one page for another also ends the first one; that is not a failure.
            if(e.IsSuccess||e.WebErrorStatus==CoreWebView2WebErrorStatus.OperationCanceled||e.HttpStatusCode>0)Set(WebPageState.Ready);
            else Set(e.WebErrorStatus is CoreWebView2WebErrorStatus.Disconnected or CoreWebView2WebErrorStatus.HostNameNotResolved
                or CoreWebView2WebErrorStatus.CannotConnect or CoreWebView2WebErrorStatus.ServerUnreachable or CoreWebView2WebErrorStatus.Timeout
                or CoreWebView2WebErrorStatus.ConnectionAborted or CoreWebView2WebErrorStatus.ConnectionReset?WebPageState.Offline:WebPageState.Failed);
        };
        core.NewWindowRequested+=(_,e)=>
        {
            // A sign-in opens a small window with a size and has to answer to this page, so it stays inside the browser.
            // Any other link goes to the user's own browser instead of taking the place of the page.
            if(e.WindowFeatures.HasSize)return;
            e.Handled=true;
            if(!Queries.IsWeb(e.Uri)||!e.IsUserInitiated)return;
            try{Launcher.Open(e.Uri);}
            catch(Exception error) when(error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException){FailureLog.RecordTolerated(error,"web-widget-link");}
        };
        core.FaviconChanged+=(_,_)=>KeepIcon(core).Observe("web-widget-icon");
        core.ProcessFailed+=(_,e)=>
        {
            if(e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited))return;
            host.Dispatcher.BeginInvoke(()=>{if(disposed)return;Close();Set(WebPageState.Failed);});
        };
        made.AcceleratorKeyPressed+=(_,e)=>
        {
            if(e.VirtualKey!=EscapeKey||e.KeyEventKind!=CoreWebView2KeyEventKind.KeyDown)return;
            e.Handled=true;
            host.Dispatcher.BeginInvoke(()=>EscapePressed?.Invoke());
        };
    }

    async Task KeepIcon(CoreWebView2 core)
    {
        try
        {
            string address=core.Source;
            if(PageIcons.Owner(address)?.Id!=page.Id||string.IsNullOrEmpty(core.FaviconUri)||PageIcons.HasCount(core.DocumentTitle))return;
            using var stream=await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if(stream is null||disposed)return;
            using var copy=new MemoryStream();
            await stream.CopyToAsync(copy);
            // It may have moved on while the icon was on its way.
            if(!disposed&&core.Source==address&&!PageIcons.HasCount(core.DocumentTitle)&&icons.Keep(page,copy.ToArray()))IconChanged?.Invoke();
        }
        catch(Exception error) when(error is COMException or ObjectDisposedException or InvalidOperationException or IOException or ArgumentException){}
    }

    internal void Retry()
    {
        if(disposed)return;
        if(controller?.CoreWebView2 is not {} core){starting=null;Start().Observe("web-widget");return;}
        Set(WebPageState.Opening);
        try{core.Navigate(page.Url);}
        catch(Exception error) when(error is COMException or InvalidOperationException){Close();Set(WebPageState.Failed);}
    }

    void Set(WebPageState state){State=state;StateChanged?.Invoke(state);}

    // --- Place

    internal void Place(int x,int y,int width,int height)
    {
        if(disposed)return;
        SetWindowPos(host.Handle,IntPtr.Zero,x,y,Math.Max(1,width),Math.Max(1,height),NoZOrder|NoActivate);
        Fit();
        Tolerate(()=>controller?.NotifyParentWindowPositionChanged());
    }

    void Fit()
    {
        if(controller is null||!GetClientRect(host.Handle,out var area))return;
        var bounds=new Rectangle(0,0,area.Right,area.Bottom);
        Tolerate(()=>{if(controller.Bounds!=bounds)controller.Bounds=bounds;});
    }

    internal void Show()
    {
        if(disposed||shown)return;
        shown=true;
        ShowWindow(host.Handle,ShowQuietly);
    }

    /// <summary>Visible to the browser again, it goes on by itself; it can load before its window is on screen.</summary>
    internal void Wake()
    {
        if(disposed)return;
        idle.Stop();
        awake=true;
        Tolerate(()=>{if(controller is not null)controller.IsVisible=true;});
    }

    internal void Focus()=>Tolerate(()=>{if(shown)controller?.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);});

    /// <summary>Out of sight. With <paramref name="sleep"/> it stops working and closes later.</summary>
    internal void Hide(bool sleep)
    {
        if(disposed)return;
        if(shown)
        {
            shown=false;
            ShowWindow(host.Handle,Hidden);
        }
        if(!sleep)return;
        awake=false;
        idle.Interval=TimeSpan.FromSeconds(Math.Max(WebWidgetCatalog.MinUnloadAfterIdleSeconds,page.UnloadAfterIdleSeconds));
        idle.Start();
        Tolerate(()=>{if(controller is not null)controller.IsVisible=false;});
        Sleep().Observe("web-widget-sleep");
    }

    bool Playing
    {
        get
        {
            try{return controller?.CoreWebView2.IsDocumentPlayingAudio==true;}
            catch(Exception error) when(error is COMException or InvalidOperationException){return false;}
        }
    }

    /// <summary>Music goes on with the window closed.</summary>
    async Task Sleep()
    {
        if(controller is null||Playing)return;
        try{await controller.CoreWebView2.TrySuspendAsync();}
        catch(Exception error) when(error is COMException or InvalidOperationException or ObjectDisposedException){}
    }

    void UnloadWhenQuiet()
    {
        if(Playing){idle.Interval=PlayingCheck;return;}
        idle.Stop();
        Unloaded?.Invoke();
    }

    void Close()
    {
        var closing=controller;controller=null;starting=null;
        try{closing?.Close();}catch(Exception error) when(error is COMException or InvalidOperationException){}
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        idle.Stop();
        Close();
        host.Dispose();
    }

    // The browser may go away between two calls; what it was asked no longer matters then.
    static void Tolerate(Action ask){try{ask();}catch(Exception error) when(error is COMException or InvalidOperationException or ObjectDisposedException){}}

    const int Popup=unchecked((int)0x80000000),ClipChildren=0x02000000,ToolWindow=0x80,AlwaysOnTop=8,ShowQuietly=4,Hidden=0;
    const uint NoZOrder=4,NoActivate=0x10;
    [StructLayout(LayoutKind.Sequential)]struct Area{public int Left,Top,Right,Bottom;}
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern bool GetClientRect(IntPtr window,out Area area);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern bool ShowWindow(IntPtr window,int command);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);
}
