using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scout.Glass;
namespace Scout;

/// <summary>The glass under a small window of its own: shadow, live desktop, tint and edge, all with the same corner.</summary>
internal sealed class GlassPlate : Grid
{
    readonly ContactShadow shadow=new();
    readonly LensRoom mask=new();
    readonly Border lens=new(){Visibility=Visibility.Collapsed},tint=new();
    readonly GlassRim rim=new();
    readonly LiquidLegibility legibility;
    readonly GlassLayers layers;
    LiquidBackdropCapture? backdrop;
    double radius;
    /// <summary>The shader paints the outline, and nothing has to cut it.</summary>
    bool ownOutline;

    /// <summary>The tint has to change; <see cref="Advance"/> takes it there.</summary>
    internal event Action? Unsettled;
    internal bool Settled=>legibility.Settled;
    internal Border Layer=>tint;
    /// <summary>The tint waits while the window travels.</summary>
    internal bool Held{set{legibility.Held=value;if(!legibility.Settled)Unsettled?.Invoke();}}

    /// <summary>Its text is on cards, which are lighter than the glass.</summary>
    internal bool Cards{set=>legibility.Cards=value;}

    /// <param name="slim">A capsule of one line; its tint answers as a whole.</param>
    internal GlassPlate(double radius,bool slim)
    {
        IsHitTestVisible=false;
        layers=new(lens);
        mask.Fitted+=layers.Fit;
        layers.Shaded+=shaded=>{if(ownOutline==shaded)return;ownOutline=shaded;ClipLens();};
        mask.Children.Add(lens);
        Children.Add(shadow);Children.Add(mask);Children.Add(tint);Children.Add(rim);
        legibility=new(tint,shadow,slim:slim,rim:rim);
        legibility.Unsettled+=()=>Unsettled?.Invoke();
        mask.SizeChanged+=(_,_)=>ClipLens();
        Radius=radius;
    }

    /// <summary>How much of the glass is there. The tint stays, so the text is always protected.</summary>
    internal GlassPresence Presence{set{layers.Presence=value;rim.Light=value.Light;shadow.Presence=value.Shadow;}}

    internal double Radius
    {
        get=>radius;
        set
        {
            if(radius==value)return;
            radius=value;
            lens.CornerRadius=tint.CornerRadius=new CornerRadius(value);
            shadow.Radius=rim.Radius=value;
            shadow.InvalidateVisual();rim.InvalidateVisual();
            ClipLens();
        }
    }

    /// <summary>With no live desktop to read, <paramref name="material"/> has to be solid enough by itself.</summary>
    internal void Show(LiquidBackdropCapture? live,Brush material,double edge)
    {
        tint.Background=material;
        tint.BorderBrush=LiquidBrushes.CreateGlassBorder();
        tint.BorderThickness=new Thickness(LiquidBrushes.IsHighContrast?2:0);
        rim.Flat=live is null;rim.Show(edge);
        var muted=ThemePalette.OnGlass("Muted") is SolidColorBrush brush?(Color)brush.GetAnimationBaseValue(SolidColorBrush.ColorProperty):Colors.Gray;
        legibility.SetBaseline(live is null||LiquidBrushes.IsHighContrast?null:material,true,muted);
        if(!ReferenceEquals(backdrop,live))
        {
            Detach();
            backdrop=live;
            if(live is not null){live.AttachSurface(layers);live.BackdropSampled+=OnSampled;}
        }
        lens.Visibility=live is null?Visibility.Collapsed:Visibility.Visible;
    }

    internal void Detach()
    {
        if(backdrop is null)return;
        backdrop.BackdropSampled-=OnSampled;
        backdrop.DetachSurface(lens);
        backdrop=null;
    }

    internal void Advance(double elapsed){if(!legibility.Settled)legibility.Advance(elapsed,ScoutMotion.Enabled);}
    internal void Moved()=>backdrop?.UpdateCrops();

    void OnSampled(Border sampled,BackdropSample sample)
    {
        if(!ReferenceEquals(sampled,lens))return;
        legibility.Observe(sample);
        if(!legibility.Settled)Unsettled?.Invoke();
    }

    void ClipLens()
    {
        if(ownOutline){mask.Clip=null;return;}
        var clip=new RectangleGeometry(new Rect(mask.RenderSize),radius,radius);
        clip.Freeze();
        mask.Clip=clip;
    }
}
