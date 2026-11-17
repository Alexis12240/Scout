using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    ScoutUpdateChecker? releaseChecker;
    ScoutHttpsUpdateFeed? releaseFeed;
    ScoutUpdateSource? releaseSource;UpdaterWindow? updater;
    readonly DispatcherTimer releaseTimer=new(){Interval=TimeSpan.FromMinutes(30)};
    void InitializeReleaseUpdates()
    {
        string version=typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion??"0.0.0";
        var channel=ScoutUpdateVersion.Parse(version).IsPrerelease?ScoutUpdateChannel.Preview:ScoutUpdateChannel.Stable;
        // Isolated test hosts do not make automatic network requests.
        ScoutUpdateSource? source=App.SuppressAutomaticStartup?null:PublicUpdateChannel.Source(channel);
        releaseSource=source;if(source is not null)releaseFeed=new(source,PublicUpdateChannel.PublisherKey);
        releaseChecker=new(version,channel,source,releaseFeed);
        releaseTimer.Tick+=async(_,_)=>await CheckReleaseUpdates(false);
        releaseTimer.Start();
        // Do not put a network request on the launcher startup path.
        Dispatcher.BeginInvoke(new Action(async()=>await CheckReleaseUpdates(false)),DispatcherPriority.ApplicationIdle);
        tray.BalloonTipClicked+=(_,_)=>Dispatcher.BeginInvoke(new Action(()=>{ShowScout();ShowReleaseUpdates();}));
    }
    async Task<ScoutUpdateSnapshot?> CheckReleaseUpdates(bool manual)
    {
        if(exiting||releaseChecker is null)return null;
        var mode=settings.UpdateCheckMode==UpdateModes.Manual?ScoutUpdateCheckMode.Manual:ScoutUpdateCheckMode.Notify;
        var snapshot=await releaseChecker.CheckAsync(manual,mode);
        if(!exiting&&!manual&&mode==ScoutUpdateCheckMode.Notify&&releaseChecker.TakeNotification() is {} offer&&settings.LastNotifiedUpdateOffer!=offer.OfferId)
        {
            settings.LastNotifiedUpdateOffer=offer.OfferId;
            try{settings.Save();}catch(System.IO.IOException){}catch(UnauthorizedAccessException){}
            tray.ShowBalloonTip(8000,"Scout",UiText.Get(UiStrings.UpdatesNotice,offer.Version),System.Windows.Forms.ToolTipIcon.Info);
        }
        return snapshot;
    }
    void OpenUpdater(ScoutUpdateRelease offer,ScoutUpdateSource origin)
    {
        if(updater is {IsLoaded:true}){updater.Activate();return;}
        updater=new UpdaterWindow(offer,origin,settings.BrandColor,ExitScoutAsync);
        updater.Closed+=(_,_)=>updater=null;updater.Show();
    }
    async Task StopReleaseUpdates()
    {
        releaseTimer.Stop();if(releaseChecker is not null)await releaseChecker.DisposeAsync();releaseFeed?.Dispose();
    }
    void ShowReleaseUpdates()=>ShowReleaseUpdatesCore(false);
    void ShowReleaseUpdatesCore(bool checkNow)
    {
        var panel=new StackPanel{Margin=new Thickness(20)};
        var state=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,18)};
        var check=new Button{Content=UiText.Get(UiStrings.UpdatesCheck),HorizontalAlignment=HorizontalAlignment.Left,MinWidth=160};
        var open=new Button{Content=UiText.Get(UiStrings.UpdatesOpenRelease),HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,12,0,0),Visibility=Visibility.Collapsed};
        var install=new Button{Content=UiText.Get(UiStrings.UpdatesInstall),HorizontalAlignment=HorizontalAlignment.Left,MinWidth=160,Margin=new Thickness(0,12,0,0),Visibility=Visibility.Collapsed};
        var detail=new TextBlock{Text=UiText.Get(UiStrings.UpdatesPolicy),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,22,0,0)};detail.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        panel.Children.Add(state);panel.Children.Add(check);panel.Children.Add(install);panel.Children.Add(open);panel.Children.Add(detail);
        ScoutUpdateRelease? current=null;
        void Render(ScoutUpdateSnapshot? snapshot)
        {
            current=snapshot?.Release;open.Visibility=current is null?Visibility.Collapsed:Visibility.Visible;
            install.Visibility=current is not null&&snapshot?.State==ScoutUpdateState.Available&&releaseSource is not null?Visibility.Visible:Visibility.Collapsed;
            state.Text=snapshot?.State switch
            {
                ScoutUpdateState.SourceNotConfigured=>UiText.Get(UiStrings.UpdatesUnconfigured),
                ScoutUpdateState.Checking=>UiText.Get(UiStrings.UpdatesChecking),
                ScoutUpdateState.UpToDate=>UiText.Get(UiStrings.UpdatesCurrent),
                ScoutUpdateState.Available=>UiText.Get(UiStrings.UpdatesAvailable,current!.Version),
                ScoutUpdateState.Failed=>UiText.Get(UiStrings.UpdatesFailed),
                _=>UiText.Get(UiStrings.UpdatesReady)
            };
        }
        check.Click+=async(_,_)=>
        {
            check.IsEnabled=false;state.Text=UiText.Get(UiStrings.UpdatesChecking);
            try{Render(await CheckReleaseUpdates(true));}finally{check.IsEnabled=true;}
        };
        // Reading a public release page is a user action. No installer download
        // or execution is authorized by the notification or this button.
        open.Click+=(_,_)=>{if(current is {} offer)try{Launcher.Open(offer.ReleasePage.AbsoluteUri);}catch(Exception error){state.Text=UiText.Get(UiStrings.UpdatesOpenFailed)+" "+error.Message;}};
        // The user's choice opens the updater; it downloads and verifies first and
        // asks again ("Restart and update") before anything is installed.
        install.Click+=(_,_)=>{if(current is {} offer&&releaseSource is {} origin)OpenUpdater(offer,origin);};
        Render(releaseChecker?.Snapshot);
        ShowInternalPage(UiText.Get(UiStrings.UpdatesTitle),new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        if(checkNow)check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
