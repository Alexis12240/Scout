using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Scout.Core;
using Scout.Glass;
namespace Scout;

/// <summary>A web page in a small window of glass beside the bar. The page itself is opaque: the browser paints it in a
/// window that follows this one.</summary>
internal sealed partial class WebWidgetWindow : Window
{
    const double Radius=28,Seed=44,Room=12,GripSize=10;
    const double ContentFrom=0.6;

    readonly Grid body=new(){Margin=new Thickness(Room),UseLayoutRounding=true,SnapsToDevicePixels=true};
    readonly GlassPlate glass=new(Radius,slim:false){VerticalAlignment=VerticalAlignment.Top};
    internal Border GlassLayer=>glass.Layer;
    readonly WebWidgetFrame frame=new();
    /// <summary>The light of a pressed button is drawn in it, so it fades with the frame.</summary>
    readonly AdornerDecorator pane=new();
    readonly FocusFade focus=new();
    readonly WebWidgetState sizes;
    readonly PageIcons icons;
    readonly Func<Size,double,Rect?,(Point Corner,bool FromRight,Size Size)> place;
    WebWidgetPage? page;
    IslandFrameClock frames;
    double growth,speed,closing=-1,closingFrom;
    /// <summary>How fast it was closing in the last frame.</summary>
    double falling;
    bool ticking,gone,fromRight,moved;
    bool fading;
    int turn;

    internal WebWidgetDescriptor Page{get;}
    internal bool Pinned{get;private set;}
    /// <summary>The glass it was opened from, on the screen and in pixels; null when it was called some other way.</summary>
    internal Rect? Born{get;set;}
    /// <summary>How it comes when nothing turns into it.</summary>
    internal Spring Opening{get;set;}=Spring.Opening;
    internal WebNews News=>page?.News??nothing;
    static readonly WebNews nothing=new(()=>DateTime.UtcNow);
    internal bool Announces{get=>page?.Announces??false;set{Prepare();page!.Announces=value;}}
    /// <summary>Whether the notice may say what the message says.</summary>
    internal bool Quotes{set{Prepare();if(page is not null)page.Quotes=value;}}
    internal string? Quote=>page?.Quote;
    internal Microsoft.Web.WebView2.Core.CoreWebView2? Core=>page?.Core;
    internal Microsoft.Web.WebView2.Core.CoreWebView2? Player=>page?.Player;
    /// <summary>To another place of its page, without touching the window.</summary>
    internal void Go(string address)=>page?.Go(address);
    internal event Action<bool>? NewsChanged;
    internal bool Leaving=>closing>=0;
    internal IntPtr Handle=>new WindowInteropHelper(this).Handle;

    /// <summary>Out of sight, with the page asleep: it can be opened again as it was.</summary>
    internal event Action? Slept;
    /// <summary>Gone for good.</summary>
    internal event Action? Finished;
    internal event Action? Sounding;
    /// <summary>Esc in a pinned page.</summary>
    internal event Action? ScoutDismissed;
    /// <summary>The window of its page has just come on screen.</summary>
    internal event Action? PageShown;
    internal event Action<bool>? AccountSeen;
    /// <summary>The page did not let the user in, or is being tried again.</summary>
    internal event Action<bool>? Refused;
    bool signingIn;
    /// <summary>It was opened to sign in, and has not been able to yet.</summary>
    internal bool SigningIn{get=>signingIn;set{signingIn=value;if(value)Enter(null);ShowState();}}

