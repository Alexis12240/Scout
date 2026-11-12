using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
namespace Scout;
internal static class WindowMaterial
{
    [StructLayout(LayoutKind.Sequential)]struct Margins{public int Left,Right,Top,Bottom;}
    [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);
    [DllImport("dwmapi.dll")]static extern int DwmExtendFrameIntoClientArea(IntPtr window,ref Margins margins);
    [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out int value,int size);
    internal static bool Apply(Window window,bool requested,int tint,out string status)
    {
        bool transparency=true;
        try{using var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");transparency=key?.GetValue("EnableTransparency") is not int value||value!=0;}catch{}
        bool supported=OperatingSystem.IsWindowsVersionAtLeast(10,0,22621);
        bool enabled=requested&&supported&&transparency&&!SystemParameters.HighContrast&&!window.AllowsTransparency;
        var handle=new WindowInteropHelper(window).Handle;
        var source=handle==IntPtr.Zero?null:HwndSource.FromHwnd(handle);
        int result=-1;
        if(source is not null&&supported)
        {
            // WPF borderless windows can disable non-client composition.
            // Enable it before glass, and clear the render target before DWM runs.
            int policy=2;DwmSetWindowAttribute(source.Handle,2,ref policy,4);
            int dark=1;DwmSetWindowAttribute(source.Handle,20,ref dark,4);
            // Reset a caption color previously supplied by a theme. It paints
            // an opaque strip even when WM_NCCALCSIZE exposes the full client.
            int caption=-1;DwmSetWindowAttribute(source.Handle,35,ref caption,4);
            int corners=2;DwmSetWindowAttribute(source.Handle,33,ref corners,4);
            int border=-2;DwmSetWindowAttribute(source.Handle,34,ref border,4);
            source.CompositionTarget.BackgroundColor=enabled?Colors.Transparent:Color.FromRgb(32,32,36);
            var margins=enabled?new Margins{Left=-1,Right=-1,Top=-1,Bottom=-1}:new Margins();
            int frame=DwmExtendFrameIntoClientArea(source.Handle,ref margins);
            int kind=enabled&&frame==0?3:1;
            result=DwmSetWindowAttribute(source.Handle,38,ref kind,4);
            enabled=enabled&&frame==0&&result==0;
            if(!enabled){kind=1;DwmSetWindowAttribute(source.Handle,38,ref kind,4);source.CompositionTarget.BackgroundColor=Color.FromRgb(32,32,36);}
        }
        else enabled=false;
        int actual=0,nc=0;
        if(source is not null&&supported){DwmGetWindowAttribute(source.Handle,38,out actual,4);DwmGetWindowAttribute(source.Handle,1,out nc,4);}
        status=enabled?$"Acrylic aceptado · DWM tipo {actual} · composición NC {nc} · tinte {Math.Clamp(tint,30,85)}% (Windows puede limitar el efecto por accesibilidad o ahorro de energía)":!requested?"Fondo sólido seleccionado":!supported?"Requiere Windows 11 22H2":!transparency?"Transparencia desactivada en Windows":SystemParameters.HighContrast?"Alto contraste activo":$"Fondo sólido · DWM 0x{result:X8}";
        return enabled;
    }
    internal static Brush Tint(bool enabled,int tint)=>new SolidColorBrush(enabled?Color.FromArgb((byte)(Math.Clamp(tint,30,85)*255/100),24,25,31):Color.FromRgb(32,32,36));
}
