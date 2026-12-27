using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Scout.Glass;

/// <summary>
/// Buttons are capsules: their corner is always half of their height. The styles of Theme.xaml give the corner of the height
/// they are designed for; this keeps it true when a button ends up taller, because of the size of the text or what it holds.
/// It leaves alone the small label, with its corner of 8, and the rows and cards that are also buttons.
/// </summary>
internal static class ButtonCapsule
{
    const string CornerKey = "ButtonCorner", InsetKey = "ButtonInset", FocusKey = "ButtonFocusBrush";

    /// <summary>Corners below this one are meant to be corners.</summary>
    const double Capsule = 12.0;

    /// <summary>Anything taller holds more than one line, so it is a card.</summary>
    internal const double Tallest = 72.0;

    /// <summary>Distance from the button to its focus ring.</summary>
    const double RingGap = 4.0;

    static bool attached;
    static readonly Dictionary<double, Style> Rings = [];

    internal static void Attach()
    {
        if (attached)
            return;
        attached = true;
        EventManager.RegisterClassHandler(typeof(Button), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((sender, _) => Follow((Button)sender)));
    }

    static bool Applies(Button button) => button.HorizontalContentAlignment == HorizontalAlignment.Center
        && button.ActualHeight is > 0.0 and <= Tallest
        && button.TryFindResource(CornerKey) is CornerRadius { TopLeft: >= Capsule };

    /// <summary>Half of what is drawn, which can be less than what answers to the pointer. Null when it is not a capsule.</summary>
    internal static double? Corner(Button button)
    {
        if (!Applies(button))
            return null;
        var inset = button.TryFindResource(InsetKey) is Thickness space ? space : default;
        return Math.Min(button.ActualWidth, button.ActualHeight - inset.Top - inset.Bottom) / 2.0;
    }

    static void Follow(Button button)
    {
        if (Corner(button) is not { } corner || button.FindResource(CornerKey) is CornerRadius now && Math.Abs(now.TopLeft - corner) < 0.25)
            return;
        button.Resources[CornerKey] = new CornerRadius(corner);
        if (button.FocusVisualStyle is not null)
            button.FocusVisualStyle = Ring(corner + RingGap);
    }

    /// <summary>The ring lives outside the button, so it cannot read its corner.</summary>
    static Style Ring(double corner)
    {
        corner = Math.Round(corner * 2.0) / 2.0;
        if (Rings.TryGetValue(corner, out var known))
            return known;
        var line = new FrameworkElementFactory(typeof(Rectangle));
        line.SetValue(FrameworkElement.MarginProperty, new Thickness(-RingGap));
        line.SetValue(Rectangle.RadiusXProperty, corner);
        line.SetValue(Rectangle.RadiusYProperty, corner);
        line.SetValue(Shape.StrokeThicknessProperty, 2.0);
        line.SetResourceReference(Shape.StrokeProperty, FocusKey);
        var style = new Style();
        style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate { VisualTree = line }));
        style.Seal();
        return Rings[corner] = style;
    }
}