    /// <param name="place">Corner on the screen, in pixels, and the size that fits there, for a size in pixels, a scale and the glass it was opened from.</param>
    internal WebWidgetWindow(WebWidgetDescriptor page,string profile,PageIcons icons,WebWidgetState sizes,Func<Size,double,Rect?,(Point,bool,Size)> place)
    {
        Page=page;this.icons=icons;this.sizes=sizes;this.place=place;
        Title="Scout · "+page.Title;
        WindowStyle=WindowStyle.None;PerPixelAlpha.Prepare(this);Background=Brushes.Transparent;ResizeMode=ResizeMode.NoResize;
        ShowInTaskbar=false;Topmost=true;WindowStartupLocation=WindowStartupLocation.Manual;
        Resources.MergedDictionaries.Add(ThemePalette.Glass);
        this.UseTheme(ForegroundProperty,"Ink");
        pane.Child=frame;body.Children.Add(glass);body.Children.Add(pane);
        AddGrip(HorizontalAlignment.Right,VerticalAlignment.Stretch,Cursors.SizeWE,1,0);
        AddGrip(HorizontalAlignment.Stretch,VerticalAlignment.Bottom,Cursors.SizeNS,0,1);
        AddGrip(HorizontalAlignment.Right,VerticalAlignment.Bottom,Cursors.SizeNWSE,1,1);
        Content=body;
        var size=sizes.SizeOf(page.Id);
        Width=size.Width+Room*2;Height=size.Height+Room*2;
        frame.ShowPage(page,icons.Find(page));

        glass.Unsettled+=StartTicking;
        focus.Unsettled+=StartTicking;focus.Jumped+=ShowFocus;
        frame.CloseRequested+=()=>Leave();
        frame.ExpandRequested+=ToggleLarge;PreparePicture();
        frame.RetryRequested+=()=>{if(this.page?.State==WebPageState.Refused)Refused?.Invoke(false);this.page?.Retry();};
        // With nothing before it, back is the welcome.
        frame.BackRequested+=()=>{if(this.page?.Back()!=true)ShowWelcome();};
        frame.ForwardRequested+=()=>{if(welcoming)Enter(null);else this.page?.Forward();};
        frame.RefusalRequested+=()=>this.page?.Refuse();
        frame.OutsideRequested+=()=>{MainWindow.OpenOutside(page);Leave();};
        frame.PinRequested+=()=>{Pinned=!Pinned;frame.ShowPinned(Pinned);};
        frame.Handle.MouseLeftButtonDown+=(_,e)=>
        {
            if(e.ButtonState!=MouseButtonState.Pressed||closing>=0)return;
            EndTurn();moved=true;Taken();
            glass.Held=true;
            try{DragMove();}finally{glass.Held=false;}
        };
        frame.Slot.SizeChanged+=(_,_)=>FitPage();
        LocationChanged+=(_,_)=>{FitPage();glass.Moved();};
        SizeChanged+=(_,_)=>{if(!ticking)Pose(growth);};
        // Windows can minimize it with the rest of the desktop; its browser goes with it and comes back to the same place.
        StateChanged+=(_,_)=>Dispatcher.BeginInvoke(ShowState);
        DpiChanged+=(_,_)=>Dispatcher.BeginInvoke(FitPage);
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;Escape();}};
        SourceInitialized+=(_,_)=>{if(HwndSource.FromHwnd(Handle) is {} source){PerPixelAlpha.Attach(this,source);PerPixelAlpha.Still(source);}};
        SourceInitialized+=(_,_)=>SetWindowLongPtr(Handle,ExtendedStyle,GetWindowLongPtr(Handle,ExtendedStyle)|ToolWindow);

        var asked=profile;
        SourceInitialized+=(_,_)=>
        {
            var made=new WebWidgetPage(page,asked,icons,Handle){Holder=this};
            this.page=made;WatchTouch(made);
            bool wasReady=false;
            made.StateChanged+=state=>{if(state==WebPageState.Refused)Refused?.Invoke(true);ShowState();if(state==WebPageState.Ready&&!wasReady&&IsActive&&!welcoming)made.Focus();wasReady=state==WebPageState.Ready;};
            made.AccountSeen+=session=>{if(session&&signingIn)SigningIn=false;AccountSeen?.Invoke(session);};
            made.IconChanged+=()=>frame.ShowPage(page,icons.Find(page));
            made.EscapePressed+=Escape;
            made.HistoryChanged+=frame.ShowHistory;
            made.Unloaded+=Finish;
            made.Sounding+=()=>Sounding?.Invoke();
            made.NewsChanged+=announce=>NewsChanged?.Invoke(announce);
        };
        NetworkChange.NetworkAvailabilityChanged+=OnNetwork;
    }

    void Prepare(){if(page is null&&!gone)new WindowInteropHelper(this).EnsureHandle();}

    /// <summary>The page loads and sleeps with the window never shown.</summary>
    internal void StartAsleep()
    {
        Prepare();
        if(page is null)return;
        double scale=VisualTreeHelper.GetDpi(this).DpiScaleX;
        var size=sizes.SizeOf(Page.Id);
        page.PlaceAway((int)((size.Width-WebWidgetState.Sides)*scale),(int)((size.Height-WebWidgetState.Above)*scale));
        page.StartAsleep().Observe("web-widget-asleep");
    }

    /// <summary>Closes the session of these sites and goes. False when the browser could not do it.</summary>
    internal async Task<bool> Erase(IReadOnlyList<string> sites)
    {
        Prepare();
        bool erased=page is not null&&await page.Erase(sites);
        Finish();
        return erased;
    }

    // --- Opening and closing

    /// <param name="address">Where to take the page, or null to leave it where it was.</param>
    /// <param name="from">The glass whose place it takes, or null to grow from a drop.</param>
    internal void Open(LiquidBackdropCapture? live,Brush material,double edge,string? address=null,GlassHandOver? from=null)
    {
        if(gone)return;
        bool visible=IsVisible;
        if(!TakesOver)from=null;
        bool returns=closing>=0&&!fading;
        closing=-1;fading=false;turn++;
        body.BeginAnimation(OpacityProperty,!visible&&Motion.Level==MotionLevel.Reduced?Motion.FadeFloating(1,0):null);
        if(!visible){growth=ScoutMotion.Enabled?0:1;speed=0;pageBefore=Rect.Empty;focus.Watch(true);ShowFocus();}
        // Asked for again on its way out, it turns round with the speed it had.
        if(visible&&returns)
        {
            if(turning){turnTo=turnEnd;TurnTo(turnEnd.Size,cross:false);}
            else speed=falling;
        }
        Prepare();
        if(!visible)ChooseWelcome(address);
        else if(welcoming&&address is not null){ShowGlass(live,material,edge);Activate();Enter(address);return;}
        if(!welcoming){unasked=false;sizes.MarkOpened(Page.Id);}
        if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;
        ShowGlass(live,material,edge);
        var size=new Size(Width-Room*2,Height-Room*2);
        if(from is not null)TakeOver(from,size);
        else
        {
            Pose(growth);
            if(!visible&&!moved)Follow();
        }
        Show();
        // Closed while it was minimized, showing it is not enough to bring it back.
        if(IsIconic(Handle))ShowWindow(Handle,Restored);
        // Only now does the window have the scale of its screen.
        // Seen, the welcome may have found a song to show and grown.
        if(from is not null)TakeOver(from,welcoming?cover:size);
        else if(!visible){if(moved)KeepOnScreen();else Follow();}
        if(!visible)PlacePage();
        Activate();
        if(welcoming){FocusWelcome();if(growth!=1)StartTicking();else Landed();return;}
        page!.Wake();
        if(address is not null)page.Go(address);
        else if(page.State is WebPageState.Offline or WebPageState.Failed or WebPageState.Refused)page.Retry();else page.Start().Observe("web-widget");
        if(growth!=1)StartTicking();else Landed();
    }

    internal void ShowGlass(LiquidBackdropCapture? live,Brush material,double edge)
    {
        glass.Show(live,material,edge);
        if(live is null)return;
        live.Follow(Handle);
        if(page is not null)live.Follow(page.Handle);
    }

    internal IntPtr PageHandle=>page?.Handle??IntPtr.Zero;

    internal void FollowCapture(LiquidBackdropCapture reading)
    {
        if(gone||Handle==IntPtr.Zero)return;
        reading.Follow(Handle);
        if(page is not null)reading.Follow(page.Handle);
    }

    void Landed(){ShowState();TakeBack();page?.Focus();LoadAhead();}

    void ShowState()
    {
        if(gone||page is null)return;
        frame.ShowState(page.State);
        frame.ShowSignIn(signingIn&&page.State==WebPageState.Ready);
        // On its way out it is seen until the glass closes.
        if(closing>=0)return;
        if(PageBelongs)PosePage();else page.Hide(sleep:false);
    }

    /// <summary>Closes it; the page sleeps behind and is there again at once for a while.</summary>
    internal void Leave(bool atOnce=false)
    {
        if(gone||!IsVisible)return;
        if(!atOnce&&closing>=0)return;
        signingIn=false;
        if(atOnce||Motion.Level==MotionLevel.None){Away();return;}
        if(!Motion.Enabled)
        {
            closing=0;fading=true;
            // The browser cannot fade with the rest.
            page?.Hide(sleep:false);
            int mine=++turn;
            var fade=Motion.FadeFloating(0);
            // Opened again in the meantime, it stays.
            fade.Completed+=(_,_)=>{if(mine==turn&&!gone)Away();};
            body.BeginAnimation(OpacityProperty,fade);
            return;
        }
        if(turning)TurnAway();
        closing=0;closingFrom=growth;
        StartTicking();
    }

    /// <summary>A pinned page only closes with its cross: there Esc is for Scout, which may still be open beside it.</summary>
    void Escape(){if(Pinned)ScoutDismissed?.Invoke();else Leave();}

    void Away()
    {
        StopTicking();DropPicture();EndTurn();
        page?.Hide(sleep:true);
        closing=-1;growth=0;fading=false;turn++;
        body.BeginAnimation(OpacityProperty,null);
        glass.Detach();
        focus.Watch(false);
        ForgetAside();LeaveLarge();
        Hide();
        Slept?.Invoke();
    }

    internal void Finish(){if(!gone)Close();}

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if(gone)return;
        gone=true;
        NetworkChange.NetworkAvailabilityChanged-=OnNetwork;
        StopTicking();StopGliding();glass.Detach();focus.Watch(false);
        page?.Dispose();
        Finished?.Invoke();
    }

    void OnNetwork(object? sender,NetworkAvailabilityEventArgs e)
    {
        if(e.IsAvailable)Dispatcher.BeginInvoke(()=>{if(!gone&&page?.State==WebPageState.Offline)page.Retry();});
    }

    void StartTicking()
    {
        if(ticking||gone)return;
        ticking=true;frames.Reset();
        CompositionTarget.Rendering+=OnFrame;
    }
    void StopTicking()
    {
        if(!ticking)return;
        ticking=false;
        CompositionTarget.Rendering-=OnFrame;
    }

    void OnFrame(object? sender,EventArgs e)
    {
        double dt=frames.Advance(e);
        if(dt<=0)return;
        glass.Advance(dt);
        if(!focus.Settled){focus.Advance(dt);ShowFocus();}
        if(fading){if(glass.Settled&&focus.Settled)StopTicking();return;}
        if(closing>=0)
        {
            closing+=dt/Motion.FloatLeaveSeconds;
            if(closing>=1){Away();return;}
            double was=growth;
            growth=Spring.Leave(closingFrom,speed*Motion.FloatLeaveSeconds,closing);
            falling=(growth-was)/dt;
        }
        else if(growth!=1||!swing.Settled)
        {
            var spring=turning?Spring.Page:Opening;
            if(turning)turned+=dt;
            // Small steps keep the spring exact when a frame is late.
            for(double left=dt;left>0;left-=0.004)
            {
                double step=Math.Min(left,0.004);
                speed+=(spring.Stiffness*(1-growth)-spring.Damping*speed)*step;
                growth+=speed*step;
            }
            if(Math.Abs(1-growth)<0.0008&&Math.Abs(speed)<0.02&&(!turning||turned>=PageArrives&&swing.Settled)){growth=1;speed=0;if(turning)EndTurn();else{Pose(1);glass.Moved();}Landed();return;}
        }
        else if(glass.Settled&&focus.Settled){StopTicking();return;}
        if(turning)swing.Step(dt);
        var before=GlassNow;
        Pose(growth);
        pace=TurnSwing.Pace(before,GlassNow,dt);
        PosePage();
        glass.Moved();
    }

    void ShowFocus(){glass.Presence=GlassPresence.Focused(focus.Value);frame.ContentStrength=focus.Content;}

    /// <summary>From a drop beside the bar to the whole window. The overshoot stays inside the room of the shadow.</summary>
    /// <param name="whole">Of the glass, when the window does not have its size yet.</param>
    void Pose(double t,Size? whole=null)
    {
        if(turning){PoseTurn(t);return;}
        double width=Math.Max(Seed,whole?.Width??Width-Room*2),height=Math.Max(Seed,whole?.Height??Height-Room*2),round=Math.Clamp(t,0,1);
        glass.Width=Math.Min(width+Room/2,Seed+(width-Seed)*t);
        glass.Height=Math.Min(height+Room/2,Seed+(height-Seed)*t);
        glass.HorizontalAlignment=fromRight?HorizontalAlignment.Right:HorizontalAlignment.Left;
        glass.Margin=new Thickness(fromRight?-Room/2:0,0,fromRight?0:-Room/2,-Room/2);
        glass.Radius=Seed/2+(Radius-Seed/2)*round;
        // The frame goes with the glass, whichever side it grows from: nothing of it is seen outside.
        if(t==1)Release();
        else
        {
            pane.Width=glass.Width;pane.Height=glass.Height;pane.Margin=glass.Margin;
            pane.HorizontalAlignment=glass.HorizontalAlignment;pane.VerticalAlignment=VerticalAlignment.Top;
            frame.BeginTurn(cover,cross:false);
        }
        pane.Opacity=Math.Clamp((t-ContentFrom)/(1-ContentFrom),0,1);
        frame.IsHitTestVisible=pane.Opacity>0.5&&closing<0;
    }

    // --- Place and size

    void Follow()
    {
        double scale=VisualTreeHelper.GetDpi(this).DpiScaleX;
        var (corner,right,room)=PlaceFor(new Size((Width-Room*2)*scale,(Height-Room*2)*scale),scale);
        // The place is always on the screen of the bar; the size may be too much for it.
        if(FitScreen(ScreenAt(new Rect(corner,new Size(2,2))),scale))(corner,right,room)=PlaceFor(new Size((Width-Room*2)*scale,(Height-Room*2)*scale),scale);
        if(room.Height<(Height-Room*2)*scale-0.5)Height=Math.Floor(room.Height/scale)+Room*2;
        fromRight=right;
        SetWindowPos(Handle,IntPtr.Zero,(int)Math.Round(corner.X-Room*scale),(int)Math.Round(corner.Y-Room*scale),0,0,NoSize|NoZOrder|NoActivate);
        Pose(growth);
    }

    static Rect ScreenAt(Rect at)
    {
        var area=System.Windows.Forms.Screen.FromRectangle(new((int)at.X,(int)at.Y,Math.Max(1,(int)at.Width),Math.Max(1,(int)at.Height))).WorkingArea;
        return new(area.Left,area.Top,area.Width,area.Height);
    }

    /// <summary>Never larger than its screen. The size the user chose is kept for when there is room. True when it did not fit.</summary>
    bool FitScreen(Rect area,double scale)
    {
        double width=Math.Min(Width,Math.Floor(area.Width/scale)+Room*2),height=Math.Min(Height,Math.Floor(area.Height/scale)+Room*2);
        if(width==Width&&height==Height)return false;
        Width=width;Height=height;
        return true;
    }

    /// <summary>The screens changed, or it opens where the user had left it: whole, and in one that exists.</summary>
    internal void KeepOnScreen()
    {
        if(gone||!IsVisible||closing>=0||WindowState==WindowState.Minimized||PresentationSource.FromVisual(this) is null)return;
        EndTurn();
        if(!moved&&!Pinned){if(!welcoming)FitPageSize();Follow();return;}
        double scale=VisualTreeHelper.GetDpi(this).DpiScaleX;
        var at=GlassBounds;var area=ScreenAt(at);
        FitScreen(area,scale);
        var size=new Size((Width-Room*2)*scale,(Height-Room*2)*scale);
        var corner=BesideBar.Inside(at.TopLeft,size,area);
        if(corner!=at.TopLeft){StopGliding();MoveTo(new(corner.X-Room*scale,corner.Y-Room*scale));}
        if(!ticking)Pose(growth);
    }

    // One that is still loading always has its place, so it loads at its size. Once ready, it is only cropped while the glass moves:
    // it comes on screen when the browser is done, at any moment, and whole it would be seen outside the glass.
    void FitPage(){if(settling)return;if(AtRest||!turning&&!PageBelongs)PlacePage();}

    readonly List<Thumb> grips=[];

    void AddGrip(HorizontalAlignment across,VerticalAlignment down,Cursor cursor,int x,int y)
    {
        var grip=new Thumb
        {
            HorizontalAlignment=across,VerticalAlignment=down,Cursor=cursor,Focusable=false,Opacity=0,
            Width=across==HorizontalAlignment.Stretch?double.NaN:x*y==1?Radius/2:GripSize,Height=down==VerticalAlignment.Stretch?double.NaN:x*y==1?Radius/2:GripSize
        };
        grip.DragDelta+=(_,e)=>
        {
            if(growth!=1||closing>=0)return;
            var area=System.Windows.Forms.Screen.FromHandle(Handle).WorkingArea;
            double scale=VisualTreeHelper.GetDpi(this).DpiScaleX;
            if(x==1)Width=Math.Clamp(Width+e.HorizontalChange,WebWidgetState.LeastWidthOf(Page.Id)+Room*2,Math.Max(WebWidgetState.LeastWidthOf(Page.Id),area.Width/scale)+Room*2);
            if(y==1)Height=Math.Clamp(Height+e.VerticalChange,WebWidgetState.LeastHeight+Room*2,Math.Max(WebWidgetState.LeastHeight,area.Height/scale)+Room*2);
        };
        // Large it is only for now: the size to come back to stays.
        grip.DragCompleted+=(_,_)=>{if(!large)sizes.Keep(Page.Id,Width-Room*2,Height-Room*2);};
        grips.Add(grip);
        body.Children.Add(grip);
    }

    const int ExtendedStyle=-20;
    const nint ToolWindow=0x80;
    const uint NoSize=1,NoZOrder=4,NoActivate=0x10;
    const int Restored=9;
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern bool IsIconic(IntPtr window);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern bool ShowWindow(IntPtr window,int command);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]static extern nint GetWindowLongPtr(IntPtr window,int index);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")]static extern nint SetWindowLongPtr(IntPtr window,int index,nint value);
}
