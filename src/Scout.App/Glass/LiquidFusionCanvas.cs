using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Scout.Glass;

/// <summary>
/// Draws every island as a single body of glass while any of them is separating or merging. It lies under the islands'
/// content; the islands hide their own glass meanwhile. Costs nothing at rest: it is hidden.
/// </summary>
public sealed class LiquidFusionCanvas : FrameworkElement
{
    /// <summary>Space around the islands for their shadow.</summary>
    const double Outset = 10.0;

    readonly Border host = new() { IsHitTestVisible = false, Focusable = false };
    readonly ImageBrush sceneCrop = LiquidBackdropCapture.CreateSceneBrush();
    readonly Brush?[] rampSources = new Brush?[3];
    LiquidFusionEffect? effect;

    public LiquidFusionCanvas()
    {
        IsHitTestVisible = false;
        Focusable = false;
        Visibility = Visibility.Hidden;
        AddVisualChild(host);
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => host;
    protected override Size MeasureOverride(Size available) => new();

    protected override Size ArrangeOverride(Size size)
    {
        var bounds = new Rect(-Outset, -Outset, size.Width + Outset * 2, size.Height + Outset * 2);
        host.Measure(bounds.Size);
        host.Arrange(bounds);
        return size;
    }

    /// <summary>True when this machine can draw the joined glass; otherwise islands appear without it.</summary>
    public bool Prepare()
    {
        if (LiquidBrushes.IsHighContrast)
            return false;
        effect ??= LiquidFusionEffect.TryCreate(out _);
        if (effect is null)
            return false;
        host.Effect = effect;
        return true;
    }

    /// <summary>Sets the tints of bar, player and panel. Rebuilt only when one changes.</summary>
    public void SetTints(Brush? bar, Brush? player, Brush? panel)
    {
        if (effect is null || (ReferenceEquals(rampSources[0], bar) && ReferenceEquals(rampSources[1], player)
            && ReferenceEquals(rampSources[2], panel)))
            return;
        rampSources[0] = bar;
        rampSources[1] = player;
        rampSources[2] = panel;
        effect.Ramp = GlassRamp.Create(bar, player, panel);
    }

    /// <summary>Shows the islands in the given poses.</summary>
    public void Render(LiquidBackdropCapture? backdrop, in IslandPose bar, in IslandPose player, in IslandPose panel, double barBlur, double panelBlur, double rimOpacity, double shadowStrength)
    {
        if (effect is null)
            return;
        if (Visibility != Visibility.Visible)
            Visibility = Visibility.Visible;
        RefreshScene(backdrop);
        effect.Configure(
            new Size(ActualWidth + Outset * 2, ActualHeight + Outset * 2),
            VisualTreeHelper.GetDpi(this).DpiScaleX,
            new Vector(Outset, Outset),
            bar, player, panel,
            (backdrop?.Power ?? 0) * 0.01,
            backdrop is { Prism: true } ? backdrop.Dispersion : 0.0,
            barBlur,
            panelBlur,
            rimOpacity, shadowStrength);
    }

    /// <summary>Follows the desktop behind the islands between animation frames.</summary>
    public void RefreshScene(LiquidBackdropCapture? backdrop)
    {
        if (Visibility != Visibility.Visible)
            return;
        var bounds = new Rect(-Outset, -Outset, ActualWidth + Outset * 2, ActualHeight + Outset * 2);
        Brush? scene = backdrop?.TryCropScene(this, sceneCrop, bounds) == true ? sceneCrop : Brushes.Transparent;
        if (!ReferenceEquals(host.Background, scene))
            host.Background = scene;
    }

    public void Hide()
    {
        if (Visibility == Visibility.Hidden)
            return;
        Visibility = Visibility.Hidden;
        host.Background = null;
        sceneCrop.ImageSource = null;
    }
}
