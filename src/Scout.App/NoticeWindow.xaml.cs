using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Glass;
namespace Scout;

/// <summary>A capsule by the bar with something the user should know. It never takes the keyboard, and it also shows while
/// Scout is hidden, where the bar would be.</summary>
public partial class NoticeWindow : Window
{
    internal const double CapsuleWidth=349,CapsuleHeight=62;
    const double Stiffness=320,Damping=26.7,CloseSeconds=0.16,ContentFrom=0.6;
    static readonly TimeSpan Reading=TimeSpan.FromSeconds(6);

    readonly Func<double,Point> place;
    readonly LiquidLegibility legibility;
    readonly DispatcherTimer leaving=new(){Interval=Reading};
    LiquidBackdropCapture? backdrop;
    IslandFrameClock frames;
    Notice notice;
    double growth,speed,closing=-1,closingFrom;
    bool ticking,gone;

    internal NoticeContent Said=>Contents;
    internal event Action? Finished;

    /// <param name="place">Corner of the capsule on the screen, in pixels, for a given scale.</param>
    internal NoticeWindow(Notice notice,Func<double,Point> place)
    {
        this.notice=notice;this.place=place;
        InitializeComponent();
        Resources.MergedDictionaries.Add(ThemePalette.Glass);
        legibility=new(Tint,Shadow,slim:true);
        Contents.Show(notice);
        LensMask.SizeChanged+=(_,_)=>ClipLens();
        leaving.Tick+=(_,_)=>Leave();
        // It waits while the pointer is over it, and starts counting again when it goes.
        MouseEnter+=(_,_)=>leaving.Stop();
        MouseLeave+=(_,_)=>{if(!this.notice.Stays&&closing<0)leaving.Start();};
        DpiChanged+=(_,_)=>Follow();
    }

    internal IntPtr Handle=>new WindowInteropHelper(this).Handle;

    internal void Update(Notice next){if(next==notice)return;notice=next;Contents.Show(next);}

    internal void Open(LiquidBackdropCapture? live,Brush tint,bool frosted,double edge)
    {
        growth=ScoutMotion.Enabled?0:1;
        Pose(growth);
        new WindowInteropHelper(this).EnsureHandle();
        ShowGlass(live,tint,frosted,edge);
        Follow();
        Show();
        Follow();
        if(growth<1)StartTicking();
        if(!notice.Stays)leaving.Start();
        UIElementAutomationPeer.CreatePeerForElement(Contents)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    internal void ShowGlass(LiquidBackdropCapture? live,Brush tint,bool frosted,double edge)
    {
        Tint.Background=tint;
        Tint.BorderBrush=LiquidBrushes.CreateGlassBorder();
        Tint.BorderThickness=new Thickness(LiquidBrushes.IsHighContrast?1:0);
        Rim.Show(edge);
        var muted=ThemePalette.OnGlass("Muted") is SolidColorBrush brush?(Color)brush.GetAnimationBaseValue(SolidColorBrush.ColorProperty):Colors.Gray;
        legibility.SetBaseline(frosted||LiquidBrushes.IsHighContrast?null:tint,true,muted);
        if(!ReferenceEquals(backdrop,live))
        {
            Detach();
            backdrop=live;
            if(live is not null){live.AttachSurface(Lens);live.BackdropSampled+=OnSampled;}
        }
        Lens.Visibility=live is null?Visibility.Collapsed:Visibility.Visible;
        live?.Follow(Handle);
    }

    void Detach()
    {
        if(backdrop is null)return;
        backdrop.BackdropSampled-=OnSampled;
        backdrop.DetachSurface(Lens);
        backdrop=null;
    }

    void OnSampled(Border lens,BackdropSample sample)
    {
        if(!ReferenceEquals(lens,Lens))return;
        legibility.Observe(sample);
        if(!legibility.Settled)StartTicking();
    }

    internal void Leave(bool atOnce=false)
    {
        leaving.Stop();
        if(gone)return;
        if(atOnce||!ScoutMotion.Enabled||!IsVisible){Finish();return;}
        if(closing>=0)return;
        closing=0;closingFrom=Math.Clamp(growth,0,1);
        StartTicking();
    }

    void Finish()
    {
        if(gone)return;
        gone=true;
        StopTicking();leaving.Stop();Detach();
        Close();
        Finished?.Invoke();
    }

    /// <summary>The system can also close it, when the session ends.</summary>
    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if(gone)return;
        gone=true;
        StopTicking();leaving.Stop();Detach();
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
        if(!legibility.Settled)legibility.Advance(dt,ScoutMotion.Enabled);
        if(closing>=0)
        {
            closing+=dt/CloseSeconds;
            if(closing>=1){Finish();return;}
            growth=closingFrom*(1-closing*closing);
        }
        else if(growth!=1)
        {
            for(double left=dt;left>0;left-=0.004)
            {
                double step=Math.Min(left,0.004);
                speed+=(Stiffness*(1-growth)-Damping*speed)*step;
                growth+=speed*step;
            }
            if(Math.Abs(1-growth)<0.0008&&Math.Abs(speed)<0.02){growth=1;speed=0;}
        }
        else if(legibility.Settled){StopTicking();return;}
        Pose(growth);
        backdrop?.UpdateCrops();
    }

