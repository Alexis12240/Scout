using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Glass;
namespace Scout;

/// <summary>A capsule by the bar with something the user should know. It never takes the keyboard, and it also shows while
/// Scout is hidden, where the bar would be.</summary>
public partial class NoticeWindow : Window
{
    internal const double CapsuleWidth=NoticeContent.CapsuleWidth,CapsuleHeight=62;
    const double ContentFrom=0.6;
    static readonly TimeSpan Reading=TimeSpan.FromSeconds(6);

    readonly Func<double,Point> place;
    readonly GlassPlate glass=new(CapsuleHeight/2,slim:true){HorizontalAlignment=HorizontalAlignment.Right};
    internal Border GlassLayer=>glass.Layer;
    readonly DispatcherTimer leaving=new(){Interval=Reading};
    IslandFrameClock frames;
    Notice notice;
    readonly bool fromLeft;
    double growth,speed,closing=-1,closingFrom;
    Point corner;
    bool ticking,gone,formed;

    internal NoticeContent Said=>Contents;
    internal event Action? Finished;
    /// <summary>The user put it somewhere else, where it stays until it leaves.</summary>
    internal event Action? Dropped;
    /// <summary>Where it rests when it is thrown, in pixels, from where the hand let it go and how much further it was sent.</summary>
    internal Func<Rect,Vector,Point>? Landing;

    /// <param name="place">Corner of the capsule on the screen, in pixels, for a given scale.</param>
    /// <param name="fromLeft">It grows from its left end instead, against that side of the screen.</param>
    internal NoticeWindow(Notice notice,Func<double,Point> place,bool fromLeft=false)
    {
        this.notice=notice;this.place=place;this.fromLeft=fromLeft;
        if(fromLeft)glass.HorizontalAlignment=HorizontalAlignment.Left;
        InitializeComponent();PerPixelAlpha.Prepare(this);
        Resources.MergedDictionaries.Add(ThemePalette.Glass);
        Body.Children.Insert(0,glass);
        glass.Unsettled+=StartTicking;
        Contents.Show(notice);
        leaving.Tick+=(_,_)=>Leave();
        // It waits while the pointer is over it, and starts counting again when it goes.
        MouseEnter+=(_,_)=>leaving.Stop();
        MouseLeave+=(_,_)=>{if(!this.notice.Stays&&closing<0)leaving.Start();};
        DpiChanged+=(_,_)=>Follow();
        MouseLeftButtonDown+=Press;
        MouseMove+=Travel;
        MouseLeftButtonUp+=(_,_)=>Release(meant:true);
        LostMouseCapture+=(_,_)=>Release(meant:false);
    }

    internal IntPtr Handle=>new WindowInteropHelper(this).Handle;

    internal void Update(Notice next){if(next==notice)return;notice=next;Contents.Show(next);if(!next.Stays&&closing<0&&!IsMouseOver){leaving.Stop();leaving.Start();}}

