using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Scout.Core;
namespace Scout;

/// <summary>Pausing and going on, the same from the bar, the voice, the island and the small windows. Windows says yes to what it
/// passes on, not to what the page did with it: whether the music really stopped is looked at, and the page is asked if it did not.</summary>
public partial class MainWindow
{
    internal enum PlaybackAnswer{Playing,Paused,Nothing,Refused}

    /// <summary>What a page takes to obey, and how often it is looked at.</summary>
    static readonly TimeSpan PlaybackAnswerLimit=TimeSpan.FromMilliseconds(900),PlaybackLook=TimeSpan.FromMilliseconds(60);
    static readonly TimeSpan PlaybackFresh=TimeSpan.FromMilliseconds(400),PlaybackAfter=TimeSpan.FromMilliseconds(2500);
    readonly SemaphoreSlim playbackTurn=new(1,1);

    /// <param name="wanted">Null for the other way round of what is heard now.</param>
    internal async Task<PlaybackAnswer> SetPlayback(bool? wanted)
    {
        var watch=Stopwatch.StartNew();
        var (answer,windows,page,heard)=await SetPlaybackCore(wanted);
        string asked=wanted switch{false=>"pause",true=>"play",_=>"other-way"};
        PerformanceLog.Add("playback",asked,watch.Elapsed.TotalMilliseconds,answer.ToString(),("windows-playing",windows),("page-playing",page),("page-heard",heard));
        if(answer==PlaybackAnswer.Paused||wanted==false)PlaybackLater().Observe("playback-later");
        return answer;
    }

    /// <summary>Whether it stayed quiet, for the log: what Windows passes on is not always done, and some pages go on by themselves.</summary>
    async Task PlaybackLater()
    {
        await Task.Delay(PlaybackAfter);
        if(exiting||playbackTurn.CurrentCount==0)return;
        var track=await TrackNow();
        PerformanceLog.Add("playback","later",null,null,("windows-playing",track.IsPlaying?1:0),("page-heard",Players().Any(Plays)?1:0));
    }

    /// <summary>What Windows says at this moment. It only tells of changes in the one it names, and another may have started since.</summary>
    async Task<NowPlayingSnapshot> TrackNow()
    {
        if(mediaWidgetService is not {} media)return NowPlayingSnapshot.Empty;
        try{return await Task.Run(()=>media.RefreshAsync()).WaitAsync(PlaybackFresh);}
        catch(TimeoutException){return media.CurrentSnapshot;}
    }

