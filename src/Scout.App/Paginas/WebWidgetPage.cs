using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Scout.Core;
namespace Scout;

/// <summary>The browser of one web widget, in a plain window above the glass: a browser cannot draw inside a transparent
/// one. Hidden it sleeps, and after a while it closes; the session stays on disk.</summary>
internal sealed partial class WebWidgetPage : IDisposable
{
    const int EscapeKey=0x1B;
    static readonly TimeSpan PlayingCheck=TimeSpan.FromSeconds(30);

    readonly WebWidgetDescriptor page;
    readonly string profile;
    readonly PageIcons icons;
    readonly PageHost host;
    readonly DispatcherTimer idle=new(DispatcherPriority.Background),nap=new(DispatcherPriority.Background),settle=new(DispatcherPriority.Background){Interval=WebNews.Doubt+TimeSpan.FromMilliseconds(200)},entry=new(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(3)};
    DateTime used=DateTime.UtcNow,heard=DateTime.MinValue;
    bool announces,looking;
    CoreWebView2Controller? controller;
    PageFitter? fitter;
    Task? starting;
    bool shown,awake,disposed,played;
    /// <summary>Where it was asked to go, until it gets there: a failure on the way tries this again, not the first page.</summary>
    string? wanted;

    internal event Action<WebPageState>? StateChanged;
    /// <summary>The count changed; true when it is to be announced.</summary>
    internal event Action<bool>? NewsChanged;
    /// <summary>Whether its session was there when it was looked at; only for the pages where that can be told.</summary>
    internal event Action<bool>? AccountSeen;
    /// <summary>The window it is seen in, to ask on top of it.</summary>
    internal System.Windows.Window? Holder { get; init; }
    internal event Action? IconChanged,EscapePressed,Unloaded;
    /// <summary>It began to be heard.</summary>
    internal event Action? Sounding;
    /// <summary>Whether there is something to go back to, and forward to.</summary>
    internal event Action<bool,bool>? HistoryChanged;

    internal WebPageState State{get;private set;}=WebPageState.Opening;
    internal IntPtr Handle=>host.Handle;
    /// <summary>What there is until the page draws.</summary>
    static readonly Color Ground=Color.FromArgb(25,26,29);
    readonly System.Windows.Threading.Dispatcher dispatcher=System.Windows.Threading.Dispatcher.CurrentDispatcher;
    /// <summary>The user is on it.</summary>
    internal event Action? Touched;
    /// <summary>Off, what a notice says is dropped on arrival.</summary>
    internal bool Quotes{get;set{field=value;if(!value)Quote=null;}}
    internal string? Quote{get;private set;}
    internal WebNews News{get;}=new(()=>DateTime.UtcNow);

    /// <summary>It goes on sleeping when it is closed, and wakes now and then to see whether something arrived.</summary>
    internal bool Announces
    {
        get=>announces;
        set
        {
            if(announces==value||disposed)return;
            announces=value;
            if(controller is not null)AllowNotices(controller.CoreWebView2).Observe("web-widget-notices");
            if(!awake)Rest();
        }
    }

    /// <summary>With the battery saver on, or without a network, nothing is woken.</summary>
    internal static bool Paused
    {
        get
        {
            if(!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())return true;
            try{return Windows.System.Power.PowerManager.EnergySaverStatus==Windows.System.Power.EnergySaverStatus.On;}
            catch(Exception error) when(error is COMException or TypeLoadException){return false;}
        }
    }

