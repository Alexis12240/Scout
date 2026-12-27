using System;
using System.Windows;
using System.Windows.Media;
namespace Scout.Glass;

// A soft contact shadow drawn outside the glass without blurring its text or lens.
public sealed class ContactShadow : FrameworkElement
{
    static readonly SolidColorBrush?[][] ShadowBrushes = new SolidColorBrush[33][];

    static SolidColorBrush[] CreateShadowBrushes(double strength)
    {
        var brushes = new SolidColorBrush[8];
        for (int i = 0; i < 8; i++)
        {
            var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round((2 + (7 - i) * .85) * strength), 0, 0, 0));
            brush.Freeze();
            brushes[i] = brush;
        }
        return brushes;
    }

    public double Radius {get;set;}=19;
    /// <summary>How dark it is against the edge at full strength: the eight outlines together.</summary>
    internal const double EdgeAlpha=0.156;
    /// <summary>Halfway between a flat background and one full of text, for what is not measured.</summary>
    internal const double PanelRest=0.68,BarRest=0.45;
    int level=11;
    /// <summary>Text behind the glass asks for more and a flat background for less; see <see cref="LiquidLegibility"/>.</summary>
    public double Strength
    {
        get=>level/16.0;
        set
        {
            int next=Math.Clamp((int)Math.Round(value*16),0,32);
            if(next==level)return;
            level=next;
            InvalidateVisual();
        }
    }
    public ContactShadow(){IsHitTestVisible=false;Focusable=false;}
    protected override void OnRender(DrawingContext dc)
    {
        if(LiquidBrushes.IsHighContrast||ActualWidth<20||ActualHeight<16)return;
        var mask=new GeometryGroup{FillRule=FillRule.EvenOdd};
        mask.Children.Add(new RectangleGeometry(new Rect(-8,-6,ActualWidth+16,ActualHeight+16)));
        mask.Children.Add(new RectangleGeometry(new Rect(RenderSize),Radius,Radius));
        mask.Freeze();
        dc.PushClip(mask);
        var brushes=ShadowBrushes[level]??=CreateShadowBrushes(Strength);
        for(int i=7;i>=0;i--)
        {
            dc.DrawRoundedRectangle(brushes[i],null,new Rect(-i,2-i,ActualWidth+i*2,ActualHeight+i*2),Radius+i,Radius+i);
        }
        dc.Pop();
    }
}
