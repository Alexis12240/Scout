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
    string backdropStatus="No solicitado";
    bool backdropRefreshQueued;
    void QueueBackdropRefresh()
    {
        if(source is null||backdropRefreshQueued||exiting)return;
        backdropRefreshQueued=true;
        Dispatcher.BeginInvoke(new Action(()=>{backdropRefreshQueued=false;if(!exiting)ApplyBackdrop();}),System.Windows.Threading.DispatcherPriority.Render);
    }
    void ApplyBackdrop()
    {
        if(source is null || Surface is null)return;
        backdropApplications++;
        bool supported=OperatingSystem.IsWindowsVersionAtLeast(10,0,22621);
        bool transparency=true;try{using var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");transparency=key?.GetValue("EnableTransparency") is not int value||value!=0;}catch{}
        int kind=settings.UseBackdrop&&!SystemParameters.HighContrast&&supported&&transparency ? 3 : 1;
        bool enabled=false;
        if(supported)
        {
            int dark=1;DwmSetWindowAttribute(source.Handle,20,ref dark,4);
            int corners=2;DwmSetWindowAttribute(source.Handle,33,ref corners,4);
            enabled=kind==3 && DwmSetWindowAttribute(source.Handle,38,ref kind,4)==0;
            if(!enabled){kind=1;DwmSetWindowAttribute(source.Handle,38,ref kind,4);}
            int border=-2;DwmSetWindowAttribute(source.Handle,34,ref border,4);
            var margins=enabled ? new Margins{Left=-1,Right=-1,Top=-1,Bottom=-1} : new Margins();
            if(DwmExtendFrameIntoClientArea(source.Handle,ref margins)!=0)enabled=false;
            if(!enabled)
            {
                kind=1;DwmSetWindowAttribute(source.Handle,38,ref kind,4);

                margins=new Margins();DwmExtendFrameIntoClientArea(source.Handle,ref margins);
            }
        }
        source.CompositionTarget.BackgroundColor=enabled ? Colors.Transparent : Color.FromRgb(32,32,36);
        backdropStatus=enabled?$"Desktop Acrylic solicitado · oscurecimiento {Math.Clamp(settings.BackdropTint,30,85)}% · apariencia dependiente de Windows":!settings.UseBackdrop?"Fondo sólido seleccionado":!supported?"Fondo sólido: requiere Windows 11 build 22621 o posterior":!transparency?"Fondo sólido: Efectos de transparencia desactivados en Windows":SystemParameters.HighContrast?"Fondo sólido: alto contraste activo":"Fondo sólido: Windows no aceptó el efecto de DWM";
        Background=Brushes.Transparent;
        Surface.Background=new SolidColorBrush(enabled ? Color.FromArgb((byte)(Math.Clamp(settings.BackdropTint,30,85)*255/100),24,25,31) : Color.FromRgb(32,32,36));
        RefreshFrame();
    }
}
