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
    /// <summary>8 % against the edge, whatever is behind.</summary>
    internal const double SolidRest=0.5;
    /// <summary>The piece that casts it while it is not as large as the element; empty, all of it.</summary>
    internal Rect Area
    {
        get=>area;
        set{if(area==value)return;area=value;InvalidateVisual();}
    }
    Rect area=Rect.Empty;
    /// <summary>Width of the island that hangs from this one, or that this one hangs from; zero, none. Each point of the gap takes
    /// the shadow of the nearest island and not the two together, as when they are one drop.</summary>
    internal double Below{get=>below;set{if(below==value)return;below=value;InvalidateVisual();}}
    internal double Above{get=>above;set{if(above==value)return;above=value;InvalidateVisual();}}
    double below,above;
    /// <summary>The shadow falls <see cref="Drop"/> lower than its island, so the middle of the gap is not where it changes hands.</summary>
    const double Drop=2,Upper=LiquidIslandMotion.Gap/2+Drop,Lower=LiquidIslandMotion.Gap/2-Drop;
    const double Over=6,Under=10;
    // A thick piece halfway between a flat background and one full of text, for the menus and dialogs, which are not measured.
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
        mask.Children.Add(new RectangleGeometry(new Rect(piece.X-8,piece.Y-Over,piece.Width+16,piece.Height+Over+Under)));
        mask.Children.Add(new RectangleGeometry(piece,radius,radius));
        // Even and odd: what is counted twice is left out.
        double under=Math.Min(below,piece.Width),over=Math.Min(above,piece.Width),middle=piece.X+piece.Width/2;
        if(under>0)mask.Children.Add(new RectangleGeometry(new Rect(middle-under/2,piece.Bottom+Upper,under,Under-Upper)));
        if(over>0)mask.Children.Add(new RectangleGeometry(new Rect(middle-over/2,piece.Y-Over,over,Over-Lower)));
        mask.Freeze();
        dc.PushClip(mask);
        var brushes=ShadowBrushes[Level]??=CreateShadowBrushes(Level/16.0);
        for(int i=7;i>=0;i--)
        {
            dc.DrawRoundedRectangle(brushes[i],null,new Rect(piece.X-i,piece.Y+Drop-i,piece.Width+i*2,piece.Height+i*2),radius+i,radius+i);
        }
        dc.Pop();
    }
}
