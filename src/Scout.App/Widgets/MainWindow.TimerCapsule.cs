using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    const double TimerMargin=16;
    readonly TimerBell bell=new();
    TimerCapsule? timerCapsule;
    /// <summary>A point of the screen the user took it to. Until then it is the one Scout is on.</summary>
    Point? timerScreen;

    bool CapsuleOn=>settings.TimerOnScreen&&WidgetOn("timer");

    /// <summary>Shows it, takes it away or brings it up to date. Once a second is enough, and it is also asked when something changes.</summary>
    void RefreshTimerCapsule()
    {
        bool shows=!exiting&&(CapsuleOn||countdown.TurnsOff)&&countdown.Active&&countdownNotice is null&&!(countdown.Due&&Tells("timer"))&&!FullScreenOver(TimerArea().Bounds);
        if(!shows){timerCapsule?.Leave(atOnce:exiting);return;}
        if(timerCapsule is {Leaving:false} shown){shown.ShowTime(countdown,EnglishLevels);shown.Follow();return;}
        // One on its way out goes first; the next look brings it back.
        if(timerCapsule is not null)return;
        var capsule=new TimerCapsule(PlaceTimer);
        timerCapsule=capsule;
        capsule.Contents.Pause.Click+=(_,_)=>{if(countdown.Paused)countdown.Resume();else countdown.Pause();widgetsPanel?.Refresh();};
        capsule.Contents.Remove.Click+=(_,_)=>{countdown.Clear();widgetsPanel?.Refresh();};
        capsule.Dropped+=KeepTimerPlace;
        capsule.Finished+=()=>{if(ReferenceEquals(timerCapsule,capsule))timerCapsule=null;RefreshSmallGlass();};
        var (live,material,edge)=SmallGlass(capsule);
        capsule.Open(countdown,EnglishLevels,live,material,edge);
        RefreshSmallGlass();
    }

    System.Windows.Forms.Screen TimerArea()=>timerScreen is {} point
        ?System.Windows.Forms.Screen.FromPoint(new((int)point.X,(int)point.Y))
        :System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle);

    (Point Corner,double Across) PlaceTimer(Size size,double scale)
    {
        var area=TimerArea().WorkingArea;
        return TimerPlace.Find(size,new(area.Left,area.Top,area.Width,area.Height),settings.TimerAcross??(settings.TimerLeft?0:1),settings.TimerHeight,TimerMargin*scale,Glass.LiquidIslandMotion.Gap*scale,[..AroundTimer()]);
    }

    /// <param name="thrown">It goes that much further, but never to another screen: that is only for the hand.</param>
    void KeepTimerPlace(Rect dropped,Vector thrown)
    {
        timerScreen=new(dropped.X+dropped.Width/2,dropped.Y+dropped.Height/2);
        var area=TimerArea().WorkingArea;
        double scale=dropped.Height/TimerCapsuleContent.CapsuleHeight;
        var (across,height)=TimerPlace.Keep(dropped,thrown,new(area.Left,area.Top,area.Width,area.Height),TimerMargin*scale,Glass.LiquidIslandMotion.Gap*scale);
        (settings.TimerAcross,settings.TimerLeft,settings.TimerHeight)=(across,across<0.5,height);
        try{settings.Save();}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){FailureLog.RecordTolerated(error,"timer-place");}
    }

    /// <summary>A notice that is thrown goes to the same corners and sides as the timer, which makes room for it, and never onto something else of Scout.</summary>
    Point LandNotice(NoticeWindow notice,Rect dropped,Vector thrown)
    {
        var screen=System.Windows.Forms.Screen.FromPoint(new((int)(dropped.X+dropped.Width/2),(int)(dropped.Y+dropped.Height/2))).WorkingArea;
        Rect area=new(screen.Left,screen.Top,screen.Width,screen.Height);
        double scale=dropped.Height/NoticeWindow.CapsuleHeight,margin=TimerMargin*scale,gap=Glass.LiquidIslandMotion.Gap*scale;
        var (across,height)=TimerPlace.Keep(dropped,thrown,area,margin,gap);
        return TimerPlace.Find(dropped.Size,area,across,height,margin,gap,[..AroundTimer(notice)]).Corner;
    }

    DispatcherTimer? timerRoom;

    /// <summary>Whatever of Scout moves may land on it. It answers once, a little after the pinned pages.</summary>
    void WatchTimerRoom()
    {
        timerRoom=new(DispatcherPriority.Background){Interval=IslandsSettle+TimeSpan.FromMilliseconds(40)};
        timerRoom.Tick+=(_,_)=>{timerRoom.Stop();if(!exiting){timerCapsule?.Follow();countdownNotice?.Follow();}};
        LocationChanged+=(_,_)=>AskTimerRoom();SizeChanged+=(_,_)=>AskTimerRoom();
        foreach(var island in new FrameworkElement[]{ResultsIsland,NowPlayingStrip,ToastHost}){island.IsVisibleChanged+=(_,_)=>AskTimerRoom();island.SizeChanged+=(_,_)=>AskTimerRoom();}
        Closed+=(_,_)=>{timerRoom.Stop();bell.Dispose();timerCapsule?.Leave(atOnce:true);};
    }

    void AskTimerRoom()
    {
        if(timerRoom is null||exiting||timerCapsule is null&&countdownNotice is null)return;
        timerRoom.Stop();timerRoom.Start();
    }

    /// <summary>Everything of Scout that is on screen, in pixels.</summary>
    /// <param name="self">The notice that asks, instead of the timer.</param>
    IEnumerable<Rect> AroundTimer(NoticeWindow? self=null)
    {
        if(IsVisible&&PresentationSource.FromVisual(this) is not null)
            foreach(var island in new FrameworkElement[]{BarIsland,NowPlayingStrip,ResultsIsland,ToastHost})
                if(island.IsVisible&&island.ActualHeight>1)yield return OnScreen(island);
        if(widgetsPanel?.GlassBounds is {IsEmpty:false} panel)yield return panel;
        foreach(var page in webWidgets.Values)if(page is {IsVisible:true,Leaving:false}&&page.GlassBounds is {IsEmpty:false} shown)yield return shown;
        foreach(var notice in new[]{newsNotice,ownNotice,self is null?null:countdownNotice})if(notice!=self&&notice?.GlassBounds is {IsEmpty:false} said)yield return said;

        static Rect OnScreen(FrameworkElement island)=>new(island.PointToScreen(new Point()),island.PointToScreen(new Point(island.ActualWidth,island.ActualHeight)));
    }

    /// <summary>With the capsule on, the end is said where it was.</summary>
    (Func<double,Point> Place,bool Left) CountdownNoticePlace()
    {
        if(!CapsuleOn)return (scale=>NoticePlace(scale),false);
        Point At(double scale)=>PlaceTimer(new(NoticeWindow.CapsuleWidth*scale,NoticeWindow.CapsuleHeight*scale),scale).Corner;
        double main=VisualTreeHelper.GetDpi(this).DpiScaleX;
        return (At,PlaceTimer(new(NoticeWindow.CapsuleWidth*main,NoticeWindow.CapsuleHeight*main),main).Across<0.5);
    }

    /// <summary>A film, a game or a presentation fills that screen. A maximized window has its title and does not count.</summary>
    internal static bool FullScreenOver(System.Drawing.Rectangle screen)
    {
        var front=Native.GetForegroundWindow();
        if(front==IntPtr.Zero||!GetWindowRect(front,out NativeBounds at)||at.Left>screen.Left||at.Top>screen.Top||at.Right<screen.Right||at.Bottom<screen.Bottom)return false;
        if(IsZoomed(front)&&(GetWindowLongPtr(front,WindowStyleIndex)&Caption)==Caption)return false;
        Native.GetWindowThreadProcessId(front,out uint process);
        if(process==Environment.ProcessId)return false;
        var name=new StringBuilder(64);
        GetClassName(front,name,name.Capacity);
        // The desktop itself is as big as the screen.
        return name.ToString() is not("Progman" or "WorkerW");
    }

    const int WindowStyleIndex=-16;
    const nint Caption=0x00C00000;
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern bool IsZoomed(IntPtr window);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]static extern nint GetWindowLongPtr(IntPtr window,int index);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetClassName(IntPtr window,StringBuilder name,int length);
}
