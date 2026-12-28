using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Glass;
namespace Scout;

/// <summary>The countdown on the screen, also with Scout hidden. It never takes the keyboard. Put down, it stays
/// there; thrown, it goes to the corner or the middle of a side it was sent to; the window is only as big as its glass, so what is behind can be used.</summary>
internal sealed class TimerCapsule : Window
{
    const double Room=12,TravelFrom=6;
    static readonly TimeSpan Touched=TimeSpan.FromSeconds(4);

    readonly Func<Size,double,(Point Corner,double Across)> place;
    readonly GlassPlate glass=new(TimerCapsuleContent.CapsuleHeight/2,slim:true);
    internal Border GlassLayer=>glass.Layer;
    readonly Grid body=new(){Margin=new Thickness(Room),Height=TimerCapsuleContent.CapsuleHeight};
    readonly DispatcherTimer touch=new(){Interval=Touched};
    IslandFrameClock frames;
    /// <summary>Corner of the glass on the screen, in pixels: where it is, and where it is going.</summary>
    Point at,to;
    Drift drift;
    Spring back=Spring.Shape;
    readonly List<(TimeSpan When,Point At)> path=[];
    NativePoint pressed;
    Vector grip;
    double width,open,speed,across=1;
    bool wanted,down,dragging,ticking,gone,leaving;

    internal TimerCapsuleContent Contents{get;}=new();
    internal IntPtr Handle=>new WindowInteropHelper(this).Handle;
    /// <summary>The user let it go here, in pixels, and how much further it was sent.</summary>
    internal event Action<Rect,Vector>? Dropped;
    internal event Action? Finished;

    /// <param name="place">Corner of the glass, in pixels, and how far across the screen it is, from 0 to 1, for a size and a scale.</param>
    internal TimerCapsule(Func<Size,double,(Point Corner,double Across)> place)
    {
        this.place=place;
        Title="Scout";WindowStyle=WindowStyle.None;Background=Brushes.Transparent;ResizeMode=ResizeMode.NoResize;
        ShowInTaskbar=false;ShowActivated=false;Topmost=true;Focusable=false;WindowStartupLocation=WindowStartupLocation.Manual;
        PerPixelAlpha.Prepare(this);
        Resources.MergedDictionaries.Add(ThemePalette.Glass);
        body.SetResourceReference(TextElement.ForegroundProperty,"Ink");
        body.SetResourceReference(TextElement.FontFamilyProperty,"UiFont");
        body.UseLayoutRounding=true;
        body.Children.Add(glass);body.Children.Add(Contents);
        Content=body;
        Cursor=Cursors.Hand;
        glass.Unsettled+=StartTicking;
        touch.Tick+=(_,_)=>{touch.Stop();if(!IsMouseOver)Want(false);};
        MouseEnter+=(_,_)=>Want(true);
        MouseLeave+=(_,_)=>{if(!down&&!touch.IsEnabled)Want(false);};
        MouseLeftButtonDown+=Press;
        MouseMove+=Travel;
        MouseLeftButtonUp+=(_,_)=>Release();
        LostMouseCapture+=(_,_)=>Release();
        DpiChanged+=(_,_)=>Follow(atOnce:true);
    }

    double Scale=>VisualTreeHelper.GetDpi(this).DpiScaleX;
    /// <summary>The glass, in pixels; on its way, where it is going.</summary>
    internal Rect GlassBounds=>new(drift.Moving?to:at,new Size(width*Scale,TimerCapsuleContent.CapsuleHeight*Scale));
    internal bool Leaving=>leaving||gone;

    internal void Open(ScoutTimer timer,bool english,LiquidBackdropCapture? live,Brush material,double edge)
    {
        Contents.Show(timer,english);
        width=Contents.Closed;
        new WindowInteropHelper(this).EnsureHandle();
        ShowGlass(live,material,edge);
        Follow(atOnce:true);
        Show();
        Follow(atOnce:true);
        if(Motion.Level!=MotionLevel.None)body.BeginAnimation(OpacityProperty,Motion.FadeFloating(1,0));
    }

    internal void ShowTime(ScoutTimer timer,bool english)
    {
        double before=Contents.Closed;
        Contents.Show(timer,english);
        if(before==Contents.Closed)return;
        Resize(wanted?Contents.Open:Contents.Closed);
        Follow();
    }

    internal void ShowGlass(LiquidBackdropCapture? live,Brush material,double edge)
    {
        glass.Show(live,material,edge);
        live?.Follow(Handle);
    }

    internal void Leave(bool atOnce=false)
    {
        if(gone||leaving&&!atOnce)return;
        if(atOnce||Motion.Level==MotionLevel.None||!IsVisible){Finish();return;}
        leaving=true;
        Contents.IsHitTestVisible=false;
        var fade=Motion.FadeFloating(0);
        fade.Completed+=(_,_)=>Finish();
        body.BeginAnimation(OpacityProperty,fade);
    }

    void Finish(){if(gone)return;Ended();Close();Finished?.Invoke();}
    void Ended(){gone=true;StopTicking();touch.Stop();glass.Detach();}
    /// <summary>The system can also close it, when the session ends.</summary>
    protected override void OnClosed(EventArgs e){base.OnClosed(e);if(gone)return;Ended();Finished?.Invoke();}

    // --- Opening with the pointer near

    void Want(bool on)
    {
        if(wanted==on||leaving||gone)return;
        wanted=on;
        // The window takes its new size at once, and only then the glass moves inside it.
        if(on)Resize(Contents.Open);
        if(!ScoutMotion.Enabled){open=on?1:0;speed=0;Pose();if(!on)Resize(Contents.Closed);return;}
        StartTicking();
    }

