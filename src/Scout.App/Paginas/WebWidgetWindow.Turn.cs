using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Scout.Core;
using Scout.Glass;
namespace Scout;

/// <summary>The welcome and the page are the same glass: one turns into the other, there and back, and the page is seen
/// through the glass while it grows and shrinks.</summary>
internal sealed partial class WebWidgetWindow
{
    /// <summary>Smaller than this there is nothing of the page to see.</summary>
    const double LeastSeen=8;
    /// <summary>The page is opaque and cannot fade: it takes its place once what was there before has gone.</summary>
    const double PageArrives=WebWidgetFrame.ArriveFrom+WebWidgetFrame.ArriveSeconds;

    bool turning,settling;
    /// <summary>How fast the sides of the glass were moving in the last frame, and what is left of that after it turns round.</summary>
    Swing pace;
    TurnSwing swing;
    /// <summary>The glass that the window keeps when it is still, also while it closes from half way.</summary>
    Rect turnEnd;
    double turned,turnRadius,turnStrength;
    /// <summary>The glass inside the window, which meanwhile has room for both.</summary>
    Rect turnFrom,turnTo;
    /// <summary>Where it started, on the screen.</summary>
    Rect startGlass;
    /// <summary>The place of the page in the last frame, on the screen.</summary>
    Rect pageBefore=Rect.Empty;

    /// <summary>Open, with nothing moving.</summary>
    bool AtRest=>growth==1&&closing<0&&!turning;

    // --- Measures. Inside the window in its own units; on the screen in pixels.

    double Scale=>VisualTreeHelper.GetDpi(this).DpiScaleX;

    /// <summary>The glass as it is drawn now.</summary>
    Rect GlassNow=>turning
        ?new(Room+glass.Margin.Left,Room+glass.Margin.Top,glass.Width,glass.Height)
        :new(fromRight?Width-Room-glass.Width:Room,Room,glass.Width,glass.Height);

    /// <summary>The glass once it is still.</summary>
    Rect GlassAtRest=>turning?turnTo:new(Room,Room,Math.Max(0,Width-Room*2),Math.Max(0,Height-Room*2));

    Rect OnScreen(Rect inside)
    {
        double scale=Scale;var corner=PointToScreen(new Point());
        return new(corner.X+inside.X*scale,corner.Y+inside.Y*scale,inside.Width*scale,inside.Height*scale);
    }

    /// <summary>Where the page goes in a glass on the screen.</summary>
    Rect PageIn(Rect glass)
    {
        double scale=Scale;var around=frame.AroundPage;
        return new(glass.X+around.Left*scale,glass.Y+around.Top*scale,
            Math.Max(0,glass.Width-(around.Left+around.Right)*scale),Math.Max(0,glass.Height-(around.Top+around.Bottom)*scale));
    }

    // --- The page through the glass

    bool PageBelongs=>!welcoming&&page?.State==WebPageState.Ready&&IsVisible&&WindowState!=WindowState.Minimized;

    /// <summary>It takes its final size before it is seen, so it arranges itself only once.</summary>
    void PlacePage()
    {
        if(gone||page is null||welcoming||covered||!IsVisible||WindowState==WindowState.Minimized)return;
        var at=PageIn(OnScreen(GlassAtRest));
        page.Place((int)Math.Round(at.X),(int)Math.Round(at.Y),(int)Math.Round(at.Width),(int)Math.Round(at.Height));
    }

    void Seen()=>PageShown?.Invoke();

    void PosePage()
    {
        if(!PageBelongs||fading||covered)return;
        if(AtRest){PlacePage();page!.Show(Seen);return;}
        if(double.IsNaN(glass.Width)||turning&&turned<PageArrives)return;
        var now=PageIn(OnScreen(GlassNow));var whole=page!.Arranged;
        var seen=now;
        if(closing<0)
        {
            // The browser moves at once and the glass with the next frame: growing, the page would come out of it.
            seen=pageBefore.IsEmpty?Rect.Empty:Rect.Intersect(now,pageBefore);
            pageBefore=now;
        }
        if(seen.IsEmpty||seen.Width<LeastSeen||seen.Height<LeastSeen){page!.Hide(sleep:false);return;}
        page!.Crop((int)Math.Round(seen.X),(int)Math.Round(seen.Y),(int)Math.Round(Math.Min(seen.Width,whole.Width)),(int)Math.Round(Math.Min(seen.Height,whole.Height)));
        page.Show(Seen);
    }

    // --- From one size to another