    /// <returns>And what was found before doing it: 1 when it played, 0 when not, and nothing when nobody could say.</returns>
    async Task<(PlaybackAnswer Answer,double? Windows,double? Page,double? Heard)> SetPlaybackCore(bool? wanted)
    {
        double? windows=null,pageSays=null,heardNow=null;
        (PlaybackAnswer,double?,double?,double?) Say(PlaybackAnswer answer)=>(answer,windows,pageSays,heardNow);
        // Two presses in a row are two orders, one after the other.
        await playbackTurn.WaitAsync();
        try
        {
            if(exiting)return Say(PlaybackAnswer.Nothing);
            await MediaReady();
            await ResumeSuspendedWebTabsAsync();
            var track=await TrackNow();
            var core=track.IsAvailable?PageCore(await PageBehind(track)):null;
            // Windows keeps showing what was paused last while a page of Scout is the one that sounds.
            bool other=!track.IsPlaying&&Players().FirstOrDefault(Plays) is {} heard&&!ReferenceEquals(heard,core)&&(core=heard) is not null;
            await using var page=core is null?null:await PlayersOf(core);
            bool playing=page is null?track.IsPlaying:await page.Playing();
            bool want=wanted??!playing;
            windows=track.IsAvailable?track.IsPlaying?1:0:null;pageSays=page is null?null:playing?1:0;heardNow=Players().Any(Plays)?1:0;
            // A page may keep its player where it cannot be asked. To stop, it is enough that Windows says that it plays.
            bool hidden=wanted==false&&!playing&&!other&&track.IsPlaying;
            if(playing==want&&!hidden)return Say(want?PlaybackAnswer.Playing:PlaybackAnswer.Nothing);
            if(hidden)
            {
                bool passed=mediaWidgetService is {} player&&await player.TrySetPlayingAsync(false);
                for(var end=DateTime.UtcNow+PlaybackAnswerLimit;passed&&DateTime.UtcNow<end;await Task.Delay(PlaybackLook))
                    if(!(await TrackNow()).IsPlaying)return Say(PlaybackAnswer.Paused);
                // Some pages say that they play when they do not.
                return Say(core is not null&&Plays(core)?PlaybackAnswer.Refused:PlaybackAnswer.Nothing);
            }
            var done=want?PlaybackAnswer.Playing:PlaybackAnswer.Paused;
            if(track.IsAvailable&&!other&&mediaWidgetService is {} media&&await media.TrySetPlayingAsync(want))
            {
                // An application may take its time to say so, and there is nobody else to ask.
                if(page is null||await Obeyed(page,want))return Say(done);
            }
            if(page is not null)
            {
                await page.Set(want);
                return Say(await Obeyed(page,want)?done:PlaybackAnswer.Refused);
            }
            // Windows knows of nothing, or was refused: a page left in pause may still have its song.
            if(want&&await TryTogglePlayPauseWebTabAsync())return Say(PlaybackAnswer.Playing);
            return Say(track.IsAvailable?PlaybackAnswer.Refused:PlaybackAnswer.Nothing);
        }
        catch(Exception error) when(PageSilent(error)){FailureLog.RecordTolerated(error,"playback");return Say(PlaybackAnswer.Refused);}
        finally{playbackTurn.Release();}

        static async Task<bool> Obeyed(PagePlayers page,bool want)
        {
            for(var end=DateTime.UtcNow+PlaybackAnswerLimit;await page.Playing()!=want;await Task.Delay(PlaybackLook))if(DateTime.UtcNow>end)return false;
            return true;
        }
    }

    /// <summary>The button of the island and of the small windows. It already shows what happened, so only what failed is said.</summary>
    internal async Task TogglePlayback()
    {
        switch(await SetPlayback(null))
        {
            case PlaybackAnswer.Refused:PlaybackRefused();break;
            case PlaybackAnswer.Nothing:Notify(UiText.Get(UiStrings.VoiceNothingPlaying));break;
        }
    }

    void PlaybackRefused()=>NotifyFailure(EnglishLevels?"The music did not answer":"La música no respondió");

    /// <summary>The usual commands of the music. As a key they were lost: Scout was in front, and nobody else heard it.</summary>
    static VoiceIntentResult? PlaybackCommand(string? id)=>id switch
    {
        "play-pause"=>new(VoiceActionKind.MediaPlayPause,null,null,1,VoiceIntentLevel.Rule,false),
        "media-next"=>new(VoiceActionKind.MediaNext,null,null,1,VoiceIntentLevel.Rule,false),
        "media-prev"=>new(VoiceActionKind.MediaPrevious,null,null,1,VoiceIntentLevel.Rule,false),
        _=>null
    };

    /// <summary>Right after Scout starts, Windows may not have said yet what is playing.</summary>
    async Task MediaReady()
    {
        if(!ManualInitialization)InitializeMediaAndHardwareWidgets();
        if(mediaStarting is not {IsCompleted:false} starting)return;
        try{await starting.WaitAsync(MediaStartLimit);}
        catch(Exception error){FailureLog.RecordTolerated(error,"playback-start");}
    }

    CoreWebView2? PageCore(string? id)
        =>id is null?null:webWidgets.TryGetValue(id,out var window)&&window.Player is {} small?small:webTabs.TryGetValue(id,out var tab)?tab.CoreWebView2:null;

    /// <summary>Null when the page has nothing to play or does not answer; then Windows is all there is.</summary>
    static async Task<PagePlayers?> PlayersOf(CoreWebView2 core)
    {
        try{return await PagePlayers.Find(core);}
        catch(Exception error) when(PageSilent(error)){FailureLog.RecordTolerated(error,"page-players");return null;}
    }

    static bool PageSilent(Exception error)=>Gone(error)||error is TimeoutException or JsonException or KeyNotFoundException;
}
