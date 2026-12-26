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
    /// <summary>Halfway between a flat background and one full of text, for what is not measured.</summary>
    internal const double PanelRest=0.68,BarRest=0.45;
    /// <summary>8 % against the edge, whatever is behind.</summary>
    internal const double SolidRest=0.5;
    int level=11;
    double presence=1.0;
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
    /// <summary>How much of it is there while the glass comes, or without focus.</summary>
    public double Presence
    {
        get=>presence;
        set
        {
            if(presence==value)return;
            bool same=Level==LevelOf(value);
            presence=value;
            if(!same)InvalidateVisual();
        }
    }
    /// <summary>The strength that is drawn.</summary>
    internal double Shown=>Strength*presence;
    int Level=>LevelOf(presence);
    int LevelOf(double share)=>(int)Math.Round(level*share);
    public ContactShadow(){IsHitTestVisible=false;Focusable=false;}
    protected override void OnRender(DrawingContext dc)
    {
        if(LiquidBrushes.IsHighContrast||ActualWidth<20||ActualHeight<16)return;
        var mask=new GeometryGroup{FillRule=FillRule.EvenOdd};
        mask.Children.Add(new RectangleGeometry(new Rect(-8,-6,ActualWidth+16,ActualHeight+16)));
        mask.Children.Add(new RectangleGeometry(new Rect(RenderSize),Radius,Radius));
        mask.Freeze();
        dc.PushClip(mask);
        var brushes=ShadowBrushes[Level]??=CreateShadowBrushes(Level/16.0);
        for(int i=7;i>=0;i--)
        {
            dc.DrawRoundedRectangle(brushes[i],null,new Rect(-i,2-i,ActualWidth+i*2,ActualHeight+i*2),Radius+i,Radius+i);
        }
        dc.Pop();
    }
}
