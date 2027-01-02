using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Scout.Core;
namespace Scout;

/// <summary>One thing at a time: when any page of Scout starts to play, the one that was playing fades out and stops. Only the short
/// sound of a notice neither stops anything nor is stopped.</summary>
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

    /// <summary>A page that does not stop in this time is left without sound, so two are never heard together.</summary>
    static readonly TimeSpan FadePatience=TimeSpan.FromMilliseconds(1200);
    const int FadeTries=4;
    /// <summary>Without sound until they stop, or until the user goes back to them.</summary>
    readonly HashSet<CoreWebView2> hushed=[];
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<CoreWebView2,object> soundsFollowed=[];

    IEnumerable<(string Id,CoreWebView2 Core)> SoundPages()
        =>webTabs.Select(tab=>(tab.Key,Core:tab.Value.CoreWebView2)).Concat(webWidgets.Select(window=>(window.Key,Core:window.Value.Core)))
            .Where(page=>page.Core is not null).Select(page=>(page.Key,page.Core!)).Concat(BrowserPopupWindow.Pages.Select(page=>("",page)));
    static bool IsMusicPage(string id)=>WebWidgetCatalog.FindById(id) is {} page&&MusicOrder.IsMusic(page);

    /// <summary>A page began to sound.</summary>
    void OnPageHeard(string id,CoreWebView2? core)
    {
        if(exiting||core is null)return;
        if(soundsFollowed.TryAdd(core,core))
        {
            var sound=PageSound.Of(core);
            // One that is stuck falls silent by itself and goes on later: until it is stopped, silence means nothing.
            sound.Silent+=()=>{if(!fading.Contains(core))Unhush(core);};
            sound.Again+=()=>OnPageAgain(id,core).Observe("song-again");
        }
        // What is being stopped may sound again as soon as it answers, and nobody asked for it.
        if(fading.Contains(core))return;
        if(IsMusicPage(id))Listened(core);else Wait().Observe("page-heard");

        async Task Wait()
        {
            var sound=PageSound.Of(core);var since=sound.Since;
            // Another one started meanwhile, and that is the one wanted.
            if(await sound.Lasts()&&!exiting&&!(musicStarted>since&&!ReferenceEquals(lastMusic,core)))Listened(core);
        }
    }

    /// <summary>What was being silenced, or already was, starts again: now it is the one wanted.</summary>
    async Task OnPageAgain(string id,CoreWebView2 core)
    {
        if(exiting||fading.Contains(core)||ReferenceEquals(lastMusic,core)&&!hushed.Contains(core))return;
        var asked=DateTime.UtcNow;
        // The moving covers are players too.
        if(!await PagePlayers.Goes(core)||exiting||fading.Contains(core)||musicStarted>asked)return;
        Unhush(core);
        OnPageHeard(id,core);
    }

    void Listened(CoreWebView2 core)
    {
        // Whatever was still trying to stop it gives up.
        fades.Remove(core);
        Unhush(core);
        lastMusic=core;musicStarted=DateTime.UtcNow;
        FadeMusic(except:core);
        // Windows only lets another application be paused, not lowered.
        if(!ManualInitialization)InitializeMediaAndHardwareWidgets();
        mediaWidgetService?.PauseMusicAppsAsync().Observe("music-apps");
    }

    void FadeMusic(CoreWebView2? except)
    {
        foreach(var (_,page) in SoundPages().Where(page=>!ReferenceEquals(page.Core,except)&&(Plays(page.Core)||PageSound.Of(page.Core).Moves)).ToArray())FadeMusicPage(page).Observe("song-fade");
    }

    async Task FadeMusicPage(CoreWebView2 core)
    {
        if(!fading.Add(core))return;
        int round=fades[core]=++fadeRound;
        try
        {
            Task<bool>? again;
            try{again=await Stopped(core,round);}
            finally{fading.Remove(core);}
            mediaWidgetService?.LookAgain();
            if(again is null)return;
            // Played again so soon that the browser never said it had stopped; or with another player, and then it still sounds at the end.
            bool played=await again;
            if(exiting||fades.GetValueOrDefault(core)!=round||!SoundPages().Any(page=>ReferenceEquals(page.Core,core)))return;
            if(played||(Plays(core)&&!ReferenceEquals(lastMusic,core)))OnPageHeard(MusicPageId(core),core);
        }
        catch(Exception error) when(PageSilent(error)){FailureLog.RecordTolerated(error,"song-fade");}
        finally{if(fades.GetValueOrDefault(core)==round)fades.Remove(core);}
    }

    /// <summary>Lowers it and stops it. A page with a lot to do may take its time to answer, or not answer: meanwhile it has no sound.
    /// Null when there was nothing to stop, or it could not be stopped.</summary>
    async Task<Task<bool>?> Stopped(CoreWebView2 core,int round)
    {
        bool Wanted()=>fades.GetValueOrDefault(core)!=round;
        for(int turn=1;;turn++)
        {
            bool answered=true;
            try
            {
                var fade=SongFade.Out(core,MusicEcho);
                if(await Task.WhenAny(fade,Task.Delay(FadePatience))!=fade&&!Wanted())Hush(core);
                var (found,again)=await fade;
                if(found){Unhush(core);return again;}
                again.Observe("song-fade");
            }
            catch(Exception error) when(PageSilent(error)){answered=error is not TimeoutException;FailureLog.RecordTolerated(error,"song-fade");}
            // A page that does not answer may be silent only because it is stuck, and go on afterwards.
            if(exiting||Wanted()||!SoundPages().Any(page=>ReferenceEquals(page.Core,core))||answered&&!Plays(core)){Unhush(core);return null;}
            Hush(core);
            if(turn==FadeTries)return null;
            await Task.Delay(FadePatience*turn);
        }
    }

    void Hush(CoreWebView2 core)
    {
        try{if(hushed.Add(core))core.IsMuted=true;}
        catch(Exception error) when(Gone(error)){hushed.Remove(core);}
    }
    void Unhush(CoreWebView2 core)
    {
        try{if(hushed.Remove(core))core.IsMuted=false;}
        catch(Exception error) when(Gone(error)){}
    }

    /// <summary>The user goes to a page that could not be stopped: it is heard again, and it is the only one.</summary>
    void BackToPage(CoreWebView2? core){if(core is not null&&hushed.Contains(core))Listened(core);}

    string MusicPageId(CoreWebView2 core)=>SoundPages().FirstOrDefault(page=>ReferenceEquals(page.Core,core)).Id??"";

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