    /// <summary>Takes the glass from where it is now to another size, and to the place that goes with it.</summary>
    /// <param name="cross">Its content changes too.</param>
    /// <param name="start">On the screen, when it does not start from its own glass.</param>
    void TurnTo(Size size,bool cross,Rect? start=null)
    {
        double scale=Scale;
        var before=start??OnScreen(GlassNow);
        // Another change on the way: what was there goes at once if the content changes too; if not, the icon goes on from where it is.
        if(start is null&&cross)LeaveGuest();
        else if(start is null&&traveller is not null)travelFrom=OnScreen(new(Room+traveller.Margin.Left,Room+traveller.Margin.Top,traveller.Width,traveller.Height));
        var whole=new Size(size.Width*scale,size.Height*scale);
        // Another size needs another place, unless the user chose it.
        var (corner,right,room)=kept is {} back?(back,fromRight,whole):moved?(OnScreen(GlassAtRest).TopLeft,fromRight,whole):PlaceFor(whole,scale);
        // Never larger than its screen, and all of it in sight.
        var area=ScreenAt(new Rect(corner,new Size(2,2)));
        var fits=new Size(Math.Min(size.Width,Math.Floor(area.Width/scale)),Math.Min(size.Height,Math.Floor(area.Height/scale)));
        if(fits!=size)
        {
            size=fits;whole=new(size.Width*scale,size.Height*scale);
            if(!moved&&kept is null)(corner,right,room)=PlaceFor(whole,scale);
        }
        if(room.Height<whole.Height-0.5){size=new(size.Width,Math.Floor(room.Height/scale));whole=new(whole.Width,size.Height*scale);}
        if(moved||kept is not null)corner=BesideBar.Inside(corner,whole,area);
        kept=null;
        // It goes on with the speed it had, which can take it a little past where it was.
        swing=new(start is null&&!AtRest?pace:default);pace=default;
        var after=new Rect(corner,whole);var both=swing.Around(Rect.Union(before,after),scale);
        turnRadius=glass.Radius;turnStrength=pane.Opacity;
        fromRight=right;turning=true;growth=0;speed=0;pageBefore=Rect.Empty;
        startGlass=before;turnFrom=Inside(before);turnTo=turnEnd=Inside(after);
        if(cross)turned=0;
        frame.BeginTurn(cover,cross);
        // Everything is in its place inside before the window changes, and they are seen together.
        Pose(0);
        Span(both);
        glass.Moved();
        StartTicking();

        Rect Inside(Rect screen)=>new(Room+(screen.X-both.X)/scale,Room+(screen.Y-both.Y)/scale,screen.Width/scale,screen.Height/scale);
    }

    // --- From the glass of another window

    /// <summary>What the other glass held, on its way out, and the icon that was pressed, on its way to the header.</summary>
    Border? guest;
    Image? traveller;
    Rect travelFrom;

    /// <summary>Not on screen, and with nowhere of its own to be.</summary>
    internal bool TakesOver=>!gone&&!IsVisible&&!moved&&!Pinned&&ScoutMotion.Enabled;

    void TakeOver(GlassHandOver from,Size size)
    {
        LeaveGuest();
        guest=new Border{ClipToBounds=true,IsHitTestVisible=false,Child=new Image{Source=from.Content,Stretch=Stretch.None,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top}};
        body.Children.Insert(body.Children.IndexOf(pane),guest);
        if(from.IconPicture is not null)
        {
            travelFrom=from.Icon;
            traveller=new Image{Source=from.IconPicture,Stretch=Stretch.Fill,IsHitTestVisible=false,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top};
            RenderOptions.SetBitmapScalingMode(traveller,BitmapScalingMode.HighQuality);
            body.Children.Add(traveller);
            frame.Badge.Opacity=0;
        }
        glass.Radius=from.Radius;turned=0;
        TurnTo(size,cross:false,from.Glass);
    }

    void PoseGuest(Thickness at,double width,double height,double t)
    {
        if(guest is null)return;
        guest.HorizontalAlignment=HorizontalAlignment.Left;guest.VerticalAlignment=VerticalAlignment.Top;
        guest.Margin=at;guest.Width=width;guest.Height=height;
        guest.Opacity=1-Math.Clamp(turned/WebWidgetFrame.LeaveSeconds,0,1);
        pane.Opacity=Math.Clamp((turned-WebWidgetFrame.ArriveFrom)/WebWidgetFrame.ArriveSeconds,0,1);
        if(traveller is null)return;
        // Both ends counted from the glass, which carries the icon while it changes.
        double scale=Scale;var badge=frame.Badge;var home=badge.IsDescendantOf(frame)?badge.TranslatePoint(new Point(),frame):new Point();
        double left=(travelFrom.X-startGlass.X)/scale,top=(travelFrom.Y-startGlass.Y)/scale;
        traveller.Width=travelFrom.Width/scale+(badge.Width-travelFrom.Width/scale)*t;
        traveller.Height=travelFrom.Height/scale+(badge.Height-travelFrom.Height/scale)*t;
        traveller.Margin=new Thickness(at.Left+left+(home.X-left)*t,at.Top+top+(home.Y-top)*t,-Room/2,-Room/2);
    }

