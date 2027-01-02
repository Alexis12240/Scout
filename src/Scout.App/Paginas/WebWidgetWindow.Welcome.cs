using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scout.Core;
using Scout.Glass;
namespace Scout;

/// <summary>A page of music, or a calendar, starts with something of Scout: the page comes, and only then is loaded, when it is asked for.</summary>
internal sealed partial class WebWidgetWindow
{
    const double WelcomeWidth=400;
    MusicWelcome? welcome;
    bool HasWelcome=>welcome is not null||events is not null;
    /// <summary>With the welcome on screen, and whether the page behind it is only there in case it is wanted.</summary>
    bool welcoming,unasked;
    /// <summary>Of the glass around the welcome.</summary>
    Size cover;

    /// <summary>Gives the window the welcome of the pages of music.</summary>
    internal void UseWelcome(Func<(SystemMediaWidgetService? Player,Func<Task> Toggle)> music)
    {
        if(welcome is not null||MusicPlaces.Of(Page).Count==0)return;
        listen=music;
        welcome=new MusicWelcome{ReadCover=NowPlayingBar.DecodeArt};
        welcome.ShowPage(Page);
        welcome.Ordered+=Order;
        welcome.Chosen+=address=>Enter(address);
        welcome.Resized+=RefitWelcome;
        welcome.SongOpened+=()=>Enter(null);
        frame.Welcome=welcome;
        frame.HomeRequested+=ShowWelcome;
        IsVisibleChanged+=(_,_)=>Listen();
    }
    Func<(SystemMediaWidgetService? Player,Func<Task> Toggle)>? listen;

    /// <summary>Something came or went in it, and it changes height with it.</summary>
    void RefitWelcome()
    {
        if(!welcoming)return;
        if(!IsVisible||closing>=0||!ScoutMotion.Enabled||growth!=1&&!turning){FitWelcome();if(IsVisible&&closing<0)Settle();return;}
        var before=cover;
        if(MeasureWelcome()!=before)TurnTo(cover,cross:false);
    }
    void FocusWelcome(){welcome?.FocusSearch();events?.FocusFirst();}

    SystemMediaWidgetService? player;
    Func<Task>? toggle;

    // Out of sight it does not listen: every change of song would draw a cover nobody sees.
    void Listen()
    {
        if(player is not null)player.SnapshotChanged-=Hear;
        player=null;
        if(welcome is null||!welcoming||!IsVisible||listen?.Invoke() is not {} music)return;
        welcome.PagePlays=page?.Playing==true;
        (player,toggle)=music;
        if(player is not null)player.SnapshotChanged+=Hear;
        welcome.ShowTrack(player?.CurrentSnapshot??NowPlayingSnapshot.Empty);
    }

    void Hear(NowPlayingSnapshot next)
    {
        if(Dispatcher.HasShutdownStarted)return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background,()=>
        {
            if(gone||player is null||welcome is null)return;
            welcome.PagePlays=page?.Playing==true;
            welcome.ShowTrack(next);
        });
    }

    /// <summary>The same orders as the music island.</summary>
    void Order(MusicWelcome.Order order,Button button)
    {
        IconBend.Tap(button);
        if(player is {} media)Ask().Observe("music-welcome");

        Task Ask()=>order==MusicWelcome.Order.Play?toggle?.Invoke()??Task.CompletedTask
            :Task.Run(()=>order==MusicWelcome.Order.Previous?media.TryPreviousAsync():media.TryNextAsync());
    }

    /// <summary>With the page already there it opens as it was left; to sign in, or with somewhere to go, the page is wanted at once.</summary>
    void ChooseWelcome(string? address)
    {
        // A calendar is asked what comes next each time; its page may already be there only to watch for notices.
        bool wanted=HasWelcome&&address is null&&!signingIn&&(welcoming||events is not null||!PageUsed);
        SetWelcoming(wanted);
        if(wanted)FitWelcome();else FitPageSize();
    }

    /// <summary>It is there because the user has been in it.</summary>
    bool PageUsed=>page?.Started==true&&!unasked;

    /// <summary>Whoever asks for a page of music and sees its welcome is probably going in: it loads meanwhile. A calendar already says
    /// in the welcome what most come to see.</summary>
    void LoadAhead()
    {
        if(!welcoming||welcome is null||page is null||page.Started)return;
        unasked=true;
        double scale=Scale;
        page.PlaceAway((int)((PageSize.Width-WebWidgetState.Sides)*scale),(int)((PageSize.Height-WebWidgetState.Above)*scale));
        page.StartAhead();
        if(!page.Started)unasked=false;
    }

    void SetWelcoming(bool on)
    {
        DropPicture();
        welcoming=glass.Cards=on;
        frame.ShowWelcome(on,left:PageUsed);
        foreach(var grip in grips)grip.Visibility=on?Visibility.Collapsed:Visibility.Visible;
        Listen();Glance();
    }

    void FitWelcome()
    {
        MeasureWelcome();
        Width=cover.Width+Room*2;Height=cover.Height+Room*2;
    }
    Size MeasureWelcome()=>cover=new(WelcomeWidth,frame.HeightWithWelcome(WelcomeWidth));

    void FitPageSize()
    {
        var size=PageSize;
        Width=size.Width+Room*2;Height=size.Height+Room*2;
    }

    /// <summary>Back to the welcome. The page stays behind as it is, and its music goes on.</summary>
    internal void ShowWelcome()
    {
        if(gone||!HasWelcome||welcoming||closing>=0||!IsVisible)return;
        double title=frame.TitleAt;
        ForgetLarge();
        SetWelcoming(true);
        ShowState();
        if(ScoutMotion.Enabled){MeasureWelcome();TurnTo(cover,cross:true);SlideTitle(title);}
        else{FitWelcome();Settle();if(kept is {} back){kept=null;MoveTo(new(back.X-Room*Scale,back.Y-Room*Scale));}}
        FocusWelcome();
    }

    /// <summary>From the welcome to the page.</summary>
    /// <param name="address">Null to find it as it was left.</param>
    void Enter(string? address)
    {
        if(gone||!welcoming||closing>=0||page is null)return;
        double title=frame.TitleAt;
        unasked=false;
        SetWelcoming(false);
        sizes.MarkOpened(Page.Id);
        if(IsVisible&&ScoutMotion.Enabled){TurnTo(PageSize,cross:true);SlideTitle(title);}
        else{EndTurn();growth=1;FitPageSize();Settle();}
        PlacePage();
        page.Wake();
        if(address is not null)page.Go(address);
        else if(page.State is WebPageState.Offline or WebPageState.Failed or WebPageState.Refused)page.Retry();
        else page.Start().Observe("web-widget");
        if(growth!=1)StartTicking();else Landed();
    }

    // Another size needs another place, unless the user chose it.
    void Settle(){Pose(growth);if(!moved)Follow();}
}