    /// <summary>From a drop at its right end, where the icons of the bar are, to the whole capsule.</summary>
    void Pose(double t)
    {
        double size=CapsuleHeight*Math.Clamp(0.7+0.3*t,0,1);
        // Past its size it would leave the window, so the overshoot stays inside the margin of the shadow.
        Glass.Width=Math.Max(size,Math.Min(CapsuleWidth+4,CapsuleHeight+(CapsuleWidth-CapsuleHeight)*t));
        Glass.Height=size;
        Glass.Margin=new Thickness(-4,0,0,0);
        double radius=size/2;
        if(Tint.CornerRadius.TopLeft!=radius)
        {
            Lens.CornerRadius=Tint.CornerRadius=new CornerRadius(radius);
            Shadow.Radius=Rim.Radius=radius;
            Shadow.InvalidateVisual();Rim.InvalidateVisual();
            ClipLens();
        }
        Contents.Opacity=Math.Clamp((t-ContentFrom)/(1-ContentFrom),0,1);
        Contents.IsHitTestVisible=Contents.Opacity>0.5&&closing<0;
    }

    void ClipLens()
    {
        var clip=new RectangleGeometry(new Rect(LensMask.RenderSize),Tint.CornerRadius.TopLeft,Tint.CornerRadius.TopLeft);
        clip.Freeze();
        LensMask.Clip=clip;
    }

    /// <summary>Back to its place by the bar.</summary>
    internal void Follow()
    {
        if(gone||Handle==IntPtr.Zero)return;
        double scale=VisualTreeHelper.GetDpi(this).DpiScaleX;
        var corner=place(scale);
        double margin=Body.Margin.Left*scale;
        SetWindowPos(Handle,IntPtr.Zero,(int)Math.Round(corner.X-margin),(int)Math.Round(corner.Y-margin),0,0,NoSize|NoZOrder|NoActivate);
        backdrop?.UpdateCrops();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // A click works without taking the keyboard from what the user is writing, and it stays out of Alt+Tab.
        SetWindowLongPtr(Handle,ExtendedStyle,GetWindowLongPtr(Handle,ExtendedStyle)|NeverActive|ToolWindow);
    }

    const int ExtendedStyle=-20;
    const nint NeverActive=0x08000000,ToolWindow=0x80;
    const uint NoSize=1,NoZOrder=4,NoActivate=0x10;
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]static extern nint GetWindowLongPtr(IntPtr window,int index);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")]static extern nint SetWindowLongPtr(IntPtr window,int index,nint value);
}
