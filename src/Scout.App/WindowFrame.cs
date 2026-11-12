using System;
using System.Runtime.InteropServices;
using System.Windows;
namespace Scout;
public partial class MainWindow
{
    [DllImport("user32.dll",SetLastError=true)]static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll",EntryPoint="DefWindowProcW")]static extern IntPtr FrameDefWindowProc(IntPtr window,int message,IntPtr wParam,IntPtr lParam);
    void RefreshFrame(){if(source is not null)SetWindowPos(source.Handle,IntPtr.Zero,0,0,0,0,0x0037);}
    // A full client area avoids WindowChrome's native caption/glass strip.
    // DWM still supplies the backdrop; WPF paints a single border over it.
    IntPtr FrameMessage(int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if(message==0x0083){handled=true;return IntPtr.Zero;} // WM_NCCALCSIZE
        // WM_NCACTIVATE controls frame appearance, not keyboard activation (WM_ACTIVATE).
        // Keep the client-drawn acrylic frame visually active when focus moves away.
        // Do not call Activate/SetForegroundWindow: the other application keeps focus.
        if(message==0x0086&&source is not null&&WindowState!=WindowState.Minimized)
        {handled=true;return FrameDefWindowProc(source.Handle,message,UseGlass?new IntPtr(1):wParam,new IntPtr(-1));}
        if(message!=0x0084||WindowState!=WindowState.Normal||ResizeMode!=ResizeMode.CanResize)return IntPtr.Zero;
        long packed=lParam.ToInt64();var point=PointFromScreen(new Point((short)(packed&0xFFFF),(short)((packed>>16)&0xFFFF)));
        const double edge=6;bool left=point.X<edge,right=point.X>=ActualWidth-edge,top=point.Y<edge,bottom=point.Y>=ActualHeight-edge;
        int hit=top&&left?13:top&&right?14:bottom&&left?16:bottom&&right?17:left?10:right?11:top?12:bottom?15:0;
        if(hit!=0){handled=true;return new IntPtr(hit);}return IntPtr.Zero;
    }
}
