using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Core;
using Scout.Glass;
namespace Scout;

public partial class MainWindow
{
    static readonly TimeSpan TimerMore=TimeSpan.FromMinutes(5);
    sealed record CountdownOffer(TimeSpan Time,string? Name);
    readonly ConditionalWeakTable<ResultItem,CountdownOffer> countdownOffers=[];
    readonly ScoutTimer countdown=new(()=>DateTime.UtcNow);
    DispatcherTimer? countdownClock;
    NoticeWindow? countdownNotice;

    /// <summary>The tall first row that offers to start what was typed, or null when it does not read as a time.</summary>
    ResultItem? CreateCountdownItem(string text)
    {
        if(mode!=SearchModes.All||TimerText.Parse(text) is not {} asked)return null;
        var culture=CultureInfo.GetCultureInfo(UiText.Language);
        string title=TimerWords.Offer(asked.Time,EnglishLevels),detail=TimerWords.OfferDetail(asked.Name,DateTime.Now+asked.Time,culture);
        var item=new ResultItem(new(title,"cmd:"+TimerText.Command,CommandCategories.Utilities,detail,HitKinds.Command),ResultGroups.BestMatch,
            new CommandSpec(TimerText.Command,title,CommandCategories.Utilities,"TimerMaterialIcon",detail));
        item.SetFeedback(detail);
        countdownOffers.Add(item,new(asked.Time,asked.Name));
        return item;
    }

    bool TryStartCountdown(ResultItem item)
    {
        if(item.Command?.Id!=TimerText.Command)return false;
        if(countdownOffers.TryGetValue(item,out var asked)&&StartCountdown(asked.Time,asked.Name))
        {
            QueryBox.Clear();
            Notify(TimerWords.Offer(asked.Time,EnglishLevels)+(EnglishLevels?", running":", en marcha"));
        }
        return true;
    }

    /// <summary>One countdown at a time: another one asks before taking its place.</summary>
    internal bool StartCountdown(TimeSpan time,string? name)
    {
        if(countdown.Active&&!countdown.Due)
        {
            string running=TimerWords.Length(countdown.Total,EnglishLevels),next=TimerWords.Length(time,EnglishLevels);
            if(!ConfirmDialog.Ask(this,EnglishLevels?$"A timer of {running} is already running. Replace it with one of {next}?":$"Ya hay un temporizador de {running}. ¿Lo cambias por uno de {next}?"))return false;
        }
        countdownNotice?.Leave();
        countdown.Start(time,name);
        WatchCountdown();
        return true;
    }

    /// <summary>Looks once a second, also with Scout hidden. After a sleep the first look already finds it over.</summary>
    void WatchCountdown()
    {
        if(countdownClock is null)
        {
            countdownClock=new(DispatcherPriority.Normal){Interval=TimeSpan.FromSeconds(1)};
            countdownClock.Tick+=(_,_)=>CheckCountdown();
            Closed+=(_,_)=>{countdownClock.Stop();countdownNotice?.Leave(atOnce:true);};
            LocationChanged+=(_,_)=>countdownNotice?.Follow();
            SizeChanged+=(_,_)=>countdownNotice?.Follow();
            IsVisibleChanged+=(_,_)=>RefreshCountdownGlass();
        }
        countdownClock.Start();
    }

    void CheckCountdown()
    {
        if(exiting||!countdown.Active){countdownClock?.Stop();return;}
        if(!countdown.Due)return;
        var said=new Notice("TimerGlyph",EnglishLevels?"Time is up":"Se acabó el tiempo",TimerWords.Over(countdown,EnglishLevels),EnglishLevels?"5 more":"5 más",Stays:true);
        if(countdownNotice is {} shown){shown.Update(said);return;}
        var window=new NoticeWindow(said,NoticePlace);
        countdownNotice=window;
        window.Finished+=()=>
        {
            if(ReferenceEquals(countdownNotice,window))countdownNotice=null;
            if(liquidBackdrop is not null&&liquidBackdrop.Companion==window.Tag as IntPtr?)liquidBackdrop.Companion=IntPtr.Zero;
        };
        window.Said.Dismissed+=()=>{countdown.Clear();window.Leave();widgetsPanel?.Refresh();};
        window.Said.Acted+=()=>{countdown.Start(TimerMore,countdown.Name);window.Leave();widgetsPanel?.Refresh();};
        var (live,tint,frosted,edge)=NoticeGlass(window);
        window.Open(live,tint,frosted,edge);
        window.Tag=window.Handle;
        if(live is not null){live.Companion=window.Handle;live.RequestImmediateCapture();}
        System.Media.SystemSounds.Asterisk.Play();
    }

    /// <summary>The live desktop is only read while Scout is on screen, and for one more window at a time.</summary>
    (LiquidBackdropCapture? Live,Brush Tint,bool Frosted,double Edge) NoticeGlass(NoticeWindow window)
    {
        bool contrast=SystemParameters.HighContrast;
        var live=!contrast&&glassLive&&IsVisible&&widgetsPanel is null?liquidBackdrop:null;
        bool frosted=!contrast&&live is null;
        return (live,frosted?LiquidBrushes.CreateFrost(true):LiquidBrushes.CreateBarGlass(LiquidBrushes.ActiveBackdropTint),frosted,contrast?0:BarRim.Opacity);
    }

    void RefreshCountdownGlass()
    {
        if(countdownNotice is not {} window)return;
        var (live,tint,frosted,edge)=NoticeGlass(window);
        window.ShowGlass(live,tint,frosted,edge);
        if(live is not null)live.Companion=window.Handle;
        window.Follow();
    }

    /// <summary>Under the right end of the bar; above it when the music or the results are already there.</summary>
    Point NoticePlace(double scale)
    {
        double width=NoticeWindow.CapsuleWidth*scale,height=NoticeWindow.CapsuleHeight*scale;
        if(PresentationSource.FromVisual(this) is null||BarIsland.ActualWidth<=0)
        {
            // Scout has not been on screen yet: the top of the main screen.
            var main=System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea??new(0,0,1280,720);
            return new(main.Left+(main.Width-width)/2,main.Top+main.Height*0.12);
        }
        var bar=BarBounds;
        var top=PointToScreen(bar.TopRight);var bottom=PointToScreen(bar.BottomRight);
        double gap=LiquidIslandMotion.Gap*scale;
        bool taken=IsVisible&&(ResultsIsland.IsVisible||NowPlayingStrip?.IsVisible==true);
        double y=!IsVisible?top.Y:taken?top.Y-gap-height:bottom.Y+gap;
        var area=System.Windows.Forms.Screen.FromPoint(new((int)top.X-1,(int)top.Y+1)).WorkingArea;
        return new(Math.Clamp(top.X-width,area.Left,Math.Max(area.Left,area.Right-width)),Math.Clamp(y,area.Top,Math.Max(area.Top,area.Bottom-height)));
    }
}
