using System;
using System.Windows;
using System.Windows.Media;
namespace Scout;

internal static class AccentTheme
{
    // BrandArt is the source of truth for all six mascot colors.
    internal static void Apply(ResourceDictionary resources,string brandColor)
    {
        var accent=((SolidColorBrush)BrandArt.Paint(brandColor)).Color;
        var surface=Color.FromRgb(32,32,38);
        Put("Accent",accent);
        Put("AccentInk",Contrast(accent,Color.FromRgb(20,20,27))>=4.5?Color.FromRgb(20,20,27):Colors.White);
        Put("AccentSoft",Mix(surface,accent,.16));
        Put("AccentHover",Mix(accent,Colors.White,.12));
        Put("AccentPressed",Mix(accent,surface,.12));
        Put("SelectionBrush",Mix(surface,accent,.26));
        Put("HoverBrush",Mix(surface,accent,.10));
        Put("BorderBrush",Mix(Color.FromRgb(65,68,77),accent,.12));
        Put("FocusBrush",accent);
        void Put(string name,Color color)
        {
            var brush=new SolidColorBrush(color);brush.Freeze();resources[name]=brush;
        }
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
