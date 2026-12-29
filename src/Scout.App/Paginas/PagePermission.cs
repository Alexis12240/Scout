using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Scout.Core;
namespace Scout;

/// <summary>A page never reads what was copied, nor sends notices, without asking first. The answer is kept with its session.</summary>
internal static class PagePermission
{
    /// <summary>The checks answer here in place of the user.</summary>
    internal static Func<Window,Question,bool> Answer=(owner,question)=>ConfirmDialog.Ask(owner,question);

    /// <summary>It lives with the session of the pages, so erasing one erases the other.</summary>
    internal static PagePermissions Kept{get;}=new(Path.Combine(ScoutSettings.DataDirectory,"WebProfile","permissions.json"));

    /// <summary>What is being asked right now; a page may insist while the question is open.</summary>
    static readonly HashSet<string> asking=[];

    /// <param name="owner">The window that shows the page, or none when nobody is looking at it.</param>
    internal static void Watch(CoreWebView2 core,Func<Window?> owner)=>core.PermissionRequested+=(_,e)=>
    {
        if(e.PermissionKind is not (CoreWebView2PermissionKind.ClipboardRead or CoreWebView2PermissionKind.Notifications))return;
        // Until there is an answer it is no, and that no is not kept.
        e.State=CoreWebView2PermissionState.Deny;e.SavesInProfile=false;
        if(PagePermissions.SiteOf(e.Uri) is not {} site)return;
        var what=e.PermissionKind==CoreWebView2PermissionKind.ClipboardRead?PageAsk.Copied:PageAsk.Notices;
        if(Kept.Of(site,what) is {} already)
        {
            e.State=already?CoreWebView2PermissionState.Allow:CoreWebView2PermissionState.Deny;e.SavesInProfile=true;
            return;
        }
        if(owner() is null)return;
        string key=what+" "+site;
        if(!asking.Add(key))return;
        var question=About(e.PermissionKind,WebAddress.Domain(site));
        var wait=e.GetDeferral();
        // A dialog inside the event of the browser would stop the browser itself.
        Application.Current.Dispatcher.BeginInvoke(()=>
        {
            try
            {
                if(owner() is not {IsVisible:true} window)return;
                bool yes=Answer(window,question);
                e.State=yes?CoreWebView2PermissionState.Allow:CoreWebView2PermissionState.Deny;
                e.SavesInProfile=true;
                Kept.Answered(site,what,yes);
            }
            // The page may close with the question open.
            catch(Exception error) when(error is COMException or InvalidOperationException or ObjectDisposedException){}
            finally
            {
                asking.Remove(key);
                try{wait.Complete();}catch(Exception error) when(error is COMException or InvalidOperationException or ObjectDisposedException){}
            }
        });
    };

    /// <summary>Gives the browser what was changed in Settings, and takes note of what it already had.</summary>
    /// <returns>False if this page could not do it.</returns>
    internal static async Task<bool> Sync(CoreWebView2 core)
    {
        try
        {
            var profile=core.Profile;
            foreach(var one in Kept.Waiting)
            {
                await profile.SetPermissionStateAsync(one.What==PageAsk.Copied?CoreWebView2PermissionKind.ClipboardRead:CoreWebView2PermissionKind.Notifications,one.Site,
                    one.Allowed switch{true=>CoreWebView2PermissionState.Allow,false=>CoreWebView2PermissionState.Deny,_=>CoreWebView2PermissionState.Default});
                Kept.Applied(one);
            }
            foreach(var one in await profile.GetNonDefaultPermissionSettingsAsync())
                if(one.PermissionKind is CoreWebView2PermissionKind.ClipboardRead or CoreWebView2PermissionKind.Notifications&&one.PermissionState!=CoreWebView2PermissionState.Default&&PagePermissions.SiteOf(one.PermissionOrigin) is {} site)
                    Kept.Learn(site,one.PermissionKind==CoreWebView2PermissionKind.ClipboardRead?PageAsk.Copied:PageAsk.Notices,one.PermissionState==CoreWebView2PermissionState.Allow);
            return true;
        }
        catch(Exception error) when(error is COMException or InvalidOperationException or ArgumentException or NotImplementedException or ObjectDisposedException)
        {
            FailureLog.RecordTolerated(error,"page-permissions");
            return false;
        }
    }

    internal static Question About(CoreWebView2PermissionKind kind,string site)=>kind==CoreWebView2PermissionKind.ClipboardRead
        ?new(UiText.Get(UiStrings.PermissionCopied,site),UiText.Get(UiStrings.PermissionCopiedAfter),UiText.Get(UiStrings.PermissionAllow),Refuse:UiText.Get(UiStrings.PermissionRefuse))
        :new(UiText.Get(UiStrings.PermissionNotices,site),UiText.Get(UiStrings.PermissionNoticesAfter),UiText.Get(UiStrings.PermissionAllow),Refuse:UiText.Get(UiStrings.PermissionRefuse));
}
