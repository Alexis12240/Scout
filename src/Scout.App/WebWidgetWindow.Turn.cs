using System;
using System.Windows;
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

    bool turning;
    double turned,turnRadius,turnStrength;
    /// <summary>The glass inside the window, which meanwhile has room for both.</summary>
    Rect turnFrom,turnTo;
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
        if(gone||page is null||welcoming||!IsVisible||WindowState==WindowState.Minimized)return;
        var at=PageIn(OnScreen(GlassAtRest));
        page.Place((int)Math.Round(at.X),(int)Math.Round(at.Y),(int)Math.Round(at.Width),(int)Math.Round(at.Height));
    }

    void PosePage()
    {
        if(!PageBelongs||fading)return;
        if(AtRest){PlacePage();page!.Show();return;}
        if(double.IsNaN(glass.Width)||turning&&turned<PageArrives)return;
        var now=PageIn(OnScreen(GlassNow));var whole=PageIn(OnScreen(GlassAtRest));
        var seen=now;
        if(closing<0)
        {
            // The browser moves at once and the glass with the next frame: growing, the page would come out of it.
            seen=pageBefore.IsEmpty?Rect.Empty:Rect.Intersect(now,pageBefore);
            pageBefore=now;
        }
        if(seen.IsEmpty||seen.Width<LeastSeen||seen.Height<LeastSeen){page!.Hide(sleep:false);return;}
        page!.Crop((int)Math.Round(seen.X),(int)Math.Round(seen.Y),(int)Math.Round(Math.Min(seen.Width,whole.Width)),(int)Math.Round(Math.Min(seen.Height,whole.Height)));
        page.Show();
    }

    // --- From one size to another

    /// <summary>Takes the glass from where it is now to another size, and to the place that goes with it.</summary>
    /// <param name="cross">Its content changes too.</param>
    void TurnTo(Size size,bool cross)
    {
        double scale=Scale;
        var before=OnScreen(GlassNow);
        var whole=new Size(size.Width*scale,size.Height*scale);
        var corner=OnScreen(GlassAtRest).TopLeft;bool right=fromRight;
        // Another size needs another place, unless the user chose it.
        if(!moved)(corner,right)=place(whole,scale);
        var after=new Rect(corner,whole);var both=Rect.Union(before,after);
        turnRadius=glass.Radius;turnStrength=pane.Opacity;
        fromRight=right;turning=true;growth=0;speed=0;pageBefore=Rect.Empty;
        turnFrom=Inside(before);turnTo=Inside(after);
        if(cross)turned=0;
        frame.BeginTurn(cover,cross);
        // Everything is in its place inside before the window changes, and they are seen together.
        Pose(0);
        Span(both);
        glass.Moved();
        StartTicking();

        Rect Inside(Rect screen)=>new(Room+(screen.X-both.X)/scale,Room+(screen.Y-both.Y)/scale,screen.Width/scale,screen.Height/scale);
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
        double width=Math.Max(Seed,turnFrom.Width+(turnTo.Width-turnFrom.Width)*t),height=Math.Max(Seed,turnFrom.Height+(turnTo.Height-turnFrom.Height)*t);
        var at=new Thickness(turnFrom.X+(turnTo.X-turnFrom.X)*t-Room,turnFrom.Y+(turnTo.Y-turnFrom.Y)*t-Room,-Room/2,-Room/2);
        foreach(FrameworkElement piece in new FrameworkElement[]{glass,pane})
        {
            piece.HorizontalAlignment=HorizontalAlignment.Left;piece.VerticalAlignment=VerticalAlignment.Top;
            piece.Width=width;piece.Height=height;piece.Margin=at;
        }
        glass.Radius=turnRadius+(Radius-turnRadius)*Math.Clamp(t,0,1);
        pane.Opacity=Math.Clamp(turnStrength+turned/WebWidgetFrame.ArriveSeconds,0,1);
        frame.IsHitTestVisible=t>0.5;
        frame.Turn(turned);
    }

    /// <summary>The glass is where it was going, also when it is cut short, and the window goes back to its own size.</summary>
    void EndTurn()
    {
        if(!turning)return;
        var after=OnScreen(turnTo);var size=turnTo.Size;
        turning=false;growth=1;speed=0;
        frame.StopTurning();
        foreach(var property in new[]{WidthProperty,HeightProperty,MarginProperty,HorizontalAlignmentProperty,VerticalAlignmentProperty})pane.ClearValue(property);
        Pose(1,size);
        Span(after);
        Width=size.Width+Room*2;Height=size.Height+Room*2;
        UpdateLayout();
        glass.Moved();
    }

    /// <summary>The arrows come and go with the page; the title goes to its new place instead of jumping there.</summary>
    /// <param name="from">Where it was seen.</param>
    void SlideTitle(double from)
    {
        if(double.IsNaN(from)||!Motion.Enabled)return;
        UpdateLayout();
        var title=frame.Heading;
        // A movement it was still in the middle of does not count for its new place.
        double way=from-(frame.TitleAt-((title.RenderTransform as TranslateTransform)?.X??0));
        if(Math.Abs(way)<0.5){title.RenderTransform=null;return;}
        var move=new TranslateTransform();title.RenderTransform=move;
        var slide=Motion.To(0,Spring.Shape,way);slide.FillBehavior=FillBehavior.Stop;
        move.BeginAnimation(TranslateTransform.XProperty,slide);
        foreach(var arrow in frame.Arrows)
        {
            if(!arrow.IsVisible)continue;
            var fade=Motion.Fade(1,0);fade.FillBehavior=FillBehavior.Stop;
            arrow.BeginAnimation(OpacityProperty,fade);
        }
    }
}
