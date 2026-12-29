using System;
using System.Windows;
using Scout.Glass;
namespace Scout;

/// <summary>The same window made large, and back. It keeps its browser, so the page does not load again and its music goes on.</summary>
internal sealed partial class WebWidgetWindow
{
    /// <summary>Of the screen, and never more than this.</summary>
    const double LargeShare=0.9,LargeWidth=1400,LargeHeight=900;

    bool large,movedBefore;
    /// <summary>Corner of the glass before it was made large, in pixels, when it was not simply beside the bar.</summary>
    Point? before;
    /// <summary>Corner of the glass it goes back to now.</summary>
    Point? kept;

    Rect Area=>ScreenAt(OnScreen(GlassAtRest));

    /// <summary>Of the glass around the page.</summary>
    Size PageSize
    {
        get
        {
            var small=sizes.SizeOf(Page.Id);
            if(!large)return new(small.Width,small.Height);
            var area=Area;double scale=Scale;
            return new(Math.Max(small.Width,Math.Min(LargeWidth,Math.Floor(area.Width/scale*LargeShare))),Math.Max(small.Height,Math.Min(LargeHeight,Math.Floor(area.Height/scale*LargeShare))));
        }
    }

    /// <summary>Beside the bar, and in the middle of its screen when it is large.</summary>
    (Point Corner,bool FromRight) PlaceFor(Size size,double scale)
    {
        if(!large)return place(size,scale);
        var area=Area;
        return (new(area.X+Math.Max(0,(area.Width-size.Width)/2),area.Y+Math.Max(0,(area.Height-size.Height)/2)),fromRight);
    }

    void ToggleLarge()
    {
        if(gone||closing>=0||!IsVisible||page is null)return;
        bool grows=!large;
        if(grows)KeepSmall();else ForgetLarge();
        if(welcoming){Enter(null);return;}
        if(!ScoutMotion.Enabled)
        {
            EndTurn();growth=1;speed=0;
            FitPageSize();
            if(kept is {} back){kept=null;MoveTo(new(back.X-Room*Scale,back.Y-Room*Scale));Pose(1);KeepOnScreen();}
            else Settle();
            PlacePage();Landed();
            return;
        }
        var seen=PageBelongs?PageIn(OnScreen(GlassNow)):Rect.Empty;
        // Nothing takes the place of anything: the page is in sight all the way.
        if(PageBelongs)turned=Math.Max(turned,PageArrives);
        TurnTo(PageSize,cross:false);
        pageBefore=seen;
        // Growing, it arranges itself once for its new size and is uncovered by the glass; shrinking, it does so at the end.
        if(grows&&PageBelongs){var whole=PageIn(OnScreen(GlassAtRest));page.Arrange((int)Math.Round(whole.Width),(int)Math.Round(whole.Height));}
    }

    void KeepSmall()
    {
        double room=Room*Scale;
        before=home is {} aside?new(aside.X+room,aside.Y+room):moved||Pinned?OnScreen(GlassAtRest).TopLeft:null;
        movedBefore=moved;
        StopGliding();home=null;ToFront();
        // A pinned one was made large with Scout in view: it is not sent aside for it.
        if(Pinned)Held=true;
        large=true;moved=false;
        frame.ShowLarge(true);
    }

    /// <summary>The next size is the small one again, in the place it had.</summary>
    void ForgetLarge()
    {
        if(!large)return;
        large=false;moved=movedBefore;kept=before;before=null;
        StopGliding();home=null;
        frame.ShowLarge(false);
    }

    /// <summary>Closed while it was large, it opens small.</summary>
    void LeaveLarge()
    {
        ForgetLarge();
        if(kept is not {} back)return;
        kept=null;
        MoveTo(new(back.X-Room*Scale,back.Y-Room*Scale));
    }
}
