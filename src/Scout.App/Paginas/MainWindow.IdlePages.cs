using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Scout.Core;
using Scout.Glass;
namespace Scout;

/// <summary>The pages of the large panel, out of sight: each one on its own rests and leaves like those of the small windows, so they
/// do not pile up, and one that plays or brings a file down goes on however long it takes.</summary>
public partial class MainWindow
{
    static readonly TimeSpan BusyLook=TimeSpan.FromSeconds(30);

    sealed class PageRest
    {
        /// <summary>The last time it was seen or heard.</summary>
        internal DateTime Since=DateTime.UtcNow;
        internal bool Played;
        internal readonly List<CoreWebView2DownloadOperation> Files=[];
    }
    readonly Dictionary<string,PageRest> pageRests=new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Where each of the known pages was when it left, to go on there. Only while Scout is open.</summary>
    readonly Dictionary<string,string> leftAt=new(StringComparer.OrdinalIgnoreCase);
    string? pageSeen;
    bool lookingAtPages;

    PageRest RestOf(string id)=>pageRests.TryGetValue(id,out var rest)?rest:pageRests[id]=new();
    bool OnScreen(WebView2 tab)=>webVisible&&IsVisible&&ReferenceEquals(browser,tab);

    void WatchRest(string id,CoreWebView2 core)
    {
        pageRests[id]=new();
        core.DownloadStarting+=(_,e)=>RestOf(id).Files.Add(e.DownloadOperation);
        core.IsDocumentPlayingAudioChanged+=(_,_)=>
        {
            if(exiting)return;
            var rest=RestOf(id);
            rest.Since=DateTime.UtcNow;
            if(Plays(core)){rest.Played=true;OnPageHeard(id,core);}
            PagesMoved();
        };
    }

    /// <summary>A page came to the screen, or left it.</summary>
    void PagesMoved()
    {
        if(exiting)return;
        string? now=webTabs.FirstOrDefault(tab=>OnScreen(tab.Value)).Key;
        if(pageSeen is not null&&pageSeen!=now)RestOf(pageSeen).Since=DateTime.UtcNow;
        pageSeen=now;
        foreach(string gone in pageRests.Keys.Where(id=>!webTabs.ContainsKey(id)).ToArray())pageRests.Remove(gone);
        if(webTabs.Values.Any(tab=>!OnScreen(tab))){webIdleTeardownTimer.Interval=BusyLook;webIdleTeardownTimer.Start();}
        else webIdleTeardownTimer.Stop();
    }

    async Task LookAtPages()
    {
        webIdleTeardownTimer.Stop();
        if(exiting||lookingAtPages)return;
        lookingAtPages=true;
        TimeSpan? next=null;
        try
        {
            foreach(var (id,tab) in webTabs.ToArray())
                if(await LookAt(id,tab) is {} wait&&(next is null||wait<next))next=wait;
        }
        finally{lookingAtPages=false;}
        if(next is {} soon&&!exiting){webIdleTeardownTimer.Interval=soon;webIdleTeardownTimer.Start();}
    }

    /// <summary>When to look at it again; null when there is nothing left to look at.</summary>
    async Task<TimeSpan?> LookAt(string id,WebView2 tab)
    {
        bool Here()=>!exiting&&webTabs.TryGetValue(id,out var live)&&ReferenceEquals(live,tab)&&!OnScreen(tab);
        if(!Here()||tab.CoreWebView2 is not {} core)return null;
        var rest=RestOf(id);
        try
        {
            if(core.IsDocumentPlayingAudio||rest.Files.Any(file=>file.State==CoreWebView2DownloadState.InProgress)){rest.Since=DateTime.UtcNow;return BusyLook;}
            var (sleeps,leaves,next)=WebNap.Quiet(DateTime.UtcNow-rest.Since,rest.Played,WebWidgetCatalog.DefaultUnloadAfterIdleSeconds);
            if(!leaves&&!(sleeps&&rest.Played))return next;
            // A film goes on through a long silence, and a page asleep cannot be playing.
            if(rest.Played&&!core.IsSuspended&&await PagePlayers.Goes(core)){rest.Since=DateTime.UtcNow;return BusyLook;}
            if(!Here())return null;
            if(leaves)
            {
                string? place=WebWidgetCatalog.FindById(id) is {} known?PlaceOf(known,core):null;
                CloseLargeTab(id,evenPlaying:true);
                pageRests.Remove(id);
                if(place is not null)leftAt[id]=place;
                // One that is also watched for news goes on in its small window.
                WatchPages();
                return null;
            }
            if(!core.IsSuspended)await core.TrySuspendAsync();
            if(!exiting&&OnScreen(tab)){core.Resume();return null;}
            return next;
        }
        catch(Exception error) when(Gone(error)){return null;}
    }

    /// <summary>A film asked to fill the screen fills it, not only the panel.</summary>
    void FitFilm()
    {
        if(browserOverlay is null||exiting)return;
        bool whole;
        try{whole=webVisible&&browser?.CoreWebView2?.ContainsFullScreenElement==true;}
        catch(Exception error) when(Gone(error)){whole=false;}
        var screen=System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle).Bounds;
        browserOverlay.FillScreen(whole?new Int32Rect(screen.Left,screen.Top,screen.Width,screen.Height):null);
    }
}