    /// <summary>Against a side, that side stays still; anywhere else it grows to both, so it never leaves the screen.</summary>
    void Resize(double next)
    {
        if(width==next)return;
        double shift=(width-next)*Scale*across;
        width=next;
        at.X+=shift;to.X+=shift;
        Move();Pose();
    }

    void Pose()
    {
        double past=Math.Clamp(open,0,1);
        body.HorizontalAlignment=HorizontalAlignment.Left;
        body.Width=Contents.Closed+(Contents.Open-Contents.Closed)*past;
        body.Margin=new(Room+Math.Max(0,width-body.Width)*across,Room,0,Room);
        glass.Width=Contents.Width=body.Width;
        glass.HorizontalAlignment=Contents.HorizontalAlignment=HorizontalAlignment.Left;
        Contents.Uncover(past);
    }

    // --- In the hand

    void Press(object sender,MouseButtonEventArgs e)
    {
        if(leaving||!GetCursorPos(out pressed))return;
        e.Handled=true;
        down=true;dragging=false;
        CaptureMouse();
    }

    void Travel(object sender,MouseEventArgs e)
    {
        if(!down||!GetCursorPos(out var now))return;
        if(!dragging)
        {
            if(Math.Max(Math.Abs(now.X-pressed.X),Math.Abs(now.Y-pressed.Y))<TravelFrom*Scale)return;
            dragging=true;drift.Stop();glass.Held=true;path.Clear();
            grip=new(pressed.X-at.X,pressed.Y-at.Y);
        }
        at=new(now.X-grip.X,now.Y-grip.Y);
        path.Add((Now,at));
        Move();
    }

    static TimeSpan Now=>System.Diagnostics.Stopwatch.GetElapsedTime(0);

    void Release()
    {
        if(!down)return;
        down=false;
        ReleaseMouseCapture();
        if(dragging)
        {
            dragging=false;glass.Held=false;
            var speed=TimerPlace.Speed(path,Now);
            if(speed.Length>TimerPlace.Fastest*Scale)speed*=TimerPlace.Fastest*Scale/speed.Length;
            // Without animations nothing is on its way, so nothing is thrown either.
            bool thrown=ScoutMotion.Enabled&&speed.Length>TimerPlace.Throw*Scale;
            Dropped?.Invoke(GlassBounds,thrown?speed*TimerPlace.Reach:default);
            Follow();
            back=thrown?Spring.Liquid with{Duration=0.35}:Spring.Shape;
            if(thrown)drift.Push(speed);
            if(!IsMouseOver)Want(false);
            return;
        }
        // A finger does not hover: a tap opens it for a while.
        touch.Stop();touch.Start();Want(true);
    }

    // --- Its place

    /// <summary>To the place it should have now. What is around it may have changed.</summary>
    internal void Follow(bool atOnce=false)
    {
        if(gone||dragging||Handle==IntPtr.Zero)return;
        double scale=Scale;
        // Looked for with its buttons out, so opening never covers anything nor moves it up or down.
        var whole=new Size(Contents.Open*scale,TimerCapsuleContent.CapsuleHeight*scale);
        var (corner,found)=place(whole,scale);
        if(found!=across){across=found;Pose();}
        corner.X+=(whole.Width-width*scale)*across;
        if((drift.Moving?to:at)==corner&&!atOnce)return;
        if(atOnce||!IsVisible||!ScoutMotion.Enabled){drift.Stop();at=to=corner;Pose();Move();return;}
        drift.Leave(corner-(drift.Moving?to:at));to=corner;
        StartTicking();
    }

    void Move()
    {
        if(Handle==IntPtr.Zero)return;
        double scale=Scale,room=Room*scale;
        SetWindowPos(Handle,IntPtr.Zero,(int)Math.Round(at.X-room),(int)Math.Round(at.Y-room),(int)Math.Round(width*scale+2*room),(int)Math.Round(TimerCapsuleContent.CapsuleHeight*scale+2*room),NoZOrder|NoActivate);
        glass.Moved();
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
        double goal=wanted?1:0;
        if(open!=goal)
        {
            for(double rest=dt;rest>0;rest-=0.004)
            {
                double step=Math.Min(rest,0.004);
                speed+=(Spring.Floating.Stiffness*(goal-open)-Spring.Floating.Damping*speed)*step;
                open+=speed*step;
            }
            if(Math.Abs(goal-open)<0.002&&Math.Abs(speed)<0.05){open=goal;speed=0;}
            Pose();
            if(open==0)Resize(Contents.Closed);
            glass.Moved();
        }
        if(drift.Moving&&!dragging)
        {
            drift.Step(dt,back);
            if(!drift.Moving)back=Spring.Shape;
            at=to+drift.Behind;
            Move();
        }
        if(open==goal&&!drift.Moving&&glass.Settled)StopTicking();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if(HwndSource.FromHwnd(Handle) is {} source){PerPixelAlpha.Attach(this,source);PerPixelAlpha.Still(source);}
        // A click works without taking the keyboard from what the user is writing, and it stays out of Alt+Tab.
        SetWindowLongPtr(Handle,ExtendedStyle,GetWindowLongPtr(Handle,ExtendedStyle)|NeverActive|ToolWindow);
    }

    const int ExtendedStyle=-20;
    const nint NeverActive=0x08000000,ToolWindow=0x80;
    const uint NoZOrder=4,NoActivate=0x10;
    [StructLayout(LayoutKind.Sequential)]struct NativePoint{public int X,Y;}
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]static extern bool GetCursorPos(out NativePoint point);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]static extern nint GetWindowLongPtr(IntPtr window,int index);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")]static extern nint SetWindowLongPtr(IntPtr window,int index,nint value);
}
