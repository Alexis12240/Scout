using System;
using System.Windows;
using System.Windows.Media;
namespace Scout;

internal static class AccentTheme
{
    // BrandArt is the source of truth for all six mascot colors.
    internal static void Apply(ResourceDictionary resources,string brandColor,bool? isDark=null)
    {
        var accent=((SolidColorBrush)BrandArt.Paint(brandColor)).Color;
        var surface=((SolidColorBrush)resources["SurfaceBrush"]).Color;
        if(ThemePalette.HighContrast)
        {
            Put("Accent",SystemColors.HighlightColor);Put("AccentInk",SystemColors.HighlightTextColor);
            Put("AccentHover",SystemColors.HighlightColor);Put("AccentPressed",SystemColors.HighlightColor);
            // Keep secondary text and icons legible: selection adds a system
            // highlight outline rather than replacing the whole row's ink color.
            Put("AccentSoft",SystemColors.WindowColor);Put("SelectionBrush",SystemColors.WindowColor);Put("HoverBrush",SystemColors.WindowColor);Put("RowHoverBrush",SystemColors.WindowColor);
            Put("FocusBrush",SystemColors.HighlightColor);return;
        }
        // Accent is also used as small text and focus ink, so both palettes need
        // a readable tonal variant. The mascot keeps the selected brand artwork.
        var target=(isDark??ThemePalette.IsDark)?Colors.White:Colors.Black;
        while(Contrast(accent,surface)<4.5&&accent!=target)accent=Mix(accent,target,.08);
        var hover=Mix(accent,target,.12);var pressed=Mix(accent,target,.20);
        Put("Accent",accent);Put("AccentHover",hover);Put("AccentPressed",pressed);
        Put("AccentInk",Contrast(accent,Color.FromRgb(20,20,27))>=4.5?Color.FromRgb(20,20,27):Colors.White);
        Put("AccentSoft",Mix(surface,accent,.12));Put("SelectionBrush",Mix(surface,accent,.20));Put("HoverBrush",Mix(surface,accent,.08));Put("RowHoverBrush",Mix(surface,accent,.08));
        Put("FocusBrush",accent);
        void Put(string name,Color color)=>ThemePalette.Put(resources,name,color);
    }
    /// <summary>Fill of the main button on dark glass, and its text. The accent only gets lighter until it stands 3:1
    /// apart from the panel at its worst, over a white window.</summary>
    internal static (Color Fill,Color Ink) OnGlass(Color accent)
    {
        var panelOverWhite=Color.FromRgb(84,84,84);
        for(int i=0;i<20&&Contrast(accent,panelOverWhite)<3;i++)accent=Mix(accent,Colors.White,.08);
        var dark=Color.FromRgb(20,20,27);
        return (accent,Contrast(accent,dark)>=4.5?dark:Colors.White);
    }
    static Color Mix(Color from,Color to,double amount)=>Color.FromRgb(
        (byte)Math.Round(from.R+(to.R-from.R)*amount),
        (byte)Math.Round(from.G+(to.G-from.G)*amount),
        (byte)Math.Round(from.B+(to.B-from.B)*amount));
    internal static double Contrast(Color first,Color second)
    {
        static double Linear(byte value){double c=value/255d;return c<=.04045?c/12.92:Math.Pow((c+.055)/1.055,2.4);}
        static double Luminance(Color color)=>.2126*Linear(color.R)+.7152*Linear(color.G)+.0722*Linear(color.B);
        double a=Luminance(first),b=Luminance(second);return (Math.Max(a,b)+.05)/(Math.Min(a,b)+.05);
    }
}
