using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
namespace Scout;
public partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential)]struct Margins{public int Left,Right,Top,Bottom;}
    [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);
    [DllImport("dwmapi.dll")]static extern int DwmExtendFrameIntoClientArea(IntPtr window,ref Margins margins);
    void ApplyBackdrop()
    {
        if(source is null || Surface is null)return;
        bool supported=OperatingSystem.IsWindowsVersionAtLeast(10,0,22621);
        int kind=settings.UseBackdrop&&!SystemParameters.HighContrast&&supported ? 3 : 1;
        bool enabled=false;
        if(supported)
        {
            int dark=1;DwmSetWindowAttribute(source.Handle,20,ref dark,4);
            enabled=kind==3 && DwmSetWindowAttribute(source.Handle,38,ref kind,4)==0;
            if(!enabled){kind=1;DwmSetWindowAttribute(source.Handle,38,ref kind,4);}
            var margins=enabled ? new Margins{Left=-1,Right=-1,Top=-1,Bottom=-1} : new Margins();
            if(DwmExtendFrameIntoClientArea(source.Handle,ref margins)!=0)enabled=false;
        }
        source.CompositionTarget.BackgroundColor=enabled ? Colors.Transparent : Color.FromRgb(32,32,36);
        Surface.Background=new SolidColorBrush(enabled ? Color.FromArgb(200,32,32,36) : Color.FromRgb(32,32,36));
    }
}
