using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Scout.Core;
namespace Scout;

/// <summary>One music at a time: when a music page starts, the one that was playing fades out and stops. Other pages, like the
/// voice notes of a chat, neither stop the music nor are stopped by it.</summary>
public partial class MainWindow
{
    /// <summary>The browser goes on saying for a couple of seconds that a page plays after it stopped.</summary>
    static readonly TimeSpan MusicEcho=TimeSpan.FromSeconds(4);
    readonly HashSet<CoreWebView2> fading=[];
    /// <summary>The last time each was silenced, so an old answer does not speak for a newer one.</summary>
    readonly Dictionary<CoreWebView2,int> fades=[];
    int fadeRound;
    /// <summary>The page of the last music that started: with everything in pause, it is the one to go on with.</summary>
    CoreWebView2? lastMusic;
    DateTime musicStarted=DateTime.MinValue;
    string? appPlaying;

    IEnumerable<CoreWebView2> MusicPages()
        =>webTabs.Select(tab=>(tab.Key,Core:tab.Value.CoreWebView2)).Concat(webWidgets.Select(window=>(window.Key,Core:window.Value.Core)))
            .Where(page=>page.Core is not null&&IsMusicPage(page.Key)).Select(page=>page.Core!);
    static bool IsMusicPage(string id)=>WebWidgetCatalog.FindById(id) is {} page&&MusicOrder.IsMusic(page);

    /// <summary>A page began to sound.</summary>
    void OnPageHeard(string id,CoreWebView2? core)
    {
        if(exiting||core is null||!IsMusicPage(id))return;
        lastMusic=core;musicStarted=DateTime.UtcNow;
        FadeMusic(except:core);
        // Windows only lets another application be paused, not lowered.
        if(!ManualInitialization)InitializeMediaAndHardwareWidgets();
        mediaWidgetService?.PauseMusicAppsAsync().Observe("music-apps");
    }

    void FadeMusic(CoreWebView2? except)
    {
        foreach(var page in MusicPages().Where(page=>!ReferenceEquals(page,except)&&Plays(page)).ToArray())FadeMusicPage(page).Observe("song-fade");
    }

    async Task FadeMusicPage(CoreWebView2 core)
    {
        if(!fading.Add(core))return;
        int round=fades[core]=++fadeRound;
        try
        {
            Task<bool> again;
            try{again=await SongFade.Out(core,MusicEcho);}
            finally{fading.Remove(core);}
            // Played again so soon that the browser never said it had stopped; or with another player, and then it still sounds at the end.
            bool played=await again;
            if(exiting||fades.GetValueOrDefault(core)!=round||!MusicPages().Contains(core))return;
            if(played||(Plays(core)&&!ReferenceEquals(lastMusic,core)))OnPageHeard(MusicPageId(core),core);
        }
        catch(Exception error) when(Gone(error)||error is TimeoutException or JsonException or KeyNotFoundException){FailureLog.RecordTolerated(error,"song-fade");}
        finally{if(fades.GetValueOrDefault(core)==round)fades.Remove(core);}
    }

    string MusicPageId(CoreWebView2 core)
        =>webTabs.FirstOrDefault(tab=>ReferenceEquals(tab.Value.CoreWebView2,core)).Key??webWidgets.FirstOrDefault(window=>ReferenceEquals(window.Value.Core,core)).Key??"";

    /// <summary>The other way round: a music application starts while a page of Scout plays.</summary>
    void OnMusicApp(NowPlayingSnapshot track)
    {
        string? now=track is {IsAvailable:true,IsPlaying:true}&&PlayingPages.IsMusicApp(track.SourceAppId)?track.SourceAppId:null;
        bool started=now is not null&&now!=appPlaying;
        appPlaying=now;
        // Right after a page starts, the application may still be on its way to stop.
        if(started&&!exiting&&DateTime.UtcNow-musicStarted>MusicEcho)FadeMusic(except:null);
    }
}
