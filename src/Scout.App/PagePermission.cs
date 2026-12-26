using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Scout.Core;
namespace Scout;

/// <summary>A page never reads what was copied, nor sends notices, without asking first. The answer is kept with its session.</summary>
internal static class PagePermission
{
    /// <summary>The checks answer here in place of the user.</summary>
    internal static Func<Window,Question,bool> Answer=ConfirmDialog.Ask;

    /// <summary>What is being asked right now; a page may insist while the question is open.</summary>
    static readonly HashSet<string> asking=[];

    /// <param name="owner">The window that shows the page, or none when nobody is looking at it.</param>
    internal static void Watch(CoreWebView2 core,Func<Window?> owner)=>core.PermissionRequested+=(_,e)=>
    {
        if(e.PermissionKind is not (CoreWebView2PermissionKind.ClipboardRead or CoreWebView2PermissionKind.Notifications))return;
        // Until there is an answer it is no, and that no is not kept.
        e.State=CoreWebView2PermissionState.Deny;e.SavesInProfile=false;
        if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var site)||site.Scheme!=Uri.UriSchemeHttps||owner() is null)return;
        string key=e.PermissionKind+" "+site.Host;
        if(!asking.Add(key))return;
        var question=About(e.PermissionKind,site.Host);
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

    internal static Question About(CoreWebView2PermissionKind kind,string site)=>kind==CoreWebView2PermissionKind.ClipboardRead
        ?new(UiText.Get(UiStrings.PermissionCopied,site),UiText.Get(UiStrings.PermissionCopiedAfter),UiText.Get(UiStrings.PermissionAllow),Refuse:UiText.Get(UiStrings.PermissionRefuse))
        :new(UiText.Get(UiStrings.PermissionNotices,site),UiText.Get(UiStrings.PermissionNoticesAfter),UiText.Get(UiStrings.PermissionAllow),Refuse:UiText.Get(UiStrings.PermissionRefuse));
}
