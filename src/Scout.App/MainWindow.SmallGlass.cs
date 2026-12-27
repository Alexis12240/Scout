using System;
using System.Windows;
using System.Windows.Media;
using Scout.Glass;
namespace Scout;

public partial class MainWindow
{
    LiquidBackdropCapture? awayGlass;
    Window? awayWindow;

    /// <summary>The live desktop is read for one small window at a time: the widgets first, then the page, then the notice.
    /// The others go frosted. With Scout on screen it is the same reading as the bar's; hidden, the window has its own.</summary>
    (LiquidBackdropCapture? Live,Brush Material,double Edge) SmallGlass(Window window)
    {
        bool contrast=SystemParameters.HighContrast;
        object? first=(object?)widgetsPanel??(object?)webWidget??(object?)countdownNotice??(object?)newsNotice??ownNotice;
        var live=contrast||!glassLive||!ReferenceEquals(first,window)?null:IsVisible?liquidBackdrop:AwayGlass(window);
        var material=!contrast&&live is null?LiquidBrushes.CreateFrost(true)
            :window is NoticeWindow?LiquidBrushes.CreateBarGlass(LiquidBrushes.ActiveBackdropTint):LiquidBrushes.CreateWidgetsGlass(LiquidBrushes.ActiveBackdropTint);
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
            notice.Follow();
        }
        // By now nobody draws with it.
        if(IsVisible||awayWindow is not null&&!ReferenceEquals(awayWindow,(object?)webWidget??(object?)countdownNotice??(object?)newsNotice??ownNotice))
        {
            bool had=awayGlass is not null;
            DropAwayGlass();
            // Letting go of it also put its window back in the picture, and the bar's reading must not see it.
            if(had&&companion!=IntPtr.Zero)liquidBackdrop?.Follow(companion);
        }
        if(liquidBackdrop is not {} backdrop||backdrop.Companion==companion)return;
        backdrop.Companion=companion;
        if(companion!=IntPtr.Zero)backdrop.RequestImmediateCapture();
    }
}
