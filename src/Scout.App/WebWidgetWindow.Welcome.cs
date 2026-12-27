using System;
using System.Threading.Tasks;
using System.Windows;
namespace Scout;

/// <summary>A page of music starts with something of Scout: the page comes, and only then is loaded, when it is asked for.</summary>
internal sealed partial class WebWidgetWindow
{
    const double WelcomeWidth=400;
    MusicWelcome? welcome;
    bool welcoming;
    /// <summary>What the glass grows from; the drop beside the bar, or the welcome when the page takes its place.</summary>
    Size growsFrom=new(Seed,Seed);

    /// <summary>Gives the window its welcome. Only the pages of music have one.</summary>
    internal void UseWelcome(Func<(SystemMediaWidgetService? Player,Func<Task<bool>> Ask)> music)
    {
        if(welcome is not null||MusicPlaces.Of(Page).Count==0)return;
        listen=music;
        welcome=new MusicWelcome();
        welcome.ShowPage(Page);
        welcome.Chosen+=address=>Enter(address);
        welcome.Resized+=()=>{if(!welcoming)return;FitWelcome();if(IsVisible&&closing<0)Settle();};
        frame.Welcome=welcome;
        frame.HomeRequested+=ShowWelcome;
        IsVisibleChanged+=(_,_)=>Listen();
    }
    Func<(SystemMediaWidgetService? Player,Func<Task<bool>> Ask)>? listen;

    // Out of sight it does not listen: every change of song would draw a cover nobody sees.
    void Listen()
    {
        if(welcome is null)return;
        if(!welcoming||!IsVisible){welcome.Connect(null,null);return;}
        welcome.PagePlays=page?.Playing==true;
        if(listen?.Invoke() is {} music)welcome.Connect(music.Player,music.Ask);
    }

    /// <summary>With the page already there it opens as it was left; to sign in, or with somewhere to go, the page is wanted at once.</summary>
    void ChooseWelcome(string? address)
    {
        bool wanted=welcome is not null&&address is null&&!signingIn&&(welcoming||page?.Started!=true);
        SetWelcoming(wanted);
        if(wanted)FitWelcome();else FitPageSize();
    }

    void SetWelcoming(bool on)
    {
        welcoming=on;
        frame.ShowWelcome(on);
        foreach(var grip in grips)grip.Visibility=on?Visibility.Collapsed:Visibility.Visible;
        Listen();
    }

    void FitWelcome()
    {
        Width=WelcomeWidth+Room*2;
        Height=frame.HeightWithWelcome(WelcomeWidth)+Room*2;
    }

    void FitPageSize()
    {
        var size=sizes.SizeOf(Page.Id);
        Width=size.Width+Room*2;Height=size.Height+Room*2;
    }

    /// <summary>Back to the welcome. The page stays behind as it is, and its music goes on.</summary>
    internal void ShowWelcome()
    {
        if(gone||welcome is null||welcoming||closing>=0||!IsVisible)return;
        SetWelcoming(true);
        ShowState();
        FitWelcome();
        Settle();
        welcome.FocusSearch();
    }

    /// <summary>From the welcome to the page.</summary>
    /// <param name="address">Null to find it as it was left.</param>
    void Enter(string? address)
    {
        if(gone||!welcoming||closing>=0||page is null)return;
        var before=new Size(Width-Room*2,Height-Room*2);
        SetWelcoming(false);
        sizes.MarkOpened(Page.Id);
        if(ScoutMotion.Enabled){growsFrom=before;growth=0;speed=0;}else growth=1;
        FitPageSize();
        Settle();
        page.Wake();
        if(address is not null)page.Go(address);
        else if(page.State is WebPageState.Offline or WebPageState.Failed or WebPageState.Refused)page.Retry();
        else page.Start().Observe("web-widget");
        if(growth!=1)StartTicking();else Landed();
    }

    // Another size needs another place, unless the user chose it.
    void Settle(){Pose(growth);if(!moved)Follow();}
}