    internal void Open(LiquidBackdropCapture? live,Brush material,double edge)
    {
        growth=ScoutMotion.Enabled?0:1;
        Pose(growth);
        new WindowInteropHelper(this).EnsureHandle();
        ShowGlass(live,material,edge);
        Follow();
        Show();
        Follow();
        if(growth<1)StartTicking();
        else if(Motion.Level==MotionLevel.Reduced)Body.BeginAnimation(OpacityProperty,Motion.FadeFloating(1,0));
        if(!notice.Stays)leaving.Start();
        UIElementAutomationPeer.CreatePeerForElement(Contents)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    internal void ShowGlass(LiquidBackdropCapture? live,Brush material,double edge)
    {
        glass.Show(live,material,edge);
        live?.Follow(Handle);
    }

    internal void Leave(bool atOnce=false)
    {
        leaving.Stop();
        if(gone)return;
        if(atOnce||Motion.Level==MotionLevel.None||!IsVisible){Finish();return;}
        if(closing>=0)return;
        if(!ScoutMotion.Enabled)
        {
            closing=0;
            Contents.IsHitTestVisible=false;
            var fade=Motion.FadeFloating(0);
            fade.Completed+=(_,_)=>Finish();
            Body.BeginAnimation(OpacityProperty,fade);
            return;
        }
        closing=0;closingFrom=growth;
        StartTicking();
    }

    void Finish()
    {
        if(gone)return;
        gone=true;
        StopTicking();leaving.Stop();glass.Detach();
        Close();
        Finished?.Invoke();
    }

    /// <summary>The system can also close it, when the session ends.</summary>
    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if(gone)return;
        gone=true;
        StopTicking();leaving.Stop();glass.Detach();
        Finished?.Invoke();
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
        if(closing>=0&&!ScoutMotion.Enabled){if(glass.Settled)StopTicking();return;}
        if(closing>=0)
        {
            closing+=dt/Motion.FloatLeaveSeconds;
            if(closing>=1){Finish();return;}
            growth=Spring.Leave(closingFrom,speed*Motion.FloatLeaveSeconds,closing);
        }
        else if(growth!=1)
        {
            for(double left=dt;left>0;left-=0.004)
            {
                double step=Math.Min(left,0.004);
                speed+=(Spring.Floating.Stiffness*(1-growth)-Spring.Floating.Damping*speed)*step;
                growth+=speed*step;
            }
            if(Math.Abs(1-growth)<0.0008&&Math.Abs(speed)<0.02){growth=1;speed=0;}
        }
        else if(glass.Settled&&!drift.Moving){StopTicking();return;}
        if(drift.Moving)Travel(dt);
        Pose(growth);
        // The glass forms the icon as it comes into sight.
        if(!formed&&closing<0&&growth>ContentFrom){formed=true;if(Contents.Check is {} check)CheckTrace.Draw(check);else IconBend.Appear(Contents.Drawing);}
        glass.Moved();
    }

    /// <summary>From a drop at its right end, where the icons of the bar are, to the whole capsule.</summary>
    void Pose(double t)
    {
        double size=CapsuleHeight*Math.Clamp(0.7+0.3*t,0,1);
        // Past its size it would leave the window, so the overshoot stays inside the margin of the shadow.
        glass.Width=Math.Max(size,Math.Min(CapsuleWidth+4,CapsuleHeight+(CapsuleWidth-CapsuleHeight)*t));
        glass.Height=size;
        glass.Margin=fromLeft?new Thickness(0,0,-4,0):new Thickness(-4,0,0,0);
        glass.Radius=size/2;
        Contents.Opacity=Math.Clamp((t-ContentFrom)/(1-ContentFrom),0,1);
        Contents.IsHitTestVisible=Contents.Opacity>0.5&&closing<0;
    }

    /// <summary>The whole capsule on the screen, in pixels, where it is going to be, also while it grows or moves.</summary>
    internal Rect GlassBounds
    {
        get
        {
            if(gone||closing>=0||!IsVisible)return Rect.Empty;
            double scale=VisualTreeHelper.GetDpi(this).DpiScaleX;
            return new(corner,new Size(CapsuleWidth*scale,CapsuleHeight*scale));
        }
    }

    Drift drift;

    /// <summary>Back to its place by the bar, unless the user put it somewhere else.</summary>
    /// <param name="glide">What is around it changed: it travels there. Without it, it goes along with the bar.</param>
    internal void Follow(bool glide=false)
    {
        if(gone||closing>=0||down||moved||Handle==IntPtr.Zero)return;
        var next=place(Scale);
        if(glide&&IsVisible&&ScoutMotion.Enabled&&next!=corner)
        {
            drift.Leave(next-corner);StartTicking();
        }
        corner=next;
        Move();
    }

    double Scale=>VisualTreeHelper.GetDpi(this).DpiScaleX;

    void Move()
    {
        double margin=Body.Margin.Left*Scale;var at=corner+drift.Behind;
        SetWindowPos(Handle,IntPtr.Zero,(int)Math.Round(at.X-margin),(int)Math.Round(at.Y-margin),0,0,NoSize|NoZOrder|NoActivate);
        glass.Moved();
    }

    void Travel(double dt)
    {
        drift.Step(dt,back);
        if(!drift.Moving)back=Spring.Floating;
        Move();
    }

    // --- In the hand

