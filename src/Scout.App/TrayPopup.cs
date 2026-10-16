using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
namespace Scout;
internal sealed class TrayPopup : Window
{
    bool closing;
    [DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll",EntryPoint="DefWindowProcW")]static extern IntPtr DefWindowProc(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);
    internal void Dismiss(){if(!closing)Close();}
    protected override void OnClosing(CancelEventArgs e)
    {
        closing=true;
        base.OnClosing(e);
        if(e.Cancel)closing=false;
    }
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var source=HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        source.AddHook((IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)=>
        {
            // Full client area: do not leave a native opaque caption above acrylic.
            if(message==0x83){handled=true;return IntPtr.Zero;}
            if(message==0x86){handled=true;return DefWindowProc(hwnd,message,wParam,new IntPtr(-1));}
            return IntPtr.Zero;
        });
        SetWindowPos(source.Handle,IntPtr.Zero,0,0,0,0,0x0037);
    }
}
