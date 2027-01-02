using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Scout.Glass;

/// <summary>
/// The corner of a button goes by its size and its place. The large ones and the round ones are capsules: half of their
/// height. The medium ones, of 32, are capsules only inside another round piece, such as the bar or a notice; in panels and
/// cards they are rectangles with a corner of 9. The styles of Theme.xaml give the corner of the height they are designed
/// for; this keeps the shape when a button ends up taller, because of the size of the text or what it holds.
/// It leaves alone the small label, with its corner of 8, and the rows and cards that are also buttons.
/// </summary>
internal static class ButtonCapsule
{
    const string CornerKey = "ButtonCorner", InsetKey = "ButtonInset", FocusKey = "ButtonFocusBrush";

    /// <summary>A round piece says so with this resource, and the buttons it holds are capsules.</summary>
    internal const string RoundPlace = "RoundButtons";

    /// <summary>What the style of the medium buttons asks for: half of 32.</summary>
    const double Medium = 16.0;

    /// <summary>Corner of a medium button in a panel, as a part of its height: 9 of 32.</summary>
    internal const double PanelCorner = 9.0 / 32.0;

    /// <summary>Up to this wide for its height, a button holds an icon and is a circle.</summary>
    const double Icon = 1.25;

    /// <summary>The corner a button was designed with, before this class wrote its own over it.</summary>
    static readonly DependencyProperty DesignProperty = DependencyProperty.RegisterAttached("Design", typeof(double), typeof(ButtonCapsule), new PropertyMetadata(double.NaN));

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
        && Design(button) >= Capsule;

    static double Design(Button button)
    {
        if (button.GetValue(DesignProperty) is double known && !double.IsNaN(known))
            return known;
        double corner = button.TryFindResource(CornerKey) is CornerRadius { TopLeft: var designed } ? designed : 0.0;
        button.SetValue(DesignProperty, corner);
        return corner;
    }

    /// <summary>Half of what is drawn, which can be less than what answers to the pointer. Null when this class has no say.</summary>
    internal static double? Corner(Button button)
    {
        if (!Applies(button))
            return null;
        var inset = button.TryFindResource(InsetKey) is Thickness space ? space : default;
        double height = button.ActualHeight - inset.Top - inset.Bottom;
        bool panel = Design(button) == Medium && button.ActualWidth > height * Icon && button.TryFindResource(RoundPlace) is not true;
        return panel ? height * PanelCorner : Math.Min(button.ActualWidth, height) / 2.0;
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
