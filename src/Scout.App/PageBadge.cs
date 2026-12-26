using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Scout.Core;
namespace Scout;

/// <summary>The icon of a web page in its circle, or a drawing while the page has not given its own.</summary>
internal static class PageBadge
{
    // Material Symbols, Apache 2.0
    static readonly Geometry Chat=Shape("M20 2H4c-1.1 0-1.99.9-1.99 2L2 22l4-4h14c1.1 0 2-.9 2-2V4c0-1.1-.9-2-2-2zM6 9h12v2H6V9zm8 5H6v-2h8v2zm4-6H6V6h12v2z"),
        Calendar=Shape("M17 12h-5v5h5v-5zM16 1v2H8V1H6v2H5c-1.11 0-1.99.9-1.99 2L3 19c0 1.1.89 2 2 2h14c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2h-1V1h-2zm3 18H5V8h14v11z"),
        Music=Shape("M12 3v10.55c-.59-.34-1.27-.55-2-.55-2.21 0-4 1.79-4 4s1.79 4 4 4 4-1.79 4-4V7h4V3h-6z");
    static readonly Brush Circle=Frozen(0x24);

    internal static FrameworkElement Make(WebWidgetDescriptor page,BitmapSource? icon)
    {
        FrameworkElement inside;
        if(icon is not null)
        {
            var image=new Image{Source=icon,Width=20,Height=20};
            RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
            inside=image;
        }
        else
        {
            var drawing=new Path{Data=page.IconKey switch{"message-circle"=>Chat,"calendar"=>Calendar,_=>Music},Width=16,Height=16,Stretch=Stretch.Uniform};
            drawing.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"Ink");
            inside=drawing;
        }
        return new Border{Width=34,Height=34,CornerRadius=new CornerRadius(17),Background=Circle,Child=inside,Margin=new Thickness(0,0,12,0),VerticalAlignment=VerticalAlignment.Center};
    }

    static Geometry Shape(string path){var made=Geometry.Parse(path);made.Freeze();return made;}
    static Brush Frozen(byte light){var brush=new SolidColorBrush(Color.FromArgb(light,255,255,255));brush.Freeze();return brush;}
}
