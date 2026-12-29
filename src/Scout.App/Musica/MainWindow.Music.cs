using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    static readonly TimeSpan PageAnswer=TimeSpan.FromMilliseconds(400);
    /// <summary>The page last known to be behind the music, for when it is asleep and cannot say.</summary>
    (string AppId,string Page)? pagePlaying;

    void SeekRefused(){if(!exiting)NotifyFailure(UiText.Get(UiStrings.NowPlayingSeekRefused));}

    internal void OpenPlayingSource()
    {
        if(mediaWidgetService?.CurrentSnapshot is {IsAvailable:true} track)OpenPlayingSource(track).Observe("now-playing-open");
    }

    async Task OpenPlayingSource(NowPlayingSnapshot track)
    {
        string? page=await PageBehind(track);
        if(exiting)return;
        if(page is not null){await ShowPlayingPage(page);return;}
        if(!RunningApps.FocusMedia(track)&&!await OffWindow.Run(()=>RunningApps.ShowMediaApp(track)))
            NotifyFailure(EnglishLevels?"Couldn't find the player window":"No se encontró la ventana del reproductor");
    }

    /// <summary>Shows the page where it is; opening it elsewhere would cut the music.</summary>
    Task ShowPlayingPage(string id)
    {
        if(webTabs.TryGetValue(id,out var tab))
        {
            if(!IsVisible)ShowScout();
            return WebWidgetCatalog.FindById(id) is {} large?OpenWebWidgetAsync(large):Navigate(tab.Source?.ToString()??"",reuseSameOrigin:true,tabId:id);
        }
        return WebWidgetCatalog.FindById(id) is {} page?OpenWebWindow(page):Task.CompletedTask;
    }

    /// <summary>Says in the player which page it is, instead of the browser Windows sees.</summary>
    async Task NamePlayingPage(NowPlayingSnapshot track)
    {
        string? id=await PageBehind(track);
        if(exiting)return;
        string? name=id is null?null:WebWidgetCatalog.FindById(id)?.Title??"Scout";
        NowPlayingStrip.Page=name is null?null:(track.SourceAppId,name);
    }

    /// <summary>The page of Scout that is playing this, or null when it is another application.</summary>
    async Task<string?> PageBehind(NowPlayingSnapshot track)
    {
        if(!PlayingPages.MayBePage(track.SourceAppId))return null;
        var heard=new List<PlayingPages.Heard>();
        foreach(var (id,core) in webTabs.Select(tab=>(tab.Key,Core:tab.Value.CoreWebView2)).Concat(webWidgets.Select(window=>(window.Key,Core:window.Value.Player))).ToArray())
            if(core is not null)heard.Add(new(id,await SongOf(core),Plays(core)));
        string? found=PlayingPages.Find(track,heard,pagePlaying is {} last&&last.AppId==track.SourceAppId?last.Page:null);
        if(found is not null)pagePlaying=(track.SourceAppId,found);
        return found;
    }

    /// <summary>What the page tells Windows that it plays, or its title when it does not answer.</summary>
    static async Task<string> SongOf(CoreWebView2 core)
    {
        try
        {
            if(!core.IsSuspended)
            {
                string answer=await core.ExecuteScriptAsync("navigator.mediaSession?.metadata?.title??''").WaitAsync(PageAnswer);
                if(JsonSerializer.Deserialize<string>(answer) is {Length:>0} song)return song;
            }
        }
        catch(Exception error) when(Gone(error)||error is TimeoutException or JsonException){}
        try{return core.DocumentTitle;}
        catch(Exception error) when(Gone(error)){return "";}
    }
}
