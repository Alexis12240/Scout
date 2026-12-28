using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Glass;
namespace Scout;

/// <summary>The button of the music: bars that follow what is heard, and a cover that travels between the button and the island.</summary>
public partial class MainWindow
{
    static readonly TimeSpan BarsPace=TimeSpan.FromMilliseconds(35);
    DispatcherTimer? playingBarsTimer;
    long playingBarsAt;
    bool coverTravels;
    readonly MatrixTransform coverPlace=new();

    void InitializePlayingBars()
    {
        Surface.Resources[ButtonCapsule.RoundPlace]=true;
        PlayingBars.Level=()=>hardwareSliderService?.PlaybackPeak;
        NowPlayingStrip.CoverChanged+=OnCoverChanged;
        CoverTravel.RenderTransform=coverPlace;
    }
    void OnCoverChanged()
    {
        PlayingBars.Wear(NowPlayingStrip.Cover,NowPlayingStrip.CoverColor);
        CoverTravel.Fill=NowPlayingStrip.Cover;
        if(NowPlayingStrip.Cover is null)EndCoverTravel();
        UpdatePlayingBars();
    }

    /// <summary>A small window of Scout, such as the page that plays, counts as Scout.</summary>
    bool ScoutIsUsed=>IsActive||Application.Current?.Windows.Cast<Window>().Any(window=>window.IsActive)==true;

    void UpdatePlayingBars()
    {
        if(exiting)return;
        PlayingBars.Playing=mediaWidgetService?.CurrentSnapshot?.IsPlaying==true;
        PlayingBars.HasTrack=NowPlayingStrip.HasTrack;
        if(!playerMoving)PlayingBars.CoverAway=NowPlayingStrip.IsExpanded?1.0:0.0;
        PlayingBars.Live=ScoutIsUsed;
        if(!IsVisible||!LiquidSpring.MotionEnabled){StopPlayingBars(rest:true);return;}
        if(playingBarsTimer is null)
        {
            playingBarsTimer=new DispatcherTimer(DispatcherPriority.Render){Interval=BarsPace};
            playingBarsTimer.Tick+=OnPlayingBarsTick;
        }
        if(playingBarsTimer.IsEnabled)return;
        playingBarsAt=Stopwatch.GetTimestamp();
        playingBarsTimer.Start();
    }
    void OnPlayingBarsTick(object? sender,EventArgs e)
    {
        if(exiting||!IsVisible||!LiquidSpring.MotionEnabled){StopPlayingBars(rest:true);return;}
        PlayingBars.Live=ScoutIsUsed;
        double dt=Stopwatch.GetElapsedTime(playingBarsAt).TotalSeconds;
        playingBarsAt=Stopwatch.GetTimestamp();
        if(!PlayingBars.Advance(dt))playingBarsTimer!.Stop();
    }
    void StopPlayingBars(bool rest)
    {
        playingBarsTimer?.Stop();
        if(rest)PlayingBars.Rest();
    }
    void DisposePlayingBars()
    {
        StopPlayingBars(rest:false);
        if(playingBarsTimer is not null)playingBarsTimer.Tick-=OnPlayingBarsTick;
        playingBarsTimer=null;
        NowPlayingStrip.CoverChanged-=OnCoverChanged;
    }

    /// <summary>Only a cover that the button shows, or gave, can travel. Otherwise the island brings its own.</summary>
    bool CoverCanTravel=>coverTravels||NowPlayingStrip.Cover is not null&&!barMoving&&!LiquidBrushes.IsHighContrast
        &&NowPlayingToggleButton.IsVisible&&(NowPlayingStrip.IsExpanded?PlayingBars.CoverHere:PlayingBars.Playing||PlayingBars.HasTrack);
    void BeginCoverTravel()
    {
        if(coverTravels)return;
        coverTravels=true;
        NowPlayingStrip.CoverIsAway=true;
        CoverTravel.Visibility=Visibility.Visible;
    }
    void EndCoverTravel()
    {
        if(!coverTravels)return;
        coverTravels=false;
        NowPlayingStrip.CoverIsAway=false;
        CoverTravel.Visibility=Visibility.Collapsed;
    }

    /// <param name="island">Where the island rests, from the corner of the bar.</param>
    void ShowCoverTravel(Rect island)
    {
        if(barMoving)
        {
            // The whole bar is closing or opening; there is no way for the cover to go.
            EndCoverTravel();
            PlayingBars.CoverAway=NowPlayingStrip.IsExpanded?1.0:0.0;
            return;
        }
        double along=CoverPath.Along(playerProgress,playerClosing);
        PlayingBars.CoverAway=Math.Clamp(along,0.0001,1.0);
        if(!coverTravels)return;
        // The button shrinks towards its right end, so the place of the cover is counted from there.
        var end=NowPlayingToggleButton.TranslatePoint(new Point(NowPlayingToggleButton.ActualWidth,NowPlayingToggleButton.ActualHeight*0.5),IslandsGrid);
        var from=new Point(end.X-PlayingBars.Wide+PlayingBars.CoverCentre.X,end.Y);
        var to=NowPlayingStrip.CoverCentreIn(IslandsGrid)??new Point(island.X+island.Height*0.5,island.Y+island.Height*0.5);
        var (centre,size)=CoverPath.At(along,from,PlayingBars.CoverSize,to,NowPlayingBar.CoverSize);
        double scale=size/NowPlayingBar.CoverSize;
        coverPlace.Matrix=new Matrix(scale,0,0,scale,centre.X-size*0.5,centre.Y-size*0.5);
    }
}
