using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Scout;

/// <summary>A piece of glass that is about to become another one, in another window: where it is, and how it looks.</summary>
/// <param name="Glass">On the screen, in pixels.</param>
/// <param name="Content">What it holds, from its top left corner.</param>
/// <param name="Icon">On the screen, in pixels: what was pressed, which goes with it to its new place.</param>
internal sealed record GlassHandOver(Rect Glass,double Radius,ImageSource Content,Rect Icon,ImageSource? IconPicture)
{
    internal static ImageSource Picture(FrameworkElement element,double scale)
    {
        var size=element.RenderSize;
        // A brush counts from where the element is in its parent.
        var at=new Rect((Point)VisualTreeHelper.GetOffset(element),size);
        var drawing=new DrawingVisual();
        using(var to=drawing.RenderOpen())to.DrawRectangle(new VisualBrush(element){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=at},null,new Rect(size));
        var picture=new RenderTargetBitmap((int)System.Math.Ceiling(size.Width*scale),(int)System.Math.Ceiling(size.Height*scale),96*scale,96*scale,PixelFormats.Pbgra32);
        picture.Render(drawing);picture.Freeze();
        return picture;
    }
}
