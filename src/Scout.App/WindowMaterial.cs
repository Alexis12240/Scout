using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
namespace Scout;
internal static class WindowMaterial
{
    readonly record struct MaterialKey(IntPtr Handle,bool Requested,int Tint,bool IsDark,bool HighContrast,Color SurfaceColor,bool AllowsTransparency,bool Transparency,string Language);
    sealed class CachedMaterial
    {
        public MaterialKey Key;
        public bool Enabled;
        public string Status="";
    }
    static readonly ConditionalWeakTable<Window,CachedMaterial> appliedCache=new();
    static bool? cachedTransparency;
    static (byte Alpha,Color Surface,Brush Brush)? lastTintBrush;

    [StructLayout(LayoutKind.Sequential)]struct Margins{public int Left,Right,Top,Bottom;}
    [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);
    [DllImport("dwmapi.dll")]static extern int DwmExtendFrameIntoClientArea(IntPtr window,ref Margins margins);
    [DllImport("dwmapi.dll")]static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out int value,int size);

    /// <summary>A cloaked window is laid out, drawn and composed as usual, but DWM does not put it on screen.</summary>
    internal static bool Cloak(IntPtr window,bool cloaked)
    {
        int value=cloaked?1:0;
        return DwmSetWindowAttribute(window,13,ref value,sizeof(int))==0;
    }

    internal static void InvalidateSystemSettings()=>cachedTransparency=null;

    /// <summary>Windows' own "Transparency effects" switch.</summary>
    internal static bool TransparencyEnabled=>ReadTransparency(false);

    static bool ReadTransparency(bool refresh)
    {
        if(!refresh&&cachedTransparency is bool known)return known;
        bool transparency=true;
        // Unreadable personalization keeps the default: material stays requested.
        try{using var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");transparency=key?.GetValue("EnableTransparency") is not int value||value!=0;}catch{}
        cachedTransparency=transparency;
        return transparency;
    }

    internal static bool Apply(Window window,bool requested,int tint,out string status)=>Apply(window,requested,tint,out status,force:false);

    internal static bool Apply(Window window,bool requested,int tint,out string status,bool force)
    {
        bool transparency=ReadTransparency(force);
        var handle=new WindowInteropHelper(window).Handle;
        bool isDark=ThemePalette.IsDark;
        bool highContrast=ThemePalette.HighContrast||SystemParameters.HighContrast;
        var surfaceColor=ThemePalette.SurfaceColor;
        bool allowsTransparency=Glass.PerPixelAlpha.Owns(window);
        string lang=Scout.Core.ScoutLocalization.CurrentLanguage;
        var key=new MaterialKey(handle,requested,tint,isDark,highContrast,surfaceColor,allowsTransparency,transparency,lang);
        if(!force&&appliedCache.TryGetValue(window,out var cached)&&cached.Key==key)
        {
            status=cached.Status;
            return cached.Enabled;
        }
        bool supported=OperatingSystem.IsWindowsVersionAtLeast(10,0,22621);
        bool enabled=requested&&supported&&transparency&&!highContrast&&!allowsTransparency;
        var source=handle==IntPtr.Zero?null:HwndSource.FromHwnd(handle);
        if(allowsTransparency)
        {
            // Windows that paint their own alpha (see PerPixelAlpha) own their per-pixel alpha stage and
            // must never have DWM Acrylic or an opaque composition target painted behind gaps.
            if(source?.CompositionTarget is not null)source.CompositionTarget.BackgroundColor=Colors.Transparent;
            bool layeredActive=requested&&transparency&&!highContrast;
            status=layeredActive
                ?Scout.Core.ScoutLocalization.Get(Scout.Core.UiStrings.SettingsBackdropActive,lang,Math.Clamp(tint,30,85))
                :!requested?Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.BackdropSolidSelected,lang)
                :!transparency?Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.BackdropTransparencyDisabled,lang)
                :Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.BackdropHighContrast,lang);
            var layeredEntry=appliedCache.GetOrCreateValue(window);
            layeredEntry.Key=key;
            layeredEntry.Enabled=layeredActive;
            layeredEntry.Status=status;
            return layeredActive;
        }
        int result=-1;
        if(source is not null&&supported)
        {
            // WPF borderless windows can disable non-client composition.
            // Enable it before glass, and clear the render target before DWM runs.
            int policy=2;DwmSetWindowAttribute(source.Handle,2,ref policy,4);
            int dark=isDark?1:0;DwmSetWindowAttribute(source.Handle,20,ref dark,4);
            // Reset a caption color previously supplied by a theme. It paints
            // an opaque strip even when WM_NCCALCSIZE exposes the full client.
            int caption=-1;DwmSetWindowAttribute(source.Handle,35,ref caption,4);
            int corners=2;DwmSetWindowAttribute(source.Handle,33,ref corners,4);
            int border=-2;DwmSetWindowAttribute(source.Handle,34,ref border,4);
            source.CompositionTarget.BackgroundColor=enabled?Colors.Transparent:surfaceColor;
            var margins=enabled?new Margins{Left=-1,Right=-1,Top=-1,Bottom=-1}:new Margins();
            int frame=DwmExtendFrameIntoClientArea(source.Handle,ref margins);
            int kind=enabled&&frame==0?3:1;
            result=DwmSetWindowAttribute(source.Handle,38,ref kind,4);
            enabled=enabled&&frame==0&&result==0;
            if(!enabled){kind=1;DwmSetWindowAttribute(source.Handle,38,ref kind,4);source.CompositionTarget.BackgroundColor=surfaceColor;}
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
                source.CompositionTarget.BackgroundColor=surfaceColor;
            }
        }
        status=enabled?Scout.Core.ScoutLocalization.Get(Scout.Core.UiStrings.BackdropAcrylicAccepted,lang,actual,nc,Math.Clamp(tint,30,85)):!requested?Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.BackdropSolidSelected,lang):!supported?Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.BackdropRequiresWin11,lang):!transparency?Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.BackdropTransparencyDisabled,lang):highContrast?Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.BackdropHighContrast,lang):allowsTransparency?Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.BackdropTransparentWindow,lang):Scout.Core.ScoutLocalization.Get(Scout.Core.UiStrings.BackdropSolidDwm,lang,actual,nc,result);
        var entry=appliedCache.GetOrCreateValue(window);
        entry.Key=key;
        entry.Enabled=enabled;
        entry.Status=status;
        return enabled;
    }
    /// <param name="height">Height of the window, because its dark top is as tall as a title and not a share of it.</param>
    internal static Brush Tint(bool enabled,int tint,double height)
    {
        if(enabled&&ThemePalette.IsDark)return Glass.BlackGlass.Window(Math.Clamp(tint,30,85),height);
        var surface=ThemePalette.SurfaceColor;
        // This is the user's tint opacity, not total material opacity. DWM owns
        // the blurred backdrop below it; never silently replace the slider value.
        byte alpha=enabled?(byte)(Math.Clamp(tint,30,85)*255/100):byte.MaxValue;
        if(lastTintBrush is { } cached&&cached.Alpha==alpha&&cached.Surface==surface)return cached.Brush;
        var brush=new SolidColorBrush(Color.FromArgb(alpha,surface.R,surface.G,surface.B));
        brush.Freeze();
        lastTintBrush=(alpha,surface,brush);
        return brush;
    }
}
