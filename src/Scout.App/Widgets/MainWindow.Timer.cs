using System;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Linq;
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
    /// <summary>The end is being said by the bar, where the other notices go.</summary>
    bool countdownByBar;
    int CountdownRows=>countdownNotice is not null&&countdownByBar?1:0;

    static string TimerMark=>Path.Combine(ScoutSettings.DataDirectory,"timer.json");

    /// <summary>Takes up the countdown of the last time. If it ended with Scout closed, it says so now and how long ago.</summary>
    void ResumeCountdown()
    {
        if(countdown.Restore(TimerFile.Read(TimerMark)))WatchCountdown();
        countdown.Changed+=()=>
        {
            TimerFile.Write(TimerMark,countdown.Keep());
            // Whatever was answered, it no longer has to sound.
            bell.Stop();
            RefreshTimerCapsule();
        };
    }

    /// <summary>The tall first row that offers to start what was typed, or null when it does not read as a time.</summary>
    ResultItem? CreateCountdownItem(string text)
    {
        if(mode!=SearchModes.All||!WidgetOn("timer"))return null;
        if(TimerText.Asks(text))
        {
            string name=EnglishLevels?"Timer":"Temporizador",how=EnglishLevels?"Choose how long, or type “timer 25 min”":"Elige cuánto tiempo, o escribe «temporizador 25 min»";
            var choose=new ResultItem(new(name,"cmd:"+TimerText.Command,CommandCategories.Utilities,how,HitKinds.Command),ResultGroups.BestMatch,
                new CommandSpec(TimerText.Command,name,CommandCategories.Utilities,"TimerMaterialIcon",how));
            choose.SetFeedback(how);
            return choose;
        }
        if(TimerText.Parse(text) is not {} asked)return null;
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
        if(!countdownOffers.TryGetValue(item,out var asked))
        {
            // No time was given: the widgets have the choices.
            QueryBox.Clear();
            if(widgetsPanel is null)ToggleWidgets().Observe("timer-choices");
        }
        else if(StartCountdown(asked.Time,asked.Name))
        {
            QueryBox.Clear();
            NotifyDone(TimerWords.Offer(asked.Time,EnglishLevels)+(EnglishLevels?", running":", en marcha"));
        }
        return true;
    }

    /// <summary>The same, said. False when it is not about a timer, and then it may be another order.</summary>
    internal bool TryTimerOrder(string utterance)
    {
        if(exiting||!WidgetOn("timer"))return false;
        if(TimerText.Asks(utterance))
        {
            QueryBox.Clear();
            if(!IsVisible)ShowScout();
            if(widgetsPanel is null)ToggleWidgets().Observe("timer-order");
            return true;
        }
        if(TimerText.Ordered(utterance) is not {} asked)return false;
        QueryBox.Clear();
        if(StartCountdown(asked.Time,asked.Name))NotifyDone(TimerWords.Offer(asked.Time,EnglishLevels)+(EnglishLevels?", running":", en marcha"));
        widgetsPanel?.Refresh();
        return true;
    }

    /// <summary>One countdown at a time: another one asks before taking its place.</summary>
    internal bool StartCountdown(TimeSpan time,string? name,bool turnsOff=false)
    {
        if(countdown.Active&&!countdown.Due)
        {
            if(!IsVisible)ShowScout(); // The question needs a window behind it.
            string running=TimerWords.Length(countdown.Total,EnglishLevels),next=TimerWords.Length(time,EnglishLevels);
            if(countdown.TurnsOff||turnsOff)
            {
                string what=turnsOff?EnglishLevels?"turn off the computer":"apagar la computadora":EnglishLevels?"start the timer":"poner el temporizador";
                if(!ConfirmDialog.Ask(this,new Question(EnglishLevels?$"Cancel what is running and {what}?":$"¿Cancelar lo que está en marcha y {what}?",
                    countdown.TurnsOff?EnglishLevels?"The computer was going to turn off by itself.":"La computadora se iba a apagar sola.":EnglishLevels?$"There is a timer of {running}.":$"Hay un temporizador de {running}.",EnglishLevels?"Change":"Cambiar")))return false;
            }
            else if(!ConfirmDialog.Ask(this,new Question(UiText.Get(UiStrings.AskReplaceTimer,next),UiText.Get(UiStrings.AskReplaceTimerAfter,running),UiText.Get(UiStrings.AskReplaceTimerAction))))return false;
        }
        countdownNotice?.Leave();
        turnOffWarned=false;
        countdown.Start(time,name,turnsOff);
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
            IsVisibleChanged+=(_,_)=>RefreshSmallGlass();
            WatchTimerRoom();
        }
        countdownClock.Start();
    }

    void CheckCountdown()
    {
        RefreshTimerCapsule();
        if(exiting||!countdown.Active){countdownClock?.Stop();return;}
        // On the second: a clock of its own would now and then skip one.
        double rest=countdown.Left.TotalMilliseconds%1000;
        countdownClock!.Interval=TimeSpan.FromMilliseconds(countdown.Paused||countdown.Due?1000:rest<20?rest+1010:rest+10);
        if(countdown.TurnsOff){CheckTurnOff();return;}
        if(!countdown.Due||!Tells("timer"))return;
        var said=new Notice("TimerGlyph",EnglishLevels?"Time is up":"Se acabó el tiempo",TimerWords.Over(countdown,EnglishLevels),EnglishLevels?"5 more":"5 más",Stays:true);
        if(countdownNotice is {} shown){shown.Update(said);return;}
        OpenCountdownNotice(said,()=>countdown.Start(TimerMore,countdown.Name),countdown.Clear);
        // One that ended long ago, with the computer asleep, does not call for a minute.
        var sound=countdown.Late>TimerBell.Longest?bell.Try(settings.TimerTone,settings.TimerToneFile):bell.Ring(settings.TimerTone,settings.TimerToneFile);
        sound.Observe("timer-bell");
    }

    void OpenCountdownNotice(Notice said,Action act,Action dismiss)
    {
        var (place,fromLeft)=CountdownNoticePlace();
        countdownByBar=!CapsuleOn;
        var window=new NoticeWindow(said,place,fromLeft);
        countdownNotice=window;
        window.Dropped+=AskTimerRoom;
        window.Landing=(dropped,thrown)=>LandNotice(window,dropped,thrown);
        window.Finished+=()=>
        {
            if(ReferenceEquals(countdownNotice,window))countdownNotice=null;
            RefreshSmallGlass();
            RefreshTimerCapsule();
        };
        window.Said.Dismissed+=()=>{dismiss();window.Leave();widgetsPanel?.Refresh();};
        window.Said.Acted+=()=>{act();window.Leave();widgetsPanel?.Refresh();};
        var (live,material,edge)=SmallGlass(window);
        window.Open(live,material,edge);
        RefreshSmallGlass();
    }

    /// <summary>Under the right end of the bar; above it when the music, the results or another notice are already there.</summary>
    /// <param name="row">How many notices are already there.</param>
    Point NoticePlace(double scale,int row=0)
    {
        double width=NoticeWindow.CapsuleWidth*scale,height=NoticeWindow.CapsuleHeight*scale,gap=LiquidIslandMotion.Gap*scale;
        if(PresentationSource.FromVisual(this) is null||BarIsland.ActualWidth<=0)
        {
            // Scout has not been on screen yet: the top of the main screen.
            var main=System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea??new(0,0,1280,720);
            return new(main.Left+(main.Width-width)/2,main.Top+main.Height*0.12+row*(height+gap));
        }
        var bar=OnScreen(BarIsland);
        var screen=System.Windows.Forms.Screen.FromPoint(new((int)bar.Right-1,(int)bar.Top+1)).WorkingArea;
        if(!IsVisible)
        {
            double y=bar.Top+row*(height+gap);
            return new(Math.Clamp(bar.Right-width,screen.Left,Math.Max(screen.Left,screen.Right-width)),Math.Clamp(y,screen.Top,Math.Max(screen.Top,screen.Bottom-height)));
        }
        var islands=new FrameworkElement[]{ResultsIsland,NowPlayingStrip,ToastHost}.Where(island=>island.IsVisible).Select(OnScreen).ToArray();
        return NoticeSlot.Find(new(width,height),new(screen.Left,screen.Top,screen.Width,screen.Height),bar,islands,row,gap);
        static Rect OnScreen(FrameworkElement island)=>new(island.PointToScreen(new Point()),island.PointToScreen(new Point(island.ActualWidth,island.ActualHeight)));
    }

    /// <summary>The capsules by the bar go along with it, and out of the way of what opens.</summary>
    void WatchNotices()
    {
        LocationChanged+=(_,_)=>FollowNotices(glide:false);
        SizeChanged+=(_,_)=>FollowNotices(glide:true);
        foreach(var island in new FrameworkElement[]{ResultsIsland,NowPlayingStrip,ToastHost})
        {
            island.IsVisibleChanged+=(_,_)=>FollowNotices(glide:true);
            island.SizeChanged+=(_,_)=>FollowNotices(glide:true);
        }
    }

    void FollowNotices(bool glide)
    {
        if(exiting||countdownNotice is null&&newsNotice is null&&ownNotice is null)return;
        foreach(var notice in new[]{countdownNotice,newsNotice,ownNotice})notice?.Follow(glide);
        AskTimerRoom();
    }
}
