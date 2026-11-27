using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using Scout.Core;
namespace Scout;

/// <summary>The updater the user designed (Scout_Setup_Native v3.5): it appears
/// when the signed public channel offers a newer version and the user chooses to
/// update. It checks the signed descriptor, downloads and verifies the package,
/// and only at 100 % enables "Restart and update", which opens the downloaded
/// installer in update mode and closes Scout normally. Nothing installs silently.</summary>
public partial class UpdaterWindow : Window
{
    readonly ScoutUpdateRelease release;readonly ScoutUpdateSource source;readonly Func<Task> exitScout;
    readonly CancellationTokenSource cancellation=new();
    readonly string work=Path.Combine(Path.GetTempPath(),"Scout-Update-"+Guid.NewGuid().ToString("N"));
    ScoutPreparedUpdate? prepared;bool applying;long revision;

    internal UpdaterWindow(ScoutUpdateRelease release,ScoutUpdateSource source,string brandColor,Func<Task> exitScout)
    {
        this.release=release;this.source=source;this.exitScout=exitScout;
        InitializeComponent();
        Mascot.SetColor(brandColor);HeaderMark.Source=BrandArt.Vector(brandColor);
        Title="Scout · "+UiText.Get(UiStrings.UpdaterLabel);
        UpdaterLabel.Text=UiText.Get(UiStrings.UpdaterLabel);
        Headline.Text=UiText.Get(UiStrings.UpdaterHeadline,release.Version);
        Subtitle.Text=UiText.Get(UiStrings.UpdaterPreparingSubtitle);
        LaterButton.Content=UiText.Get(UiStrings.UpdaterLater);
        ApplyButton.Content=UiText.Get(UiStrings.UpdaterPreparingButton);
        CloseButton.Click+=(_,_)=>Close();LaterButton.Click+=(_,_)=>Close();
        ApplyButton.Click+=async(_,_)=>await ApplyAsync();
        MouseLeftButtonDown+=(_,e)=>{if(e.ButtonState==MouseButtonState.Pressed&&e.OriginalSource is not System.Windows.Controls.Button)try{DragMove();}catch(InvalidOperationException){}};
        Closed+=(_,_)=>{cancellation.Cancel();if(!applying)Task.Run(()=>{try{Directory.Delete(work,true);}catch(IOException){}catch(UnauthorizedAccessException){}});};
        ContentRendered+=async(_,_)=>await PrepareAsync();
    }

    async Task PrepareAsync()
    {
        if(prepared is not null)return;
        ApplyButton.IsEnabled=false;ApplyButton.Content=UiText.Get(UiStrings.UpdaterPreparingButton);
        Mascot.SearchBegin(++revision);
        var progress=new Progress<ScoutUpdateProgress>(Show);
        try
        {
            using var downloader=new ScoutUpdateDownloader(source);
            prepared=await downloader.PrepareAsync(release,work,progress,cancellation.Token);
            Status.Text=UiText.Get(UiStrings.UpdaterReadyStatus);Subtitle.Text=UiText.Get(UiStrings.UpdaterReadySubtitle);
            ApplyButton.Content=UiText.Get(UiStrings.UpdaterApply);ApplyButton.IsEnabled=true;ApplyButton.Focus();
            Mascot.SearchPublished(revision,1,false,true);
        }
        catch(OperationCanceledException){}
        catch(Exception error)
        {
            Mascot.SearchFailed(revision);
            Headline.Text=UiText.Get(UiStrings.UpdaterFailed);Subtitle.Text=error.Message;Status.Text="";
            ApplyButton.Content=UiText.Get(UiStrings.UpdaterRetry);ApplyButton.IsEnabled=true;
            try{Directory.Delete(work,true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }

    void Show(ScoutUpdateProgress p)
    {
        Status.Text=p.Stage switch
        {
            ScoutUpdateStage.Checking=>UiText.Get(UiStrings.UpdaterChecking),
            ScoutUpdateStage.Downloading=>UiText.Get(UiStrings.UpdaterDownloading,Size(p.Done),Size(p.Total)),
            ScoutUpdateStage.Verifying=>UiText.Get(UiStrings.UpdaterVerifying),
            _=>UiText.Get(UiStrings.UpdaterReadyStatus)
        };
        double fraction=Math.Clamp(p.Fraction,0,1);
        Percent.Text=((int)Math.Floor(fraction*100)).ToString(CultureInfo.CurrentCulture)+"%";
        double target=Track.ActualWidth*fraction;if(target<Fill.ActualWidth)return;
        if(ScoutMotion.Enabled)Fill.BeginAnimation(WidthProperty,new DoubleAnimation(Fill.ActualWidth,target,TimeSpan.FromMilliseconds(280)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}});
        else{Fill.BeginAnimation(WidthProperty,null);Fill.Width=target;}
    }
    static string Size(long bytes)=>bytes>=1L<<30?(bytes/(double)(1L<<30)).ToString("F2",CultureInfo.CurrentCulture)+" GB":(bytes/(double)(1L<<20)).ToString("F0",CultureInfo.CurrentCulture)+" MB";

    async Task ApplyAsync()
    {
        if(prepared is null){if(!applying)await PrepareAsync();return;}
        if(applying)return;applying=true;ApplyButton.IsEnabled=false;LaterButton.IsEnabled=false;
        Mascot.Launch();
        try
        {
            // The downloaded installer verifies every payload file again while it
            // installs transactionally, keeps preferences, and reopens Scout.
            var start=new ProcessStartInfo(prepared.SetupExecutable){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(prepared.SetupExecutable)!};
            foreach(string value in new[]{"--payload",prepared.PayloadDirectory,"--update"})start.ArgumentList.Add(value);
            // Owned Scout worker: the verified Scout installer of this update, run from its
            // own folder by design; not a user program, so it bypasses Launcher.
            using(Process.Start(start)){}
            await exitScout();
        }
        catch(Exception error)
        {
            applying=false;LaterButton.IsEnabled=true;ApplyButton.IsEnabled=true;
            Headline.Text=UiText.Get(UiStrings.UpdaterFailed);Subtitle.Text=error.Message;
        }
    }
}