    const double TravelFrom=6;
    NativePoint pressed;
    Vector grip;
    bool down,moved,caught;
    readonly List<(TimeSpan When,Point At)> path=[];
    Spring back=Spring.Floating;

    void Press(object sender,MouseButtonEventArgs e)
    {
        if(gone||closing>=0||!GetCursorPos(out pressed))return;
        e.Handled=true;
        CaptureMouse();
        // Taken while it travels, it stops in the hand, and that is all that touch was for.
        caught=drift.Moving;
        corner+=drift.Behind;drift.Stop();Move();
        grip=new(pressed.X-corner.X,pressed.Y-corner.Y);
        down=true;dragging=false;path.Clear();
    }

    bool dragging;
    void Travel(object sender,MouseEventArgs e)
    {
        if(!down||!GetCursorPos(out var now))return;
        if(!dragging&&Math.Max(Math.Abs(now.X-pressed.X),Math.Abs(now.Y-pressed.Y))<TravelFrom*Scale)return;
        dragging=true;
        corner=new(now.X-grip.X,now.Y-grip.Y);
        path.Add((Now,corner));
        Move();
    }

    static TimeSpan Now=>System.Diagnostics.Stopwatch.GetElapsedTime(0);

    /// <param name="meant">The button was let go, and not something else that took the pointer.</param>
    void Release(bool meant)
    {
        if(!down)return;
        down=false;
        ReleaseMouseCapture();
        if(dragging)LetGo(corner,TimerPlace.Speed(path,Now));
        else if(meant&&!caught)Contents.Touch();
        else Follow();
    }

    /// <summary>Put down, it stays there. Thrown, it goes to the side it was sent to, as the timer does.</summary>
    /// <param name="speed">Of the hand, in pixels a second.</param>
    internal void LetGo(Point at,Vector speed)
    {
        if(speed.Length>TimerPlace.Fastest*Scale)speed*=TimerPlace.Fastest*Scale/speed.Length;
        // Without animations nothing is on its way, so nothing is thrown either.
        if(Landing is null||!ScoutMotion.Enabled||speed.Length<=TimerPlace.Throw*Scale){DropAt(at);return;}
        dragging=false;moved=true;
        corner=Landing(new(at,new Size(CapsuleWidth*Scale,CapsuleHeight*Scale)),speed*TimerPlace.Reach);
        drift.Stop();drift.Leave(corner-at);drift.Push(speed);
        back=Spring.Liquid with{Duration=0.35};
        Move();StartTicking();
        // It went away from under the pointer, and there it can be read before it leaves.
        if(!notice.Stays){leaving.Stop();leaving.Start();}
        Dropped?.Invoke();
    }

    /// <summary>It stays where the user leaves it, whole on that screen.</summary>
    internal void DropAt(Point at)
    {
        dragging=false;moved=true;
        double width=CapsuleWidth*Scale,height=CapsuleHeight*Scale;
        var area=System.Windows.Forms.Screen.FromPoint(new((int)(at.X+width/2),(int)(at.Y+height/2))).WorkingArea;
        corner=new(Math.Clamp(at.X,area.Left,Math.Max(area.Left,area.Right-width)),Math.Clamp(at.Y,area.Top,Math.Max(area.Top,area.Bottom-height)));
        drift.Stop();Move();
        Dropped?.Invoke();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if(HwndSource.FromHwnd(Handle) is {} source){PerPixelAlpha.Attach(this,source);PerPixelAlpha.Still(source);}
        // A click works without taking the keyboard from what the user is writing, and it stays out of Alt+Tab.
        SetWindowLongPtr(Handle,ExtendedStyle,GetWindowLongPtr(Handle,ExtendedStyle)|NeverActive|ToolWindow);
    }

    [StructLayout(LayoutKind.Sequential)]struct NativePoint{internal int X,Y;}
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]static extern bool GetCursorPos(out NativePoint point);
    const int ExtendedStyle=-20;
    const nint NeverActive=0x08000000,ToolWindow=0x80;
    const uint NoSize=1,NoZOrder=4,NoActivate=0x10;
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]static extern nint GetWindowLongPtr(IntPtr window,int index);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")]static extern nint SetWindowLongPtr(IntPtr window,int index,nint value);
}
