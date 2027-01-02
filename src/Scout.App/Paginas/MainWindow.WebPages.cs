using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Scout.Core;
namespace Scout;

/// <summary>What the large panel and the small windows have in common: one session for each page, and one place at a time.</summary>
public partial class MainWindow
{
    /// <summary>One profile for both, so signing in once is enough.</summary>
    static string BrowserProfile=>Path.Combine(ScoutSettings.DataDirectory,"WebProfile");

    /// <summary>Closes the page in the large panel before it opens in a small window; some only work in one place. False when
    /// it is playing, and then it stays.</summary>
    bool CloseLargeTab(string page,bool evenPlaying=false)
    {
        leftAt.Remove(page);
        if(!webTabs.TryGetValue(page,out var tab))return true;
        if(!evenPlaying&&Plays(tab.CoreWebView2))return false;
        if(ReferenceEquals(browser,tab))
        {
            if(webVisible)ReturnToLauncher();
            browserOverlay?.DetachAndHide();BrowserHost.Children.Clear();
            browser=null;browserInitialization=null;activeWebTabId="browser";
        }
        webTabs.Remove(page);webTabInits.Remove(page);webTabOrder.RemoveAll(id=>string.Equals(id,page,StringComparison.OrdinalIgnoreCase));
        try{tab.Dispose();}catch(Exception error) when(Gone(error)){}
        return true;
    }

    /// <summary>The pages that may be behind the music, the one heard now first, and then the last one that was.</summary>
    IReadOnlyList<CoreWebView2> Players()
    {
        var pages=webTabs.Values.Select(tab=>tab.CoreWebView2).Concat(webWidgets.Values.Select(window=>window.Player)).OfType<CoreWebView2>().ToArray();
        return [..pages.OrderByDescending(Plays).ThenByDescending(page=>ReferenceEquals(page,lastMusic))];
    }

    /// <summary>A page asleep does not hear the media keys of Windows.</summary>
    async Task ResumeSuspendedWebTabsAsync()
    {
        if(exiting||Dispatcher.HasShutdownStarted)return;
        bool woke=await Dispatcher.InvokeAsync(()=>
        {
            if(exiting)return false;
            var asleep=Players().Where(Wake).ToArray();
            // Whatever ends up in silence goes back to sleep.
            foreach(var (id,tab) in webTabs)if(asleep.Contains(tab.CoreWebView2))RestOf(id).Since=DateTime.UtcNow;
            if(asleep.Length>0)PagesMoved();
            return asleep.Length>0;
        });
        if(woke)await Task.Delay(60).ConfigureAwait(false);
    }

    /// <summary>Asks the pages themselves, one after another, until one has something to play or pause.</summary>
    internal async Task<bool> TryTogglePlayPauseWebTabAsync()
    {
        foreach(var core in Players())
        {
            if(exiting)return false;
            if(Wake(core))await Task.Delay(60);
            await using var page=await PlayersOf(core);
            if(page is null)continue;
            try{await page.Set(!await page.Playing());return true;}
            catch(Exception error) when(PageSilent(error)){}
        }
        return false;
    }

    static bool Plays(CoreWebView2? page)
    {
        try{return page is not null&&PageSound.Of(page).Sounds;}
        catch(Exception error) when(Gone(error)){return false;}
    }

    static bool Wake(CoreWebView2 page)
    {
        try{if(!page.IsSuspended)return false;page.Resume();return true;}
        catch(Exception error) when(Gone(error)){return false;}
    }

    // The browser may go away between two calls.
    void ConnectPermissions(PreferencesWindow dialog)
    {
        dialog.PermissionsNow=()=>PagePermission.Kept.Shown(settings.EnabledWebWidgets);
        dialog.ChangePermission=(site,what,allowed)=>{PagePermission.Kept.Change(site,what,allowed);SyncPermissions().Observe("page-permissions");};
        PagePermission.Kept.Changed-=RefreshPermissions;PagePermission.Kept.Changed+=RefreshPermissions;
        dialog.RefreshPermissions();
        // Whatever was answered before Scout kept its own list.
        SyncPermissions().Observe("page-permissions");
    }

    void RefreshPermissions(){if(!exiting)activePreferences?.RefreshPermissions();}

    /// <summary>Any open page speaks for the whole profile. With none, it waits until one opens.</summary>
    async Task SyncPermissions()
    {
        foreach(var core in webTabs.Values.Select(tab=>tab.CoreWebView2).Concat(webWidgets.Values.Select(window=>window.Core)).OfType<CoreWebView2>().ToArray())
            if(await PagePermission.Sync(core))return;
    }

    static bool Gone(Exception error)=>error is COMException or InvalidOperationException or ObjectDisposedException;
}