    void LeaveGuest()
    {
        if(guest is not null)body.Children.Remove(guest);
        if(traveller is not null)body.Children.Remove(traveller);
        guest=null;traveller=null;
        frame.Badge.ClearValue(OpacityProperty);
    }

    /// <summary>After it has been on screen for a frame.</summary>
    internal void OnceDrawn(Action then)
    {
        int left=3;
        void Count(object? sender,EventArgs e)
        {
            if(--left>0)return;
            CompositionTarget.Rendering-=Count;
            then();
        }
        CompositionTarget.Rendering+=Count;
    }

    /// <summary>The window around a glass on the screen.</summary>
    void Span(Rect screen)
    {
        double room=Room*Scale;
        int left=(int)Math.Round(screen.X-room),top=(int)Math.Round(screen.Y-room);
        SetWindowPos(Handle,IntPtr.Zero,left,top,(int)Math.Round(screen.Width+room*2),(int)Math.Round(screen.Height+room*2),NoZOrder|NoActivate);
    }

    void PoseTurn(double t)
    {
        var off=swing.Now;
        double width=Math.Max(Seed,turnFrom.Width+(turnTo.Width-turnFrom.Width)*t+off.Width),height=Math.Max(Seed,turnFrom.Height+(turnTo.Height-turnFrom.Height)*t+off.Height);
        var at=new Thickness(turnFrom.X+(turnTo.X-turnFrom.X)*t+off.X-Room,turnFrom.Y+(turnTo.Y-turnFrom.Y)*t+off.Y-Room,-Room/2,-Room/2);
        foreach(FrameworkElement piece in new FrameworkElement[]{glass,pane})
        {
            piece.HorizontalAlignment=HorizontalAlignment.Left;piece.VerticalAlignment=VerticalAlignment.Top;
            piece.Width=width;piece.Height=height;piece.Margin=at;
        }
        glass.Radius=turnRadius+(Radius-turnRadius)*Math.Clamp(t,0,1);
        pane.Opacity=Math.Clamp(turnStrength+turned/WebWidgetFrame.ArriveSeconds,0,1)*(closing<0?1:Math.Clamp((t-ContentFrom)/(1-ContentFrom),0,1));
        frame.IsHitTestVisible=t>0.5&&closing<0;
        PoseGuest(at,width,height,t);
        frame.Turn(turned);
    }

    /// <summary>The frame fills the window again.</summary>
    void Release()
    {
        frame.StopTurning();
        foreach(var property in new[]{WidthProperty,HeightProperty,MarginProperty,HorizontalAlignmentProperty,VerticalAlignmentProperty})pane.ClearValue(property);
    }

    /// <summary>Closed half way: it goes back to a drop from the size it has now.</summary>
    void TurnAway()
    {
        var now=GlassNow;
        LeaveGuest();
        swing=new(pace);
        turnTo=now;turnFrom=new(fromRight?now.Right-Seed:now.X,now.Y,Seed,Seed);
        turnRadius=Seed/2;turnStrength=pane.Opacity;turned=0;
        growth=1;speed=0;
    }

    /// <summary>The glass is where it was going, also when it is cut short, and the window goes back to its own size.</summary>
    void EndTurn()
    {
        if(!turning)return;
        var after=OnScreen(turnEnd);var size=turnEnd.Size;
        turning=false;growth=1;speed=0;swing=default;pace=default;
        LeaveGuest();
        Pose(1,size);
        // Until the window has its own size again there is no telling where the page goes.
        settling=true;
        try
        {
            Span(after);
            Width=size.Width+Room*2;Height=size.Height+Room*2;
            UpdateLayout();
        }
        finally{settling=false;}
        FitPage();TakeBack();
        glass.Moved();
    }

    readonly TranslateTransform titleMove=new();
    SpringRun? titleRun;

    /// <summary>The arrows come and go with the page; the title goes to its new place instead of jumping there.</summary>
    /// <param name="from">Where it was seen.</param>
    void SlideTitle(double from)
    {
        if(double.IsNaN(from)||!Motion.Enabled)return;
        UpdateLayout();
        var title=frame.Heading;
        // A movement it was still in the middle of does not count for its new place.
        double way=from-(frame.TitleAt-titleMove.X);
        if(Math.Abs(way)<0.5&&titleRun?.Running!=true){titleMove.X=0;return;}
        title.RenderTransform=titleMove;
        titleRun??=new(x=>titleMove.X=x,near:0.3);
        if(titleRun.Running)titleRun.Shift(way-titleRun.At);
        titleRun.To(0,Spring.Page,way);
        foreach(var arrow in frame.Arrows)
        {
            if(!arrow.IsVisible)continue;
            var fade=Motion.Fade(1,0);fade.FillBehavior=FillBehavior.Stop;
            arrow.BeginAnimation(OpacityProperty,fade);
        }
    }
}
