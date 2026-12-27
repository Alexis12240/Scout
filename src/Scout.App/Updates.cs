using System;
using System.Collections.Generic;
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
    readonly List<ScoutHttpsUpdateFeed> releaseFeeds=[];
    ScoutUpdateSource? releaseSource;UpdaterWindow? updater;UpdateDownload? updateDownload;
    readonly DispatcherTimer releaseTimer=new(){Interval=TimeSpan.FromMinutes(30)};
    static readonly TimeSpan ReleaseCheckInterval=TimeSpan.FromHours(1);
    void InitializeReleaseUpdates()
    {
        BuildReleaseChecker();
        releaseTimer.Tick+=async(_,_)=>{try{await CheckReleaseUpdates(false);}catch(Exception error){FailureLog.RecordTolerated(error,"updates-timer");}};
        releaseTimer.Start();
        // Do not put a network request on the launcher startup path.
        Dispatcher.BeginInvoke(new Action(async()=>{try{await CheckReleaseUpdates(false);}catch(Exception error){FailureLog.RecordTolerated(error,"updates-startup");}}),DispatcherPriority.ApplicationIdle);
        tray.BalloonTipClicked+=(_,_)=>Dispatcher.BeginInvoke(new Action(()=>{ShowScout();ShowReleaseUpdates();}));
    }
    void BuildReleaseChecker()
    {
        string version=typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion??"0.0.0";
        string preferredChannel=UpdateChannels.Normalize(settings.UpdateChannel);
        ScoutUpdateChannel[] channels=preferredChannel==UpdateChannels.Stable
            ?[ScoutUpdateChannel.Stable]
            :[ScoutUpdateChannel.Stable,ScoutUpdateChannel.Preview];
        var targets=new List<ScoutUpdateTarget>(channels.Length);
        releaseSource=null;
        if(!App.SuppressAutomaticStartup)
        {
            foreach(var channel in channels)
            {
                var source=PublicUpdateChannel.Source(channel);
                var feed=new ScoutHttpsUpdateFeed(source,PublicUpdateChannel.PublisherKey);
                releaseFeeds.Add(feed);
                targets.Add(new(channel,source,feed));
                releaseSource??=source;
            }
        }
        releaseChecker=new(version,targets,checkInterval:ReleaseCheckInterval);
    }
    async Task ReconfigureReleaseUpdatesAsync()
    {
        await StopReleaseCheckerOnlyAsync();
        BuildReleaseChecker();
        await CheckReleaseUpdates(false);
    }
    async Task StopReleaseCheckerOnlyAsync()
    {
        if(releaseChecker is not null){await releaseChecker.DisposeAsync();releaseChecker=null;}
        foreach(var feed in releaseFeeds)feed.Dispose();
        releaseFeeds.Clear();
        releaseSource=null;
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
        // Another version came out while an earlier one was waiting: what was downloaded is no longer useful.
        if(updateDownload is not null&&updateDownload.Release.OfferId!=offer.OfferId){updateDownload.Changed-=NoticeDownloaded;updateDownload.Close();updateDownload=null;}
        if(updateDownload is null){updateDownload=new(offer,origin);updateDownload.Changed+=NoticeDownloaded;}
        ShowUpdater();
    }
    /// <summary>The window of what is already offered or on its way.</summary>
    void ShowUpdater()
    {
        if(updater is {IsLoaded:true}){updater.Activate();return;}
        if(updateDownload is null)return;
        updater=new UpdaterWindow(updateDownload,settings.BrandColor,ExitScoutAsync);
        updater.Closed+=(_,_)=>updater=null;updater.Show();
    }
    /// <summary>The window was closed while it downloaded: say once that it can be installed.</summary>
    void NoticeDownloaded()
    {
        if(exiting||updater is not null||updateDownload is not {Step:UpdateStep.Ready} ready)return;
        tray.ShowBalloonTip(8000,"Scout",UiText.Get(UiStrings.UpdatesReadyNotice,ready.Release.Version),System.Windows.Forms.ToolTipIcon.Info);
    }
    async Task StopReleaseUpdates()
    {
        releaseTimer.Stop();updateDownload?.Close();await StopReleaseCheckerOnlyAsync();
    }
    void ShowReleaseUpdates()=>ShowReleaseUpdatesCore(false);
    void ShowReleaseUpdatesCore(bool checkNow)
    {
        var panel=new StackPanel{Margin=new Thickness(20)};
        var state=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,18)};
        var check=new Button{Content=UiText.Get(UiStrings.UpdatesCheck),HorizontalAlignment=HorizontalAlignment.Left,MinWidth=160};
        var open=new Button{Content=UiText.Get(UiStrings.UpdatesOpenRelease),HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,12,0,0),Visibility=Visibility.Collapsed};
        var install=new Button{Content=UiText.Get(UiStrings.UpdatesInstall),HorizontalAlignment=HorizontalAlignment.Left,MinWidth=160,Margin=new Thickness(0,12,0,0),Visibility=Visibility.Collapsed};install.SetResourceReference(FrameworkElement.StyleProperty,"PrimaryButton");
        var detail=new TextBlock{Text=UiText.Get(UiStrings.UpdatesPolicy),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,22,0,0)};detail.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        panel.Children.Add(state);panel.Children.Add(check);panel.Children.Add(install);panel.Children.Add(open);panel.Children.Add(detail);
        ScoutUpdateRelease? current=null;ScoutUpdateSource? currentSource=null;
        void Render(ScoutUpdateSnapshot? snapshot)
        {
            current=snapshot?.Release;currentSource=snapshot?.Source??releaseSource;
            open.Visibility=current is null?Visibility.Collapsed:Visibility.Visible;
            install.Visibility=current is not null&&snapshot?.State==ScoutUpdateState.Available&&currentSource is not null?Visibility.Visible:Visibility.Collapsed;
            state.Text=snapshot?.State switch
            {
                ScoutUpdateState.SourceNotConfigured=>UiText.Get(UiStrings.UpdatesUnconfigured),
                ScoutUpdateState.Checking=>UiText.Get(UiStrings.UpdatesChecking),
                ScoutUpdateState.UpToDate=>UiText.Get(UiStrings.UpdatesLatest),
                ScoutUpdateState.Available=>UiText.Get(UiStrings.UpdatesAvailable,current!.Version),
                ScoutUpdateState.Failed=>UiText.Get(UiStrings.UpdatesFailed),
                _=>UiText.Get(UiStrings.UpdatesReady)
            };
            // The window can be closed meanwhile; this page still says how it goes.
            if(updateDownload is {} running&&current?.OfferId==running.Release.OfferId)state.Text=running.Step switch
            {
                UpdateStep.Downloading=>UiText.Get(UiStrings.UpdaterDownloadingTitle,running.Release.Version)+"\n"+UpdaterWindow.Progress(running),
                UpdateStep.Verifying=>UiText.Get(UiStrings.UpdaterVerifying),
                UpdateStep.Ready=>UiText.Get(UiStrings.UpdaterReadyTitle)+". "+UiText.Get(UiStrings.UpdaterReadySubtitle),
                _=>state.Text
            };
        }
        void Follow()=>Render(releaseChecker?.Snapshot);
        UpdateDownload? followed=null;
        void Watch(){if(followed==updateDownload)return;if(followed is not null)followed.Changed-=Follow;followed=updateDownload;if(followed is not null)followed.Changed+=Follow;}
        panel.Loaded+=(_,_)=>{Watch();Follow();};
        panel.Unloaded+=(_,_)=>{if(followed is not null)followed.Changed-=Follow;followed=null;};
        check.Click+=async(_,_)=>
        {
            check.IsEnabled=false;state.Text=UiText.Get(UiStrings.UpdatesChecking);
            try{Render(await CheckReleaseUpdates(true));}
            catch(Exception error){FailureLog.RecordTolerated(error,"updates-manual");state.Text=UiText.Get(UiStrings.UpdatesFailed);}
            finally{check.IsEnabled=true;}
        };
        // Reading a public release page is a user action. No installer download
        // or execution is authorized by the notification or this button.
        open.Click+=(_,_)=>{if(current is {} offer)try{Launcher.Open(offer.ReleasePage.AbsoluteUri);}catch(Exception error){state.Text=UiText.Get(UiStrings.UpdatesOpenFailed)+" "+error.Message;}};
        // The user's choice opens the updater; it downloads and verifies first and
        // asks again ("Restart and update") before anything is installed.
        install.Click+=(_,_)=>{if(current is {} offer&&currentSource is {} origin){OpenUpdater(offer,origin);Watch();}};
        Render(releaseChecker?.Snapshot);
        ShowInternalPage(UiText.Get(UiStrings.UpdatesTitle),new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        if(checkNow)check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