    internal WebWidgetPage(WebWidgetDescriptor page,string profile,PageIcons icons,IntPtr frame)
    {
        this.page=page;this.profile=profile;this.icons=icons;
        host=new("Scout · "+page.Title,Popup|ClipChildren,ToolWindow|AlwaysOnTop,frame,(uint)(Ground.B<<16|Ground.G<<8|Ground.R));
        if(OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))
        {
            int round=2;
            _=DwmSetWindowAttribute(host.Handle,33,ref round,sizeof(int));
            // The edge is the glass; the line of Windows would be all that is left to see of an empty window.
            int none=-2;
            _=DwmSetWindowAttribute(host.Handle,34,ref none,sizeof(int));
        }
        host.Activated+=()=>Touched?.Invoke();
        idle.Tick+=(_,_)=>Settle().Observe("web-widget-settle");
        nap.Tick+=(_,_)=>Look().Observe("web-widget-nap");
        // Signing in may happen in another window, without this page moving on.
        entry.Tick+=(_,_)=>SeeAccount().Observe("web-widget-account");
        settle.Tick+=(_,_)=>{settle.Stop();if(News.Settle())NewsChanged?.Invoke(false);};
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
            controller=made;browserAt=Since;
            made.DefaultBackgroundColor=Ground;
            Listen(made);
            await PagePermission.Sync(made.CoreWebView2);
            if(disposed||!ReferenceEquals(controller,made))return;
            await AllowNotices(made.CoreWebView2);
            if(disposed||!ReferenceEquals(controller,made))return;
            // The pages where an account signs in may take a browser with something changed for one that is not to be trusted.
            if(WebNap.Rings(page))await made.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(WebNap.NoticeScriptFor(page));
            if(disposed||!ReferenceEquals(controller,made))return;
            Fit();
            made.IsVisible=awake||preparing;
            made.CoreWebView2.Navigate(wanted??page.Url);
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
        core.NavigationStarting+=(_,e)=>{if(!MainWindow.IsAllowedBrowserNavigation(e.Uri))e.Cancel=true;};
        var sound=PageSound.Of(core);
        sound.Heard+=()=>{played=true;Sounding?.Invoke();};
        sound.Silent+=()=>heard=DateTime.UtcNow;
        core.NavigationCompleted+=(_,e)=>
        {
            if(WebSession.IsRefusal(core.Source)){Set(WebPageState.Refused);return;}
            if(e.IsSuccess){wanted=null;SeeAccount().Observe("web-widget-account");}
            // Leaving one page for another also ends the first one; that is not a failure.
            if(e.IsSuccess||e.WebErrorStatus==CoreWebView2WebErrorStatus.OperationCanceled)
            {
                if(State==WebPageState.Ready)Set(WebPageState.Ready);
                // What was cut short is the page before; the one that is wanted is still on its way.
                else if(e.IsSuccess&&!arrived)Arrive(core);
            }
            // The site answered with a page of its own that says what is wrong.
            else if(e.HttpStatusCode>0)Set(WebPageState.Ready);
            else Set(e.WebErrorStatus is CoreWebView2WebErrorStatus.Disconnected or CoreWebView2WebErrorStatus.HostNameNotResolved
                or CoreWebView2WebErrorStatus.CannotConnect or CoreWebView2WebErrorStatus.ServerUnreachable or CoreWebView2WebErrorStatus.Timeout
                or CoreWebView2WebErrorStatus.ConnectionAborted or CoreWebView2WebErrorStatus.ConnectionReset?WebPageState.Offline:WebPageState.Failed);
        };
        core.DOMContentLoaded+=(_,_)=>Arrive(core);
        // Back to a page that has to load again, it would be seen empty.
        core.NavigationStarting+=(_,_)=>{if(stepping){stepping=false;if(State==WebPageState.Ready)Set(WebPageState.Opening);}};
        core.SourceChanged+=(_,e)=>
        {
            if(!e.IsNewDocument)stepping=false;
            if(WebSession.IsRefusal(core.Source))Set(WebPageState.Refused);
            // Another place of the page that is already there: nothing else will arrive.
            else if(!e.IsNewDocument&&!arrived)Arrive(core);
        };
        PagePermission.Watch(core,()=>disposed||!awake?null:Holder);
        PageDialogs.Watch(core,()=>disposed||!awake?null:Holder,Stay);
        var fits=new PageFitter(core,()=>made.Bounds.Width/made.RasterizationScale,()=>made.ZoomFactor,zoom=>made.ZoomFactor=zoom,()=>!disposed&&(shown||State==WebPageState.Opening));
        fitter=fits;
        made.ZoomFactorChanged+=(_,_)=>fits.Zoomed();
        made.RasterizationScaleChanged+=(_,_)=>fits.Placed();
        core.HistoryChanged+=(_,_)=>Tolerate(()=>HistoryChanged?.Invoke(core.CanGoBack,core.CanGoForward));
        core.NewWindowRequested+=(_,e)=>
        {
            // A sign-in opens a small window with a size and has to answer to this page, so it stays inside the browser.
            // Any other link opens apart instead of taking the place of the page, which would cut the music: in Scout when it is
            // of the same service, and in the user's own browser when it is not.
            if(e.WindowFeatures.HasSize)return;
            var way=PageLinks.For(page.Id,e.Uri,e.IsUserInitiated);
            if(way==PageLinks.Way.InScout)
            {
                new BrowserPopupWindow(shown?Holder:null,"Scout · "+page.Title){Topmost=true}.AttachNewWindow(core.Environment,e);
                return;
            }
            e.Handled=true;
            if(way!=PageLinks.Way.Outside)return;
            string address=e.Uri;
            OffWindow.OpenAside(()=>Launcher.Open(address),"web-widget-link");
        };
        core.DocumentTitleChanged+=(_,_)=>
        {
            bool more=News.Title(core.DocumentTitle);
            // Another message, and nobody said what it says.
            if(more)Quote=null;
            Heard(more);
        };
        core.NotificationReceived+=(_,e)=>
        {
            // Scout draws the notice, not Windows. What it says may be a private message: only if the user asked for it is it
            // shown, and it is never written anywhere.
            e.Handled=true;
            Tolerate(e.Notification.ReportShown);
            if(!announces)return;
            bool more=News.Notice(core.DocumentTitle);
            if(Quotes&&!awake&&Words(e.Notification) is {} said){Quote=said;more=true;}
            Heard(more);
        };
        core.FaviconChanged+=(_,_)=>KeepIcon(core).Observe("web-widget-icon");
        core.ProcessFailed+=(_,e)=>
        {
            if(e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited))return;
            dispatcher.BeginInvoke(()=>{if(disposed)return;Close();Set(WebPageState.Failed);});
        };
        made.AcceleratorKeyPressed+=(_,e)=>
        {
            if(e.VirtualKey!=EscapeKey||e.KeyEventKind!=CoreWebView2KeyEventKind.KeyDown)return;
            e.Handled=true;
            dispatcher.BeginInvoke(()=>EscapePressed?.Invoke());
        };
    }

    static string? Words(CoreWebView2Notification notice)
    {
        try
        {
            string said=CopiedTexts.Preview(string.IsNullOrWhiteSpace(notice.Body)?notice.Title:notice.Title+": "+notice.Body);
            return said.Length>0?said:null;
        }
        catch(Exception error) when(error is COMException or InvalidOperationException){return null;}
    }

    /// <summary>Erases the cookies and everything these sites keep in the browser of Scout; the rest stays.</summary>
    internal async Task<bool> Erase(IReadOnlyList<string> sites)
    {
        try
        {
            await Start();
            if(controller?.CoreWebView2 is not {} core)return false;
            // With the page still there it could write its session again.
            await GoBlank(core);
            var cookies=core.CookieManager;
            var hosts=new List<string>();
            foreach(var cookie in await cookies.GetCookiesAsync(null))if(WebSession.Owns(sites,cookie.Domain)){hosts.Add(cookie.Domain);cookies.DeleteCookie(cookie);}
            // Half of a session left behind is worse than none: the site finds what it kept of an account that is no longer there.
            foreach(string origin in WebSession.Origins(page.Url,sites,hosts))
                await core.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin",System.Text.Json.JsonSerializer.Serialize(new{origin,storageTypes="all"}));
            return !(await cookies.GetCookiesAsync(null)).Any(cookie=>WebSession.Owns(sites,cookie.Domain));
        }
        catch(Exception error) when(error is COMException or InvalidOperationException or ObjectDisposedException or ArgumentException){FailureLog.RecordTolerated(error,"web-widget-erase");return false;}
    }

    static async Task GoBlank(CoreWebView2 core)
    {
        const string blank="about:blank";
        var gone=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Ended(object? sender,CoreWebView2NavigationCompletedEventArgs e){if(core.Source==blank)gone.TrySetResult();}
        core.NavigationCompleted+=Ended;
        try{core.Stop();core.Navigate(blank);await gone.Task.WaitAsync(TimeSpan.FromSeconds(3));}
        catch(TimeoutException){}
        finally{core.NavigationCompleted-=Ended;}
    }

    async Task SeeAccount()
    {
        if(disposed||!WebSession.Tells(page.Id)||controller?.CoreWebView2 is not {} core)return;
        try
        {
            var cookies=await core.CookieManager.GetCookiesAsync(page.Url);
            if(disposed||!ReferenceEquals(controller?.CoreWebView2,core))return;
            bool session=WebSession.SignedIn(page.Id,cookies.Select(cookie=>(cookie.Name,cookie.Domain)));
            if(session||!awake)entry.Stop();else entry.Start();
            AccountSeen?.Invoke(session);
        }
        catch(Exception error) when(error is COMException or InvalidOperationException or ObjectDisposedException){}
    }

    /// <summary>The user says that it did not let them in.</summary>
    internal void Refuse(){if(!disposed)Set(WebPageState.Refused);}

    void Heard(bool more)
    {
        if(disposed)return;
        if(awake)News.Seen();
        settle.Stop();settle.Start();
        NewsChanged?.Invoke(more&&announces&&!awake);
    }

    async Task AllowNotices(CoreWebView2 core)
    {
        try{await core.Profile.SetPermissionStateAsync(CoreWebView2PermissionKind.Notifications,new Uri(page.Url).GetLeftPart(UriPartial.Authority),announces?CoreWebView2PermissionState.Allow:CoreWebView2PermissionState.Deny);}
        catch(Exception error) when(error is COMException or InvalidOperationException or ArgumentException or NotImplementedException or ObjectDisposedException){}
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

    /// <summary>Takes it to another place of the same page.</summary>
    internal void Go(string address)
    {
        if(disposed)return;
        wanted=address;
        // Still starting, it goes there by itself as soon as it can.
        if(starting is {IsCompleted:false})return;
        if(State==WebPageState.Ready&&controller?.CoreWebView2 is {} core&&PageStep.SameSite(core.Source,address)){Set(WebPageState.Opening);Step(core,address).Observe("web-widget-step");}
        else Retry();
    }

    internal void Retry()
    {
        if(disposed)return;
        steps++;
        if(controller?.CoreWebView2 is not {} core){starting=null;Start().Observe("web-widget");return;}
        Set(WebPageState.Opening);
        try{core.Navigate(wanted??page.Url);}
        catch(Exception error) when(error is COMException or InvalidOperationException){Close();Set(WebPageState.Failed);}
    }

    // --- Place

    internal void Place(int x,int y,int width,int height)
    {
        if(disposed)return;
        SetWindowPos(host.Handle,IntPtr.Zero,x,y,Math.Max(1,width),Math.Max(1,height),NoZOrder|NoActivate);
        Fit();
        Tolerate(()=>controller?.NotifyParentWindowPositionChanged());
    }

    static readonly TimeSpan PhotoPatience=TimeSpan.FromMilliseconds(700),ArrangePatience=TimeSpan.FromMilliseconds(600);

    /// <summary>What is seen of it now; null when the browser cannot say soon.</summary>
    internal async Task<PagePhoto?> Photograph()
    {
        if(disposed||controller?.CoreWebView2 is not {} core)return null;
        try
        {
            var file=new MemoryStream();
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg,file).WaitAsync(PhotoPatience);
            var bytes=file.ToArray();
            return bytes.Length==0?null:await Task.Run(()=>PagePhoto.Read(bytes));
        }
        catch(Exception error) when(error is COMException or InvalidOperationException or TimeoutException or NotSupportedException or IOException or FileFormatException){return null;}
    }

    /// <summary>Takes another size where nobody sees it, and tells when it has arranged itself. It goes on being drawn, so its window
    /// is not hidden: hidden, it would stop.</summary>
    internal async Task ArrangeAside(int width,int height)
    {
        const string size="innerWidth+'x'+innerHeight";
        if(disposed)return;
        SetWindowPos(host.Handle,IntPtr.Zero,-32000,-32000,Math.Max(1,width),Math.Max(1,height),NoZOrder|NoActivate);
        if(controller?.CoreWebView2 is not {} core)return;
        try
        {
            string before=await core.ExecuteScriptAsync(size).WaitAsync(ArrangePatience);
            if(disposed)return;
            Fit(new Rectangle(0,0,Math.Max(1,width),Math.Max(1,height)));
            // It answers once it has nothing else to do, so a page that works a lot is waited for.
            var until=DateTime.UtcNow+ArrangePatience;
            while(DateTime.UtcNow<until)
            {
                string now=await core.ExecuteScriptAsync(size).WaitAsync(ArrangePatience);
                if(now!=before)break;
                await Task.Delay(8);
            }
            // The lists of a page fill the room they have been given one frame after it.
            await Task.Delay(40);
            await core.ExecuteScriptAsync(size).WaitAsync(ArrangePatience);
        }
        catch(Exception error) when(error is COMException or InvalidOperationException or TimeoutException){}
    }

    /// <summary>The size the page has, of which only a part may be seen.</summary>
    internal System.Drawing.Size Arranged{get;private set;}

    /// <summary>Only what is seen of it, while the glass around it grows or shrinks: the page keeps the size of its place, so it
    /// does not arrange itself again in every frame.</summary>
    internal void Crop(int x,int y,int width,int height)
    {
        if(!disposed)SetWindowPos(host.Handle,IntPtr.Zero,x,y,Math.Max(1,width),Math.Max(1,height),NoZOrder|NoActivate);
    }

    void Fit()
    {
        if(GetClientRect(host.Handle,out var area))Fit(new Rectangle(0,0,area.Right,area.Bottom));
    }

    void Fit(Rectangle bounds)
    {
        Arranged=bounds.Size;
        if(controller is null)return;
        Tolerate(()=>
        {
            // Both at once, or it would be seen cut for a moment.
            if(controller.Bounds!=bounds)controller.SetBoundsAndZoomFactor(bounds,fitter?.Wanted(bounds.Width/controller.RasterizationScale)??1);
        });
        fitter?.Placed();
    }

    /// <summary>On screen as soon as it is whole: seen before, it would be cut and shrink in sight.</summary>
    /// <param name="seen">Told when it comes on screen, if it was not there yet.</param>
    internal void Show(Action seen)
    {
        if(disposed||shown)return;
        wantedShown=true;onSeen=seen;
        if(fitter is {Measured:false} fits)Measure(fits).Observe("web-widget-fit");
        else Reveal();
    }

    static readonly TimeSpan FitPatience=TimeSpan.FromMilliseconds(600);
    bool wantedShown,measuring,wantedFocus;
    Action? onSeen;

    async Task Measure(PageFitter fits)
    {
        if(measuring)return;
        measuring=true;
        try{if(await fits.Measure().WaitAsync(FitPatience))await Task.Delay(PageCalm.Every);}
        // Shown cut it is still better than not shown.
        catch(TimeoutException){}
        finally{measuring=false;}
        if(!disposed&&wantedShown&&!shown)Reveal();
    }

    void Reveal()
    {
        shown=host.MayShow=true;
        ShowWindow(host.Handle,ShowQuietly);
        if(wantedFocus)Focus();
        onSeen?.Invoke();
    }

    /// <summary>The page is not left after all: what is on screen is still the one from before.</summary>
    void Stay()
    {
        if(disposed)return;
        wanted=null;
        // Nothing that was on its way counts any more.
        steps++;looks++;stepping=false;
        if(State==WebPageState.Opening)Set(WebPageState.Ready);
    }

    /// <summary>Out of sight, but as large as it will be, so it arranges itself for that place.</summary>
    internal void PlaceAway(int width,int height){if(!shown)Place(-32000,-32000,width,height);}

    /// <summary>Visible to the browser again, it goes on by itself; it can load before its window is on screen.</summary>
    internal void Wake()
    {
        if(disposed)return;
        idle.Stop();nap.Stop();
        if(!awake)seenAt=System.Diagnostics.Stopwatch.GetTimestamp();
        awake=true;SeeAccount().Observe("web-widget-account");used=DateTime.UtcNow;
        News.Seen();Quote=null;NewsChanged?.Invoke(false);
        Tolerate(()=>{if(controller is not null)controller.IsVisible=true;});
        UseMemory(CoreWebView2MemoryUsageTargetLevel.Normal);
        GoOnOpening();
    }

    /// <summary>What it had to say was seen in the welcome, with the page still behind.</summary>
    internal void NewsSeen(){if(disposed)return;News.Seen();Quote=null;NewsChanged?.Invoke(false);}

    /// <summary>Whether it was asked to load and has not closed since.</summary>
    internal bool Started=>starting is not null;

    /// <summary>False when there is nothing before.</summary>
    internal bool Back()
    {
        bool there=false;
        Tolerate(()=>{if(controller?.CoreWebView2 is not {CanGoBack:true} core)return;stepping=true;core.GoBack();there=true;});
        return there;
    }
    internal void Forward()=>Tolerate(()=>{if(controller?.CoreWebView2 is {CanGoForward:true} core){stepping=true;core.GoForward();}});

    internal void Focus(){wantedFocus=!shown&&measuring;Tolerate(()=>{if(shown)controller?.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);});}

    /// <summary>Out of sight. With <paramref name="sleep"/> it stops working and closes later.</summary>
    internal void Hide(bool sleep)
    {
        if(disposed)return;
        wantedShown=wantedFocus=false;
        if(shown)
        {
            shown=host.MayShow=false;
            ShowWindow(host.Handle,Hidden);
        }
        if(!sleep)return;
        if(awake)used=DateTime.UtcNow;
        awake=preparing=false;entry.Stop();
        Rest();
        Tolerate(()=>{if(controller is not null)controller.IsVisible=false;});
        Sleep().Observe("web-widget-sleep");
    }

    void Rest()
    {
        idle.Stop();nap.Stop();
        if(announces){nap.Interval=WebNap.Every(DateTime.UtcNow-used);nap.Start();return;}
        idle.Interval=QuietNow().Next;
        idle.Start();
    }

    /// <summary>Loads behind the welcome, so it is there when it is asked for. It is not used yet: closing the welcome puts it to sleep,
    /// and it leaves like any other.</summary>
    internal void StartAhead()
    {
        if(disposed||Paused||starting is not null)return;
        preparing=true;
        Start().Observe("web-widget-ahead");
    }

    /// <summary>It draws itself out of sight, which many pages need to be whole, and stops drawing once it is.</summary>
    bool preparing;
    void Prepared()
    {
        if(!preparing)return;
        preparing=false;
        if(!awake)Tolerate(()=>{if(controller is not null)controller.IsVisible=false;});
    }

    /// <summary>Loads it out of sight, long enough to say whether it has news, and puts it to sleep.</summary>
    internal async Task StartAsleep()
    {
        await Start();
        await Task.Delay(WebNap.FirstLook);
        if(disposed||awake)return;
        Rest();
        await Sleep();
    }

    async Task Look()
    {
        nap.Stop();
        if(disposed||awake||looking||!announces)return;
        looking=true;
        try
        {
            if(Paused)await Sleep();
            else
            {
                if(controller?.CoreWebView2 is not {} core)await Start();
                else if(State is WebPageState.Offline or WebPageState.Failed)Retry();
                else Tolerate(core.Resume);
                await Task.Delay(WebNap.Awake);
                if(!disposed&&!awake)await Sleep();
            }
        }
        finally
        {
            looking=false;
            if(!disposed&&!awake)Rest();
        }
    }

    /// <summary>Its browser, once it has played something: the buttons of the music island may have to ask it.</summary>
    internal CoreWebView2? Core=>controller?.CoreWebView2;
    internal CoreWebView2? Player=>played?controller?.CoreWebView2:null;

    internal bool Playing
    {
        get
        {
            try{return controller?.CoreWebView2 is {} core&&PageSound.Of(core).Sounds;}
            catch(Exception error) when(error is COMException or InvalidOperationException){return false;}
        }
    }

    (bool Sleeps,bool Leaves,TimeSpan Next) QuietNow()=>WebNap.Quiet(DateTime.UtcNow-(heard>used?heard:used),played,page.UnloadAfterIdleSeconds);

    /// <summary>Music goes on with the window closed, and a page of messages goes on listening.</summary>
    async Task Sleep()
    {
        if(controller is null||Playing||!QuietNow().Sleeps)return;
        if(announces&&WebNap.Listens(page)&&!Paused){UseMemory(CoreWebView2MemoryUsageTargetLevel.Low);return;}
        try{await controller.CoreWebView2.TrySuspendAsync();}
        catch(Exception error) when(error is COMException or InvalidOperationException or ObjectDisposedException){}
    }

    void UseMemory(CoreWebView2MemoryUsageTargetLevel level)
    {
        // A browser from before this existed just goes on as it was.
        try{if(controller?.CoreWebView2 is {} core&&core.MemoryUsageTargetLevel!=level)core.MemoryUsageTargetLevel=level;}
        catch(Exception error) when(error is COMException or InvalidOperationException or ObjectDisposedException or NotImplementedException){}
    }

    /// <summary>Out of sight and with nothing to announce: once quiet for a while it sleeps, and later it closes.</summary>
    async Task Settle()
    {
        if(disposed||awake){idle.Stop();return;}
        if(Playing){idle.Interval=PlayingCheck;return;}
        var (sleeps,leaves,next)=QuietNow();
        // What it plays may be silent for a long while.
        if(played&&sleeps&&!Asleep&&controller?.CoreWebView2 is {} core)
        {
            idle.Stop();
            bool goes=await PagePlayers.Goes(core);
            if(disposed||awake)return;
            idle.Start();
            if(goes){heard=DateTime.UtcNow;idle.Interval=PlayingCheck;return;}
        }
        if(leaves){idle.Stop();Unloaded?.Invoke();return;}
        if(sleeps)Sleep().Observe("web-widget-sleep");
        idle.Interval=next;
    }

    void Close()
    {
        var closing=controller;controller=null;starting=null;fitter=null;
        HistoryChanged?.Invoke(false,false);
        try{closing?.Close();}catch(Exception error) when(error is COMException or InvalidOperationException){}
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        idle.Stop();nap.Stop();settle.Stop();entry.Stop();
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
