using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Glass;
namespace Scout;

/// <summary>The glass around the widgets, beside the bar. It has a window of its own, yet it reads the same live desktop as
/// the launcher.</summary>
public partial class WidgetsPanel : Popup
{
    internal const double Gap=LiquidIslandMotion.Gap,PanelWidth=400;
    const double RestRadius=30,SeedRadius=16,SeedSize=44,SeedTop=15;
    // It leaves faster than it comes, without a bounce.
    const double ContentFrom=0.6;

    readonly MainWindow owner;
    readonly LiquidLegibility legibility;
    readonly DispatcherTimer clock=new(){Interval=TimeSpan.FromSeconds(1)};
    /// <summary>Asked for once a second while it is open: a task moves on its own.</summary>
    readonly Func<ScoutTask?> task;
    readonly ScoutTimer timer;
    readonly Func<bool> timed;
    readonly GlassLayers layers;
    readonly FocusFade focus=new();
    LiquidBackdropCapture? backdrop;
    IslandFrameClock frames;
    double growth,speed,closing=-1,closingFrom;
    Spring opening;
    bool ticking,toTheLeft;

    internal event Action? Finished;
    internal WidgetsContent Widgets=>Contents;
    internal bool Leaving=>closing>=0;

    internal WidgetsPanel(MainWindow owner,Func<ScoutTask?> task,ScoutTimer timer,Func<bool> timed)
    {
        this.owner=owner;this.task=task;this.timer=timer;this.timed=timed;
        InitializeComponent();PerPixelAlpha.Prepare(this,Body);
        // The bar is black at the top with either theme, and so is this.
        Resources.MergedDictionaries.Add(ThemePalette.Glass);
        PlacementTarget=owner;CustomPopupPlacementCallback=Place;
        legibility=new(Tint,Shadow,rim:Rim){Cards=true};
        layers=new(Lens);
        focus.Unsettled+=()=>{if(closing<0)StartTicking();};focus.Jumped+=ShowFocus;
        LensMask.SizeChanged+=(_,_)=>ClipLens();
        Contents.SizeChanged+=(_,_)=>{if(!ticking)Pose(growth);};
        clock.Tick+=(_,_)=>Refresh();
        Contents.CloseRequested+=()=>Leave();
        // After a click in here the keyboard is here too, and the launcher does not hear it.
        Body.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape&&!Leaving){e.Handled=true;Leave();}};
        _=new SmoothScroll(Scroller);
        Opened+=(_,_)=>FollowCapture();
    }

    internal void Refresh(){Contents.ShowTask(task(),ScoutMotion.Enabled);Contents.ShowTimer(timed()?timer:null);}

    // --- Opening and closing

    internal void Open(LiquidBackdropCapture? live,Brush tint,bool frosted,double edge)
    {
        ShowGlass(live,tint,frosted,edge);
        Refresh();
        var screen=System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(owner).Handle).WorkingArea;
        Scroller.MaxHeight=Math.Max(SeedSize*4,screen.Height/VisualTreeHelper.GetDpi(owner).DpiScaleY-2*Body.Margin.Top);
        Contents.Measure(new Size(PanelWidth,double.PositiveInfinity));
        growth=ScoutMotion.Enabled?0:1;speed=0;closing=-1;
        focus.Watch(true);ShowFocus();
        opening=owner.WidgetSpring;
        IsOpen=true;
        clock.Start();
        if(growth<1)StartTicking();
        else if(Motion.Level==MotionLevel.Reduced)Body.BeginAnimation(UIElement.OpacityProperty,Motion.FadeFloating(1,0));
    }

    /// <summary>The same material as the bar over its whole height; the tint goes up where the desktop is too bright for the text.</summary>
    internal void ShowGlass(LiquidBackdropCapture? live,Brush tint,bool frosted,double edge)
    {
        Tint.Background=tint;
        Tint.BorderBrush=LiquidBrushes.CreateGlassBorder();
        Tint.BorderThickness=new Thickness(LiquidBrushes.IsHighContrast?2:0);
        Rim.Flat=frosted;Rim.Show(edge);
        var muted=ThemePalette.OnGlass("Muted") is SolidColorBrush brush?(Color)brush.GetAnimationBaseValue(SolidColorBrush.ColorProperty):Colors.Gray;
        legibility.SetBaseline(frosted||LiquidBrushes.IsHighContrast?null:tint,true,muted);
        if(!ReferenceEquals(backdrop,live))
        {
            backdrop?.DetachSurface(Lens);
            backdrop=live;
            backdrop?.AttachSurface(layers);
        }
        Lens.Visibility=live is null?Visibility.Collapsed:Visibility.Visible;
    }

    internal void Leave(bool atOnce=false)
    {
        if(!IsOpen)return;
        if(atOnce||Motion.Level==MotionLevel.None){Finish();return;}
        if(closing>=0)return;
        if(!Motion.Enabled)
        {
            closing=0;StopTicking();
            Contents.IsHitTestVisible=false;
            var fade=Motion.FadeFloating(0);
            fade.Completed+=(_,_)=>{if(closing>=0)Finish();};
            Body.BeginAnimation(UIElement.OpacityProperty,fade);
            return;
        }
        closing=0;closingFrom=growth;
        StartTicking();
    }

    /// <summary>Another glass is already taking its place, with the live desktop.</summary>
    internal bool HandedOver{get;private set;}

    /// <summary>The glass of a page takes its place: what that needs to start from here. The panel stays, without its icon and
    /// without answering, until the other one is on screen. Null when there is nothing whole to take.</summary>
    internal GlassHandOver? HandOver(string page)
    {
        if(!IsOpen||closing>=0||growth<ContentFrom||!Motion.Enabled||PresentationSource.FromVisual(Body) is null)return null;
        // The icon of a page may have just arrived, and the row that was pressed is new: it is taken in its place.
        Body.UpdateLayout();
        // On a slow start it has grown by the clock and has not been laid out yet.
        if(Scroller.ActualWidth<=0||Scroller.ActualHeight<=0||Glass.ActualWidth<=0||Glass.ActualHeight<=0)return null;
        double scale=VisualTreeHelper.GetDpi(Body).DpiScaleX;
        Rect icon=Rect.Empty;ImageSource? picture=null;
        if(Contents.ShortcutOf(page) is {IsVisible:true,ActualWidth:>0,ActualHeight:>0} button)
        {
            var at=new Rect(button.TranslatePoint(new Point(),Scroller),button.RenderSize);
            if(new Rect(Scroller.RenderSize).Contains(at))
            {
                icon=OnScreen(button);
                picture=GlassHandOver.Picture(button,scale);
                button.Opacity=0;
            }
        }
        Contents.IsHitTestVisible=false;
        HandedOver=true;
        return new(OnScreen(Glass),Tint.CornerRadius.TopLeft,GlassHandOver.Picture(Scroller,scale),icon,picture);

        static Rect OnScreen(FrameworkElement one)=>new(one.PointToScreen(new Point()),one.PointToScreen(new Point(one.ActualWidth,one.ActualHeight)));
    }

    void Finish()
    {
        StopTicking();clock.Stop();closing=-1;focus.Watch(false);
        backdrop?.DetachSurface(Lens);backdrop=null;
        IsOpen=false;
        Finished?.Invoke();
    }

    void StartTicking()
    {
        if(ticking)return;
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
        if(!focus.Settled){focus.Advance(dt);ShowFocus();}
        if(closing>=0)
        {
            closing+=dt/Motion.FloatLeaveSeconds;
            if(closing>=1){Finish();return;}
            growth=Spring.Leave(closingFrom,speed*Motion.FloatLeaveSeconds,closing);
        }
        else
        {
            // Small steps keep the spring exact when a frame is late.
            for(double left=dt;left>0;left-=0.004)
            {
                double step=Math.Min(left,0.004);
                speed+=(opening.Stiffness*(1-growth)-opening.Damping*speed)*step;
                growth+=speed*step;
            }
            if(Math.Abs(1-growth)<0.0008&&Math.Abs(speed)<0.02){growth=1;speed=0;if(focus.Settled)StopTicking();}
        }
        Pose(growth);
        backdrop?.UpdateCrops();
    }

    /// <summary>With another application in use, the glass and what it holds step back like the bar does.</summary>
    void ShowFocus()
    {
        var presence=GlassPresence.Focused(focus.Value);
        layers.Presence=presence;Rim.Light=presence.Light;Shadow.Presence=presence.Shadow;
        Pose(growth);
    }

    /// <summary>From a drop beside the bar to the whole panel.</summary>
    void Pose(double t)
    {
        double height=Math.Clamp(Contents.DesiredSize.Height,SeedSize,Scroller.MaxHeight),round=Math.Clamp(t,0,1);
        Glass.Width=SeedSize+(PanelWidth-SeedSize)*t;
        Glass.Height=SeedSize+(height-SeedSize)*t;
        Glass.HorizontalAlignment=toTheLeft?HorizontalAlignment.Right:HorizontalAlignment.Left;
        Glass.Margin=new Thickness(0,SeedTop*(1-round),0,0);
        double radius=SeedRadius+(RestRadius-SeedRadius)*round;
        if(Tint.CornerRadius.TopLeft!=radius)
        {
            Lens.CornerRadius=Tint.CornerRadius=new CornerRadius(radius);
            Shadow.Radius=Rim.Radius=radius;
            Shadow.InvalidateVisual();Rim.InvalidateVisual();
            ClipLens();
        }
        double seen=Math.Clamp((t-ContentFrom)/(1-ContentFrom),0,1);
        Contents.Opacity=seen*focus.Content;
        Contents.IsHitTestVisible=seen>0.5&&closing<0;
    }

    void ClipLens()
    {
        var clip=new RectangleGeometry(new Rect(LensMask.RenderSize),Tint.CornerRadius.TopLeft,Tint.CornerRadius.TopLeft);
        clip.Freeze();
        LensMask.Clip=clip;
    }

    /// <summary>Keeps the panel beside the bar while the launcher moves.</summary>
    internal void Follow()
    {
        if(!IsOpen)return;
        // Any change of offset makes an open popup ask for its place.
        HorizontalOffset=HorizontalOffset==0?0.01:0;
        backdrop?.UpdateCrops();
    }

    /// <summary>The whole panel on the screen, in pixels, also while it grows.</summary>
    internal Rect GlassBounds
    {
        get
        {
            if(!IsOpen||Leaving||HandedOver||PresentationSource.FromVisual(Body) is null)return Rect.Empty;
            double height=Math.Clamp(Contents.DesiredSize.Height,SeedSize,Scroller.MaxHeight);
            return new(Body.PointToScreen(new Point()),Body.PointToScreen(new Point(Body.ActualWidth,height)));
        }
    }

    internal IntPtr Handle=>PresentationSource.FromVisual(Body) is HwndSource window?window.Handle:IntPtr.Zero;
    internal void FollowCapture(){if(Handle!=IntPtr.Zero)owner.FollowCapture(Handle);}

    CustomPopupPlacement[] Place(Size popup,Size target,Point offset)
    {
        if(owner.ActualWidth<=0)return [];
        // The sizes come in screen pixels. The point is the corner of the popup's window, which has a transparent margin
        // around the glass; its size comes without that margin.
        double scale=target.Width/owner.ActualWidth,margin=Body.Margin.Left;
        var bar=owner.BarBounds;
        var origin=owner.PointToScreen(new Point());
        var area=System.Windows.Forms.Screen.FromPoint(new((int)(origin.X+target.Width/2),(int)(origin.Y+bar.Top*scale))).WorkingArea;
        double inside=margin*scale;
        var onScreen=new Rect(origin.X+bar.X*scale,origin.Y+bar.Y*scale,bar.Width*scale,bar.Height*scale);
        var (corner,fromRight)=BesideBar.Place(onScreen,popup,new Rect(area.Left,area.Top,area.Width,area.Height),Gap*scale,owner.PinnedPages());
        if(fromRight!=toTheLeft){toTheLeft=fromRight;Glass.HorizontalAlignment=toTheLeft?HorizontalAlignment.Right:HorizontalAlignment.Left;}
        return [new(new Point(corner.X-origin.X-inside,corner.Y-origin.Y-inside),PopupPrimaryAxis.None)];
    }

    internal void Observe(Border lens,BackdropSample sample){if(ReferenceEquals(lens,Lens))legibility.Observe(sample);}
    internal bool Settled=>legibility.Settled;
    internal event Action? Unsettled{add=>legibility.Unsettled+=value;remove=>legibility.Unsettled-=value;}
    internal void HoldTint(bool held)=>legibility.Held=held;
    internal void AdvanceLegibility(double elapsed,bool animate)=>legibility.Advance(elapsed,animate);
}
