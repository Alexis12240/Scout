using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Glass;
namespace Scout;

public partial class MainWindow : IPageHolder
{
    LiquidBackdropCapture? awayGlass;
    Window? awayWindow;

    /// <summary>The live desktop is read for one small window at a time: the capsule that listens first, the widgets, then the page, then the notice.
    /// The others go frosted. With Scout on screen it is the same reading as the bar's; hidden, the window has its own.</summary>
    (LiquidBackdropCapture? Live,Brush Material,double Edge) SmallGlass(Window window)
    {
        bool contrast=SystemParameters.HighContrast;
        object? first=(object?)(talk is {Leaving:false}?talk:null)??(object?)(widgetsPanel is {HandedOver:false} widgets?widgets:null)??(object?)webWidget??(object?)countdownNotice??(object?)newsNotice??(object?)ownNotice??timerCapsule;
        var live=contrast||!glassLive||!ReferenceEquals(first,window)?null:IsVisible?liquidBackdrop:AwayGlass(window);
        var material=!contrast&&live is null?LiquidBrushes.CreateFrost(true)
            :window is NoticeWindow or TimerCapsule or TalkCapsule?LiquidBrushes.CreateBarGlass(LiquidBrushes.ActiveBackdropTint):LiquidBrushes.CreateWidgetsGlass(LiquidBrushes.ActiveBackdropTint);
        return (live,material,contrast?0:BarRim.Opacity);
    }

    /// <summary>What a small window reads by itself while Scout is hidden, or null when the desktop cannot be read now.</summary>
    LiquidBackdropCapture? AwayGlass(Window window)
    {
        if(liquidBackdrop is not {} main)return null;
        if(!ReferenceEquals(awayWindow,window))
        {
            DropAwayGlass();
            var made=new LiquidBackdropCapture(window){Power=main.Power,Prism=main.Prism,Dispersion=main.Dispersion,UseExcludeFromCapture=main.UseExcludeFromCapture};
            awayGlass=made;awayWindow=window;
            made.SetEnabled(true);
            made.StateChanged+=(_,_)=>Dispatcher.BeginInvoke(()=>{if(ReferenceEquals(awayGlass,made))RefreshSmallGlass();});
        }
        // Not yet on screen it is only waiting; with the battery saver or a remote session there is nothing to read.
        return awayGlass is {IsSuspended:true,SuspendReason:not ("window-hidden" or "no-hwnd")}?null:awayGlass;
    }

    void DropAwayGlass()
    {
        var gone=awayGlass;
        awayGlass=null;awayWindow=null;
        gone?.Dispose();
    }

    /// <summary>Shares the live desktop out again: one of the small windows came or went, or Scout did.</summary>
    void RefreshSmallGlass()
    {
        if(exiting)return;
        var companion=widgetsPanel?.Handle??IntPtr.Zero;
        if(webWidget is {} page)
        {
            var (live,material,edge)=SmallGlass(page);
            page.ShowGlass(live,material,edge);
            if(live is not null&&ReferenceEquals(live,liquidBackdrop))companion=page.Handle;
        }
        foreach(var notice in new[]{countdownNotice,newsNotice,ownNotice})
        {
            if(notice is null)continue;
            var (live,material,edge)=SmallGlass(notice);
            notice.ShowGlass(live,material,edge);
            if(live is not null&&ReferenceEquals(live,liquidBackdrop))companion=notice.Handle;
            notice.Follow(glide:true);
        }
        if(timerCapsule is {Leaving:false} capsule)
        {
            var (live,material,edge)=SmallGlass(capsule);
            capsule.ShowGlass(live,material,edge);
            if(live is not null&&ReferenceEquals(live,liquidBackdrop))companion=capsule.Handle;
        }
        if(talk is {Leaving:false} listening)
        {
            var (live,material,edge)=SmallGlass(listening);
            listening.ShowGlass(live,material,edge);
            if(live is not null&&ReferenceEquals(live,liquidBackdrop))companion=listening.Handle;
        }
        AskTimerRoom();
        // By now nobody draws with it.
        if(IsVisible||awayWindow is not null&&!ReferenceEquals(awayWindow,(object?)(talk is {Leaving:false}?talk:null)??(object?)webWidget??(object?)countdownNotice??(object?)newsNotice??(object?)ownNotice??timerCapsule))
        {
            bool had=awayGlass is not null;
            DropAwayGlass();
            // Letting go of it also put its window back in the picture, and the bar's reading must not see it.
            if(had&&companion!=IntPtr.Zero)liquidBackdrop?.Follow(companion);
        }
        FollowPages();
        if(liquidBackdrop is not {} backdrop||backdrop.Companion==companion)return;
        backdrop.Companion=companion;
        if(companion!=IntPtr.Zero)backdrop.RequestImmediateCapture();
    }

    void IPageHolder.FollowPages()=>FollowPages();

    /// <summary>Keeps every window with a web page out of the desktop the glass reads, or in it while the user takes a
    /// screenshot. Read as part of the desktop, each frame of the page would blur and draw all the glass again.</summary>
    internal void FollowPages()
    {
        if(IsVisible){FollowPagesNow();return;}
        // The windows that leave with Scout are still on their way out, and they must not change while they go.
        if(followQueued)return;
        followQueued=true;
        Dispatcher.BeginInvoke(()=>{followQueued=false;FollowPagesNow();},DispatcherPriority.Background);
    }

    bool followQueued;
    void FollowPagesNow()
    {
        if(exiting||liquidBackdrop is not {} main)return;
        var reading=IsVisible?main:awayGlass??main;
        var pages=new List<IntPtr>();
        foreach(Window window in OwnedWindows)
        {
            if(window is not (HwndOverlayWindow or BrowserPopupWindow))continue;
            var handle=new WindowInteropHelper(window).Handle;
            if(handle==IntPtr.Zero)continue;
            main.Follow(handle);
            if(window is HwndOverlayWindow)pages.Add(handle);
        }
        foreach(var window in webWidgets.Values)
        {
            window.FollowCapture(reading);
            if(window.IsVisible&&window.PageHandle is var page&&page!=IntPtr.Zero)pages.Add(page);
        }
        // Glass that may lie over a page needs all that is behind it.
        bool over=widgetsPanel is not null||countdownNotice is not null||newsNotice is not null||ownNotice is not null||timerCapsule is not null||talk is not null;
        reading.CoverWith(over?[]:[..pages]);
    }
}
