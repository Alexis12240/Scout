using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Scout.Glass;

/// <summary>Lets the main button follow the light of the desktop behind it, so it looks like tinted glass and not like
/// paint on top. Over a plain window it keeps only its edge.</summary>
internal static class TintedFill
{
    const int Columns = 5;
    static readonly ConditionalWeakTable<Button, object> buttons = new();
    static bool registered;

    /// <summary>A button took its place and may need its light before the desktop behind changes again.</summary>
    internal static event Action? Placed;

    internal static void Register()
    {
        if (registered) return;
        registered = true;
        EventManager.RegisterClassHandler(typeof(Button), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((sender, _) =>
        {
            if (sender is not Button button || Layer(button) is null) return;
            buttons.AddOrUpdate(button, button);
            Placed?.Invoke();
        }), true);
    }

    /// <summary>Call on the window's thread when the copy of the desktop changed. Without changes it does not repaint.</summary>
    internal static void Update(Window window, LiquidBackdropCapture backdrop)
    {
        Span<double> light = stackalloc double[Columns];
        foreach (var (button, _) in buttons)
        {
            if (!button.IsVisible || !button.IsEnabled || Layer(button) is not { } layer || !ReferenceEquals(Window.GetWindow(button), window)) continue;
            if (backdrop.TryReadLight(button, light)) Paint(layer, light);
        }
    }

    /// <summary>Takes the variation away: no transparency, or no live desktop to read.</summary>
    internal static void Clear(Window window)
    {
        foreach (var (button, _) in buttons)
        {
            if (Layer(button) is { Background: not null } layer && ReferenceEquals(Window.GetWindow(button), window)) layer.Background = null;
        }
    }

    // Only the template of the main button has this layer.
    static Border? Layer(Button button) => button.Template?.FindName("Behind", button) as Border;

    static void Paint(Border layer, ReadOnlySpan<double> light)
    {
        if (layer.Background is not LinearGradientBrush { IsFrozen: false } brush)
        {
            brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            for (int i = 0; i < light.Length; i++) brush.GradientStops.Add(new GradientStop(Colors.Transparent, (i + 0.5) / light.Length));
            layer.Background = brush;
        }
        for (int i = 0; i < light.Length; i++)
        {
            double amount = TintedLight.Amount(light[i]);
            byte tone = amount < 0 ? (byte)0 : (byte)255;
            var color = Color.FromArgb((byte)Math.Round(Math.Abs(amount) * 255.0), tone, tone, tone);
            if (brush.GradientStops[i].Color != color) brush.GradientStops[i].Color = color;
        }
    }
}
