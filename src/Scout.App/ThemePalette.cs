using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Scout.Core;
namespace Scout;

internal readonly record struct ThemeEnvironment(bool SystemLight,bool HighContrast);
internal static class ThemePalette
{
    internal const double MinWcagContrast=4.5;
    internal static readonly string[] BrandPalettes=["ShellCyan","ShellViolet","Cyan","Violet","Amber","Coral"];
    internal static event Action? Changed;
    internal static bool IsDark {get;private set;}=true;
    internal static bool HighContrast {get;private set;}
    internal static Color ExtremeGlassSurface(bool isDark)=>isDark?Colors.Black:Colors.White;
    internal static bool MeetsGlassContrast(Color foreground,bool isDark,double minRatio=MinWcagContrast)=>AccentTheme.Contrast(foreground,ExtremeGlassSurface(isDark))>=minRatio;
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
    static readonly LinearGradientBrush glassControlFill=CreateFrozenGradient(Color.FromArgb(34,191,191,191),Color.FromArgb(16,154,154,154),80);
    static readonly LinearGradientBrush glassControlRim=CreateFrozenGradient(Color.FromArgb(102,192,192,192),Color.FromArgb(42,155,155,155),75);
    static LinearGradientBrush CreateFrozenGradient(Color start,Color end,double angle)
    {
        var brush=new LinearGradientBrush(start,end,angle);
        brush.Freeze();
        return brush;
    }
    internal static void Put(ResourceDictionary resources,string name,Color color)
    {
        if(resources[name] is SolidColorBrush existing&&existing.GetAnimationBaseValue(SolidColorBrush.ColorProperty) is Color original&&original==color)return;
        var brush=new SolidColorBrush(color);brush.Freeze();resources[name]=brush;
    }
    internal static void Apply(ResourceDictionary resources,string mode,string brandColor,ThemeEnvironment environment,bool animate=false)
    {
        bool wasDark=IsDark;
        HighContrast=environment.HighContrast;
        if(HighContrast)
        {
            resources["GlassControlFill"]=SystemColors.WindowBrush;
            resources["GlassControlRim"]=SystemColors.WindowTextBrush;
        }
        else
        {
            resources["GlassControlFill"]=glassControlFill;
            resources["GlassControlRim"]=glassControlRim;
        }
        IsDark=Normalize(mode) switch{ThemeModes.Light=>false,ThemeModes.Dark=>true,_=>!environment.SystemLight};
        if(HighContrast)IsDark=AccentTheme.Contrast(SystemColors.WindowColor,Colors.White)>AccentTheme.Contrast(SystemColors.WindowColor,Colors.Black);
        Color C(string dark,string light)=>(Color)ColorConverter.ConvertFromString(IsDark?dark:light);
        void Set(string name,string dark,string light)
        {
            var color=C(dark,light);
            if(animate&&!HighContrast&&wasDark!=IsDark&&name is ("Ink" or "Muted" or "RaisedBrush" or "SurfaceBrush")
                &&resources[name] is SolidColorBrush previous)
            {
                var brush=new SolidColorBrush(color);
                var tween=new ColorAnimation(previous.Color,color,TimeSpan.FromMilliseconds(206))
                    {EasingFunction=new CubicEase{EasingMode=EasingMode.EaseInOut},FillBehavior=FillBehavior.Stop};
                brush.BeginAnimation(SolidColorBrush.ColorProperty,tween);
                resources[name]=brush;
            }
            else Put(resources,name,color);
        }
        Set("SurfaceBrush","#202024","#F6F7FA");Set("RaisedBrush","#2C2C2C","#FFFFFF");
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
        if(!HighContrast&&resources["Accent"] is SolidColorBrush accentBrush)
        {
            var glassSurface=ExtremeGlassSurface(IsDark);
            var accent=accentBrush.Color;
            var target=IsDark?Colors.White:Colors.Black;
            bool adjusted=false;
            while(AccentTheme.Contrast(accent,glassSurface)<MinWcagContrast&&accent!=target)
            {
                accent=Color.FromRgb(
                    (byte)Math.Round(accent.R+(target.R-accent.R)*0.08),
                    (byte)Math.Round(accent.G+(target.G-accent.G)*0.08),
                    (byte)Math.Round(accent.B+(target.B-accent.B)*0.08));
                adjusted=true;
            }
            if(adjusted)
            {
                Put(resources,"Accent",accent);
                Put(resources,"FocusBrush",accent);
            }
        }
        resources["ThemeIsDark"]=IsDark;resources["ThemeHighContrast"]=HighContrast;Changed?.Invoke();
    }
}
