using System;
using System.Windows;
using System.Windows.Media;
using Scout.Glass;
namespace Scout;

public partial class MainWindow
{
    /// <summary>The live desktop is only read while Scout is on screen, and for one more window at a time: the widgets
    /// first, then the page, then the notice. The others go frosted.</summary>
    (LiquidBackdropCapture? Live,Brush Material,double Edge) SmallGlass(Window window)
    {
        bool contrast=SystemParameters.HighContrast;
        object? first=(object?)widgetsPanel??(object?)webWidget??(object?)countdownNotice??(object?)newsNotice??agendaNotice;
        var live=!contrast&&glassLive&&IsVisible&&ReferenceEquals(first,window)?liquidBackdrop:null;
        var material=!contrast&&live is null?LiquidBrushes.CreateFrost(true)
            :window is NoticeWindow?LiquidBrushes.CreateBarGlass(LiquidBrushes.ActiveBackdropTint):LiquidBrushes.CreateWidgetsGlass(LiquidBrushes.ActiveBackdropTint);
        return (live,material,contrast?0:BarRim.Opacity);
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
            if(live is not null)companion=page.Handle;
        }
        foreach(var notice in new[]{countdownNotice,newsNotice,agendaNotice})
        {
            if(notice is null)continue;
            var (live,material,edge)=SmallGlass(notice);
            notice.ShowGlass(live,material,edge);
            if(live is not null)companion=notice.Handle;
            notice.Follow();
        }
        if(liquidBackdrop is not {} backdrop||backdrop.Companion==companion)return;
        backdrop.Companion=companion;
        if(companion!=IntPtr.Zero)backdrop.RequestImmediateCapture();
    }
}
