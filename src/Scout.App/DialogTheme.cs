using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
namespace Scout;
internal static class DialogTheme
{
    [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr handle,int attribute,ref int value,int size);
    internal static void Apply(Window window)
    {
        if(window is MainWindow)return;
        var work=SystemParameters.WorkArea;window.MaxWidth=work.Width;window.MaxHeight=work.Height;
        window.Width=Math.Min(window.Width,work.Width);window.Height=Math.Min(window.Height,work.Height);
        var handle=new WindowInteropHelper(window).Handle;if(handle==IntPtr.Zero)return;
        int dark=ThemePalette.IsDark?1:0;DwmSetWindowAttribute(handle,20,ref dark,4);
        // A fixed caption color also paints a solid band on a full-client HWND.
        // Leave caption policy to DWM; Scout confirmations draw their own header.
        if(OperatingSystem.IsWindowsVersionAtLeast(10,0,22000)){int caption=-1;DwmSetWindowAttribute(handle,35,ref caption,4);}
        if(Application.Current.MainWindow is MainWindow scout)
        {
            if(window is MaterialWindow material){material.SetMaterial(scout.UseGlass,scout.GlassTint);return;}
            bool enabled=WindowMaterial.Apply(window,scout.UseGlass,scout.GlassTint,out _);
            window.Background=WindowMaterial.Tint(enabled,scout.GlassTint,window.ActualHeight>0?window.ActualHeight:window.Height);
        }
    }
}
