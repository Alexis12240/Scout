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

    public static readonly DependencyProperty RadiusProperty=DependencyProperty.Register(nameof(Radius),typeof(double),typeof(ContactShadow),
        new FrameworkPropertyMetadata(19.0,FrameworkPropertyMetadataOptions.AffectsRender));
    public double Radius {get=>(double)GetValue(RadiusProperty);set=>SetValue(RadiusProperty,value);}
    /// <summary>Halfway between a flat background and one full of text, for what is not measured.</summary>
    internal const double PanelRest=0.68,BarRest=0.45;
    /// <summary>8 % against the edge, whatever is behind.</summary>
    internal const double SolidRest=0.5;
    /// <summary>The piece that casts it while it is not as large as the element; empty, all of it.</summary>
    internal Rect Area
    {
        get=>area;
        set{if(area==value)return;area=value;InvalidateVisual();}
    }
    Rect area=Rect.Empty;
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
        var piece=area.IsEmpty?new Rect(RenderSize):area;
        if(LiquidBrushes.IsHighContrast||piece.Width<20||piece.Height<16)return;
        double radius=Math.Min(Radius,Math.Min(piece.Width,piece.Height)/2);
        var mask=new GeometryGroup{FillRule=FillRule.EvenOdd};
        mask.Children.Add(new RectangleGeometry(new Rect(piece.X-8,piece.Y-6,piece.Width+16,piece.Height+16)));
        mask.Children.Add(new RectangleGeometry(piece,radius,radius));
        mask.Freeze();
        dc.PushClip(mask);
        var brushes=ShadowBrushes[Level]??=CreateShadowBrushes(Level/16.0);
        for(int i=7;i>=0;i--)
        {
            dc.DrawRoundedRectangle(brushes[i],null,new Rect(piece.X-i,piece.Y+2-i,piece.Width+i*2,piece.Height+i*2),radius+i,radius+i);
        }
        dc.Pop();
    }
}
