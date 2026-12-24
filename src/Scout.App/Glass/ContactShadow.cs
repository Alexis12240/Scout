using System.Windows;
using System.Windows.Media;
namespace Scout.Glass;

// A soft contact shadow drawn outside the glass without blurring its text or lens.
public sealed class ContactShadow : FrameworkElement
{
    static readonly SolidColorBrush[] ShadowBrushes = CreateShadowBrushes();

    static SolidColorBrush[] CreateShadowBrushes()
    {
        var brushes = new SolidColorBrush[8];
        for (int i = 0; i < 8; i++)
        {
            var brush = new SolidColorBrush(Color.FromArgb((byte)(2 + (7 - i) * .85), 0, 0, 0));
            brush.Freeze();
            brushes[i] = brush;
        }
        return brushes;
    }

    public double Radius {get;set;}=19;
    public ContactShadow(){IsHitTestVisible=false;Focusable=false;}
    protected override void OnRender(DrawingContext dc)
    {
        if(LiquidBrushes.IsHighContrast||ActualWidth<20||ActualHeight<16)return;
        var mask=new GeometryGroup{FillRule=FillRule.EvenOdd};
        mask.Children.Add(new RectangleGeometry(new Rect(-8,-6,ActualWidth+16,ActualHeight+16)));
        mask.Children.Add(new RectangleGeometry(new Rect(RenderSize),Radius,Radius));
        mask.Freeze();
        dc.PushClip(mask);
        for(int i=7;i>=0;i--)
        {
            dc.DrawRoundedRectangle(ShadowBrushes[i],null,new Rect(-i,2-i,ActualWidth+i*2,ActualHeight+i*2),Radius+i,Radius+i);
        }
        dc.Pop();
    }
}
