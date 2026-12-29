using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Scout.Glass;

/// <summary>The elements that make the glass of one island, and the only place that says what it is made of.</summary>
public sealed class GlassLayers
{
    static readonly DependencyPropertyDescriptor TintBrush = DependencyPropertyDescriptor.FromProperty(Border.BackgroundProperty, typeof(Border));
    static readonly DependencyPropertyDescriptor RimOpacity = DependencyPropertyDescriptor.FromProperty(UIElement.OpacityProperty, typeof(GlassRim));
    static readonly DependencyPropertyDescriptor RimBoost = DependencyPropertyDescriptor.FromProperty(GlassRim.BoostProperty, typeof(GlassRim));

    readonly Border? tint;
    readonly GlassRim? rim;
    readonly ContactShadow? shadow;
    double blur = LiquidBackdropCapture.PanelBlur;
    GlassTouch touch;
    GlassPresence presence = GlassPresence.Full;

    /// <param name="lens">Shows the desktop behind the island.</param>
    /// <param name="tint">Tint drawn over the lens. It hides while the shader paints it.</param>
    /// <param name="rim">Edge drawn over the lens; the same as the tint.</param>
    public GlassLayers(Border lens, Border? tint = null, GlassRim? rim = null, ContactShadow? shadow = null)
    {
        Lens = lens;
        this.tint = tint;
        this.rim = rim;
        this.shadow = shadow;
    }

    public Border Lens { get; }

    /// <summary>The island when its lens is larger, see <see cref="LensRoom"/>. It starts at the corner of the lens.</summary>
    internal Size? Piece { get; private set; }

    /// <summary>The glass has another size: its outline goes with it in this same frame, whatever the size of the lens.</summary>
    internal void Fit(Size piece)
    {
        if (Piece == piece)
            return;
        Piece = piece;
        Changed?.Invoke();
    }

    /// <summary>Told whether the shader paints it, outline included when the lens is larger.</summary>
    internal event Action<bool>? Shaded;

    /// <summary>Raised when the glass must be drawn again even if nothing moves behind it.</summary>
    internal event Action? Changed;

    /// <summary>Blur of the desktop behind the island, in DIPs.</summary>
    public double Blur
    {
        get => blur;
        set
        {
            if (Math.Abs(blur - value) < 1e-3)
                return;
            blur = value;
            Changed?.Invoke();
        }
    }

    /// <summary>How much the tint opens towards both ends. A capsule looks solid with it; over a list it would only take contrast away.</summary>
    public double Sides { get; init; }

    /// <summary>Opening of a capsule, the bar and the player.</summary>
    public const double CapsuleSides = 0.35;

    /// <summary>Light of the pointer that falls on the island.</summary>
    public GlassTouch Touch
    {
        get => touch;
        set
        {
            if (touch == value)
                return;
            touch = value;
            Changed?.Invoke();
        }
    }

    /// <summary>How much of the glass is there. The tint never changes with it, so the text is always protected.</summary>
    public GlassPresence Presence
    {
        get => presence;
        set
        {
            if (presence == value)
                return;
            presence = value;
            if (rim is not null)
                rim.Light = value.Light;
            if (shadow is not null)
                shadow.Presence = value.Shadow;
            Changed?.Invoke();
        }
    }

    public GlassMaterial Material => new(tint?.Background, blur, rim is { Flat: false } ? rim.Opacity : 0.0, rim?.Top ?? 0.0, shadow?.Shown ?? 0.0, Sides, touch,
        presence with { Light = presence.Light * (rim?.Boost ?? 1.0) });

    /// <summary>The tint and the edge are painted once: by the shader, or by their own layers when it has no picture to bend.</summary>
    internal void LetShaderPaint(bool shaded)
    {
        Shaded?.Invoke(shaded);
        var own = shaded ? Visibility.Hidden : Visibility.Visible;
        if (tint is not null && tint.Visibility != own)
            tint.Visibility = own;
        if (rim is not null && rim.Visibility != own)
            rim.Visibility = own;
    }

    internal void Watch(bool on)
    {
        Follow(TintBrush, tint, on);
        Follow(RimOpacity, rim, on);
        Follow(RimBoost, rim, on);
    }

    void Follow(DependencyPropertyDescriptor property, FrameworkElement? layer, bool on)
    {
        if (layer is null)
            return;
        if (on)
            property.AddValueChanged(layer, OnLayerChanged);
        else
            property.RemoveValueChanged(layer, OnLayerChanged);
    }

    void OnLayerChanged(object? sender, EventArgs e) => Changed?.Invoke();
}
