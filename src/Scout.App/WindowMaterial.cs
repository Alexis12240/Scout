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
        // Unreadable personalization keeps the default: material stays requested.
        try{using var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");transparency=key?.GetValue("EnableTransparency") is not int value||value!=0;}catch{}
        bool supported=OperatingSystem.IsWindowsVersionAtLeast(10,0,22621);
        bool enabled=requested&&supported&&transparency&&!ThemePalette.HighContrast&&!window.AllowsTransparency;
        var handle=new WindowInteropHelper(window).Handle;
        var source=handle==IntPtr.Zero?null:HwndSource.FromHwnd(handle);
        int result=-1;
        if(source is not null&&supported)
        {
            // WPF borderless windows can disable non-client composition.
            // Enable it before glass, and clear the render target before DWM runs.
            int policy=2;DwmSetWindowAttribute(source.Handle,2,ref policy,4);
            int dark=ThemePalette.IsDark?1:0;DwmSetWindowAttribute(source.Handle,20,ref dark,4);
            // Reset a caption color previously supplied by a theme. It paints
            // an opaque strip even when WM_NCCALCSIZE exposes the full client.
            int caption=-1;DwmSetWindowAttribute(source.Handle,35,ref caption,4);
            int corners=2;DwmSetWindowAttribute(source.Handle,33,ref corners,4);
            int border=-2;DwmSetWindowAttribute(source.Handle,34,ref border,4);
            source.CompositionTarget.BackgroundColor=enabled?Colors.Transparent:ThemePalette.SurfaceColor;
            var margins=enabled?new Margins{Left=-1,Right=-1,Top=-1,Bottom=-1}:new Margins();
            int frame=DwmExtendFrameIntoClientArea(source.Handle,ref margins);
            int kind=enabled&&frame==0?3:1;
            result=DwmSetWindowAttribute(source.Handle,38,ref kind,4);
            enabled=enabled&&frame==0&&result==0;
            if(!enabled){kind=1;DwmSetWindowAttribute(source.Handle,38,ref kind,4);source.CompositionTarget.BackgroundColor=ThemePalette.SurfaceColor;}
        }
        else enabled=false;
        int actual=0,nc=0;
        if(source is not null&&supported)
        {
            DwmGetWindowAttribute(source.Handle,38,out actual,4);DwmGetWindowAttribute(source.Handle,1,out nc,4);
            // A successful request is not proof that the compositor retained it.
            // Publish the actual fallback and use the same solid client surface.
            if(enabled&&(actual!=3||nc!=1))
            {
                enabled=false;int none=1;DwmSetWindowAttribute(source.Handle,38,ref none,4);
                var reset=new Margins();DwmExtendFrameIntoClientArea(source.Handle,ref reset);
                source.CompositionTarget.BackgroundColor=ThemePalette.SurfaceColor;
            }
        }
        string lang=Scout.Core.ScoutLocalization.CurrentLanguage;
        status=enabled?Scout.Core.ScoutLocalization.Get(Scout.Core.UiStrings.BackdropAcrylicAccepted,lang,actual,nc,Math.Clamp(tint,30,85)):!requested?Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.BackdropSolidSelected,lang):!supported?Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.BackdropRequiresWin11,lang):!transparency?Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.BackdropTransparencyDisabled,lang):ThemePalette.HighContrast?Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.BackdropHighContrast,lang):window.AllowsTransparency?Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.BackdropTransparentWindow,lang):Scout.Core.ScoutLocalization.Get(Scout.Core.UiStrings.BackdropSolidDwm,lang,actual,nc,result);
        return enabled;
    }
    internal static Brush Tint(bool enabled,int tint)
    {
        var surface=ThemePalette.SurfaceColor;
        // This is the user's tint opacity, not total material opacity. DWM owns
        // the blurred backdrop below it; never silently replace the slider value.
        byte alpha=enabled?(byte)(Math.Clamp(tint,30,85)*255/100):byte.MaxValue;
        return new SolidColorBrush(Color.FromArgb(alpha,surface.R,surface.G,surface.B));
    }
}
