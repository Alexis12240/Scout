using System;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Scout.Glass;
namespace Scout;

public partial class MainWindow
{
    /// <summary>The islands take this long to be still; a page does not follow each step of theirs.</summary>
    static readonly TimeSpan IslandsSettle=TimeSpan.FromMilliseconds(120);
    DispatcherTimer? roomClock;

    void WatchPinnedPages()
    {
        roomClock=new(DispatcherPriority.Background){Interval=IslandsSettle};
        roomClock.Tick+=(_,_)=>{roomClock.Stop();MakeRoom();};
        IsVisibleChanged+=(_,_)=>
        {
            if(IsVisible){AskRoom();return;}
            roomClock.Stop();
            foreach(var page in webWidgets.Values)page.StepBack();
        };
        Activated+=(_,_)=>AskRoom();
        LocationChanged+=(_,_)=>AskRoom();SizeChanged+=(_,_)=>AskRoom();
        foreach(var island in new FrameworkElement[]{ResultsIsland,NowPlayingStrip}){island.IsVisibleChanged+=(_,_)=>AskRoom();island.SizeChanged+=(_,_)=>AskRoom();}
        Closed+=(_,_)=>roomClock.Stop();
    }

    void AskRoom()
    {
        if(roomClock is null||exiting||!IsVisible||!webWidgets.Values.Any(page=>page is{Pinned:true,IsVisible:true}))return;
        roomClock.Stop();roomClock.Start();
    }

    /// <summary>A pinned page over the bar, the music or the results goes beside the bar; without room there, behind Scout.</summary>
    void MakeRoom()
    {
        if(exiting||!IsVisible||PresentationSource.FromVisual(this) is null||BarIsland.ActualWidth<=0)return;
        var islands=new FrameworkElement[]{BarIsland,NowPlayingStrip,ResultsIsland}.Where(island=>island.IsVisible&&island.ActualHeight>1).Select(OnScreen).ToArray();
        var bar=islands[0];
        double gap=LiquidIslandMotion.Gap*bar.Width/BarIsland.ActualWidth;
        var area=System.Windows.Forms.Screen.FromPoint(new((int)(bar.X+bar.Width/2),(int)bar.Y+1)).WorkingArea;
        var scout=new WindowInteropHelper(this).Handle;
        foreach(var page in webWidgets.Values.Where(page=>page is{Pinned:true,IsVisible:true,Leaving:false,Held:false}))
        {
            var at=page.GlassBounds;
            if(!islands.Any(island=>BesideBar.Covers(at,island)))continue;
            if(BesideBar.Side(bar,at.Size,new(area.Left,area.Top,area.Width,area.Height),gap,PinnedPages(except:page)) is {} side)page.StepAside(side);
            // While the page is the one in use it stays in front.
            else if(IsActive)page.StepBehind(scout);
        }

        static Rect OnScreen(FrameworkElement island)=>new(island.PointToScreen(new Point()),island.PointToScreen(new Point(island.ActualWidth,island.ActualHeight)));
    }
}
