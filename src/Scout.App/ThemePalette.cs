using System;
using System.Windows;
using System.Windows.Media;
using Scout.Core;
namespace Scout;

internal readonly record struct ThemeEnvironment(bool SystemLight,bool HighContrast);
internal static class ThemePalette
{
    internal static event Action? Changed;
    internal static bool IsDark {get;private set;}=true;
    internal static bool HighContrast {get;private set;}
    internal static string Normalize(string? mode)=>mode is ThemeModes.Light or ThemeModes.Dark?mode:ThemeModes.System;
    internal static ThemeEnvironment Capture()
    {
        bool light=true;
        try{using var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");light=key?.GetValue("AppsUseLightTheme") is not int value||value!=0;}catch(System.Security.SecurityException){}catch(UnauthorizedAccessException){}catch(System.IO.IOException){}
        return new(light,SystemParameters.HighContrast);
    }
    internal static SolidColorBrush Brush(string key)=>(SolidColorBrush)Application.Current.FindResource(key);
    internal static Color SurfaceColor=>Application.Current?.TryFindResource("SurfaceBrush") is SolidColorBrush surface?surface.Color:Color.FromRgb(32,32,36);
    internal static System.Drawing.Color DrawingSurfaceColor=>System.Drawing.Color.FromArgb(SurfaceColor.R,SurfaceColor.G,SurfaceColor.B);
    // Resource replacement invalidates the effective property, including cached
    // text glyph runs. Views must retain resource expressions, not brush values.
    internal static T UseTheme<T>(this T element,DependencyProperty property,string key) where T:FrameworkElement
    {element.SetResourceReference(property,key);return element;}
    internal static void Put(ResourceDictionary resources,string name,Color color)
    {
        if(resources[name] is SolidColorBrush existing&&existing.Color==color)return;
        var brush=new SolidColorBrush(color);brush.Freeze();resources[name]=brush;
    }
    internal static void Apply(ResourceDictionary resources,string mode,string brandColor,ThemeEnvironment environment)
    {
        HighContrast=environment.HighContrast;
        IsDark=Normalize(mode) switch{ThemeModes.Light=>false,ThemeModes.Dark=>true,_=>!environment.SystemLight};
        if(HighContrast)IsDark=AccentTheme.Contrast(SystemColors.WindowColor,Colors.White)>AccentTheme.Contrast(SystemColors.WindowColor,Colors.Black);
        Color C(string dark,string light)=>(Color)ColorConverter.ConvertFromString(IsDark?dark:light);
        void Set(string name,string dark,string light)=>Put(resources,name,C(dark,light));
        Set("SurfaceBrush","#202024","#F6F7FA");Set("RaisedBrush","#2A2B32","#FFFFFF");
        Set("Ink","#F0F1F4","#1D2633");Set("Muted","#B4B7C2","#555F6F");
        Set("BorderBrush","#687080","#858E9B");Set("ControlTrackBrush","#687080","#858E9B");
        Set("ScrollThumbBrush","#818A9B","#6B7585");Set("ScrollHoverBrush","#A9B1BF","#4E596A");Set("ScrollActiveBrush","#CCD1DA","#354153");
        Set("PreviewCanvasBrush","#16171B","#E7EAF0");Set("IconSurfaceBrush","#343842","#E1E6EF");
        Set("WarningBrush","#FFD294","#85510A");
        if(HighContrast)
        {
            foreach(var key in new[]{"SurfaceBrush","RaisedBrush","PreviewCanvasBrush","IconSurfaceBrush"})Put(resources,key,SystemColors.WindowColor);
            foreach(var key in new[]{"Ink","Muted","WarningBrush","BorderBrush","ControlTrackBrush","ScrollThumbBrush","ScrollHoverBrush","ScrollActiveBrush"})Put(resources,key,SystemColors.WindowTextColor);
        }
        AccentTheme.Apply(resources,brandColor);
        resources["ThemeIsDark"]=IsDark;resources["ThemeHighContrast"]=HighContrast;Changed?.Invoke();
    }
}
