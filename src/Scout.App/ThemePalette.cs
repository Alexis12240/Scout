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
    /// <summary>The launcher is dark glass whatever the theme says; only high contrast overrides it.</summary>
    internal static bool GlassIsDark=>!HighContrast||IsDark;
    /// <summary>Colors of everything that lives on the launcher's glass. Its window merges them over the app's.</summary>
    internal static ResourceDictionary Glass {get;}=new();
    /// <summary>The user turned transparency off: every surface of Scout is one opaque color and nothing behind it is read.</summary>
    internal static bool Plain {get;private set;}
    /// <summary>That color, for what is dark whatever the theme says.</summary>
    internal static readonly Color PlainColor=Color.FromRgb(0x20,0x20,0x24);
    /// <summary>What was found and what needs a look, in every document and every notice. The words over it are <see cref="OverAmber"/>.</summary>
    internal static readonly Color Amber=Color.FromRgb(0xFF,0xB9,0x28),OverAmber=Color.FromRgb(0x14,0x14,0x1B);
    internal static void SetPlain(ResourceDictionary resources,bool plain)
    {
        if(Plain==plain)return;
        Plain=plain;
        FillMenu(resources,IsDark);FillMenu(Glass,GlassIsDark);
    }
    /// <summary>Menus, submenus, drop-downs, hints and notices: almost solid, so they read over anything. On a plain panel they are lighter than it.</summary>
    static void FillMenu(ResourceDictionary resources,bool isDark)
    {
        byte alpha=Plain?byte.MaxValue:(byte)246,level=!isDark?(byte)250:Plain?(byte)0x2C:(byte)24;
        Put(resources,"MenuBrush",HighContrast?SystemColors.WindowColor:Color.FromArgb(alpha,level,level,level));
        resources["MenuRim"]=HighContrast?SystemColors.WindowTextBrush:isDark?menuRimDark:menuRimLight;
    }
    internal static object? OnGlass(string key)=>Glass.Contains(key)?Glass[key]:Application.Current?.TryFindResource(key);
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
    /// <summary>What a web page shows before it paints; pages live on the launcher's glass.</summary>
    internal static System.Drawing.Color DrawingSurfaceColor{get{var c=OnGlass("SurfaceBrush") is SolidColorBrush surface?surface.Color:SurfaceColor;return System.Drawing.Color.FromArgb(c.R,c.G,c.B);}}
    // Resource replacement invalidates the effective property, including cached
    // text glyph runs. Views must retain resource expressions, not brush values.
    internal static T UseTheme<T>(this T element,DependencyProperty property,string key) where T:FrameworkElement
    {element.SetResourceReference(property,key);return element;}
    /// <summary>A card on the glass is white at 7 %, with no edge. Over something light the same difference is made with black.</summary>
    static Color CardColor(bool isDark)=>isDark?Color.FromArgb(18,255,255,255):Color.FromArgb(13,0,0,0);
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
            resources["GlassControlRim"]=glassControlRim;
        }
        bool dark=Normalize(mode) switch{ThemeModes.Light=>false,ThemeModes.Dark=>true,_=>!environment.SystemLight};
        if(HighContrast)dark=AccentTheme.Contrast(SystemColors.WindowColor,Colors.White)>AccentTheme.Contrast(SystemColors.WindowColor,Colors.Black);
        IsDark=dark;
        if(!HighContrast)Put(resources,"GlassControlFill",CardColor(dark));
        Fill(resources,dark,brandColor,animate&&!HighContrast&&wasDark!=dark);
        FillGlass(brandColor);
        resources["ThemeIsDark"]=IsDark;resources["ThemeHighContrast"]=HighContrast;Changed?.Invoke();
    }
    static string? glassBrand;
    static void FillGlass(string brandColor)
    {
        // Changing between light and dark does not touch the launcher.
        if(!HighContrast&&glassBrand==brandColor)return;
        glassBrand=HighContrast?null:brandColor;
        Fill(Glass,GlassIsDark,brandColor,false);
        Put(Glass,"GlassControlFill",HighContrast?SystemColors.WindowColor:CardColor(GlassIsDark));
        Glass["RowCorner"]=new CornerRadius(13); // shares its centre with the corner of the results
        if(HighContrast)return;
        // White over the glass instead of paint: what is behind keeps showing through a row or a button.
        void White(string key,int percent)=>Put(Glass,key,Color.FromArgb((byte)Math.Round(percent*2.55),255,255,255));
        // Far from the selection, so a row under the pointer is never taken for a second selected one.
        White("RowHoverBrush",4);
        White("HoverBrush",10);White("SelectionBrush",16);White("ChipBrush",10);White("LineBrush",18);White("ControlTrackBrush",22);White("PlaceholderBrush",60);White("SelectedMutedBrush",92);WhiteField(Glass);
        Put(Glass,"ChipLineBrush",Colors.Transparent);Put(Glass,"SelectionLineBrush",Colors.Transparent);
    }
    static void Fill(ResourceDictionary resources,bool isDark,string brandColor,bool animate)
    {
        Color C(string dark,string light)=>(Color)ColorConverter.ConvertFromString(isDark?dark:light);
        void Set(string name,string dark,string light)
        {
            var color=C(dark,light);
            if(animate&&name is ("Ink" or "Muted" or "RaisedBrush" or "SurfaceBrush")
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
        Set("PreviewCanvasBrush","#16171B","#E7EAF0");Set("IconSurfaceBrush","#343842","#E1E6EF");
        Set("WarningBrush","#FFD294","#85510A");
        Put(resources,"AmberBrush",Amber);Put(resources,"OverAmberBrush",OverAmber);
        // A button over a document: the page is content, so the button has no lens and is dark enough over white paper.
        Put(resources,"OverDocumentBrush",HighContrast?SystemColors.WindowColor:Color.FromArgb(189,0,0,0));
        if(HighContrast)
        {
            foreach(var key in new[]{"SurfaceBrush","RaisedBrush","PreviewCanvasBrush","IconSurfaceBrush"})Put(resources,key,SystemColors.WindowColor);
            foreach(var key in new[]{"Ink","Muted","WarningBrush","BorderBrush","ControlTrackBrush","ScrollThumbBrush","ScrollHoverBrush","ScrollActiveBrush"})Put(resources,key,SystemColors.WindowTextColor);
        }
        AccentTheme.Apply(resources,brandColor,isDark);
        if(!HighContrast&&resources["Accent"] is SolidColorBrush accentBrush)
        {
            var glassSurface=ExtremeGlassSurface(isDark);
            var accent=accentBrush.Color;
            var target=isDark?Colors.White:Colors.Black;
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
        FillButtons(resources,isDark,brandColor);
        FillMenu(resources,isDark);
        // Outside the glass these roles are the solid colors they always were.
        foreach(var (name,source) in new[]{("ChipBrush","RaisedBrush"),("FieldBrush","RaisedBrush"),("ChipLineBrush","BorderBrush"),("LineBrush","BorderBrush"),
            ("FieldLineBrush","BorderBrush"),("SelectionLineBrush","FocusBrush"),("FieldFocusBrush","FocusBrush"),("PlaceholderBrush","Muted"),("SelectedMutedBrush","Muted")})
            Put(resources,name,(Color)((SolidColorBrush)resources[source]).GetAnimationBaseValue(SolidColorBrush.ColorProperty));
        if(isDark&&!HighContrast)WhiteField(resources);
    }
    /// <summary>What tells a field from a button is its line: it has one and almost no fill, and a button the opposite.</summary>
    static void WhiteField(ResourceDictionary resources)
    {
        foreach(var (key,percent) in new[]{("FieldBrush",8),("FieldLineBrush",20),("FieldFocusBrush",60)})
            Put(resources,key,Color.FromArgb((byte)Math.Round(percent*2.55),255,255,255));
    }
    /// <summary>The edge of a menu: some light above, almost nothing at the sides and more below.</summary>
    static readonly LinearGradientBrush menuRimDark=CreateMenuRim(Colors.White,.20,.08,.38),menuRimLight=CreateMenuRim(Color.FromRgb(0x1D,0x26,0x33),.16,.16,.28);
    static LinearGradientBrush CreateMenuRim(Color color,double top,double side,double bottom)
    {
        GradientStop At(double opacity,double offset)=>new(Color.FromArgb((byte)Math.Round(255*opacity),color.R,color.G,color.B),offset);
        var brush=new LinearGradientBrush([At(top,0),At(side,.3),At(side,.7),At(bottom,1)],new Point(0,0),new Point(0,1));
        brush.Freeze();
        return brush;
    }
    static readonly LinearGradientBrush buttonRim=CreateButtonRim();
    static LinearGradientBrush CreateButtonRim()
    {
        // Light on the edge of the main button: strong above, almost nothing at the sides, some below.
        GradientStop White(byte alpha,double offset)=>new(Color.FromArgb(alpha,255,255,255),offset);
        var brush=new LinearGradientBrush([White(133,0),White(26,.35),White(26,.70),White(77,1)],new Point(0,0),new Point(0,1));
        brush.Freeze();
        return brush;
    }
    static void FillButtons(ResourceDictionary resources,bool isDark,string brandColor)
    {
        if(HighContrast)
        {
            foreach(var key in new[]{"ButtonFill","ButtonCurrentFill","ButtonLabelFill","ButtonDisabled"})Put(resources,key,SystemColors.WindowColor);
            foreach(var key in new[]{"ButtonLine","ButtonLight","ButtonFocusBrush","DangerIcon","DangerInk"})Put(resources,key,SystemColors.WindowTextColor);
            Put(resources,"DangerFill",SystemColors.WindowColor);Put(resources,"ScrollRailBrush",SystemColors.WindowColor);
            Put(resources,"ButtonAccent",SystemColors.HighlightColor);Put(resources,"ButtonAccentInk",SystemColors.HighlightTextColor);
            resources["ButtonHaloColor"]=SystemColors.HighlightColor;resources["ButtonRim"]=SystemColors.HighlightTextBrush;
            return;
        }
        // White over dark glass takes the color of what is behind; over a light window it is the ink, more diluted.
        var veil=isDark?Colors.White:Color.FromRgb(0x1D,0x26,0x33);
        void Veil(string key,double percent)=>Put(resources,key,Color.FromArgb((byte)Math.Round(percent*(isDark?2.55:1.65)),veil.R,veil.G,veil.B));
        Veil("ButtonFill",13);Veil("ButtonCurrentFill",25);Veil("ButtonLabelFill",10);Veil("ButtonDisabled",7);Veil("ScrollRailBrush",10);Veil("ScrollThumbBrush",45);Veil("ScrollHoverBrush",60);Veil("ScrollActiveBrush",75);Veil("ButtonFocusBrush",92);
        Put(resources,"ButtonLine",Colors.Transparent);Put(resources,"ButtonLight",veil);
        // What deletes: light red letters over a red veil. The veil is a deep red so that it darkens what is behind, and the
        // letters are read even with a white window there. The icon alone, for what failed, keeps a red of its own.
        Put(resources,"DangerIcon",isDark?Color.FromRgb(0xFF,0x8C,0x84):Color.FromRgb(0xC0,0x34,0x2B));
        Put(resources,"DangerFill",isDark?Color.FromArgb(0x66,0xBE,0x18,0x14):Color.FromArgb(0x24,0xC0,0x34,0x2B));
        Put(resources,"DangerInk",isDark?Color.FromRgb(0xFF,0xB3,0xAB):Color.FromRgb(0x8E,0x1B,0x14));
        var (fill,ink)=isDark?AccentTheme.OnGlass(((SolidColorBrush)BrandArt.Paint(brandColor)).Color)
            :(((SolidColorBrush)resources["Accent"]).Color,((SolidColorBrush)resources["AccentInk"]).Color);
        Put(resources,"ButtonAccent",fill);Put(resources,"ButtonAccentInk",ink);
        resources["ButtonHaloColor"]=fill;resources["ButtonRim"]=buttonRim;
    }
}
