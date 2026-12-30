using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Windows.UI.ViewManagement;

namespace Scout.Glass;

/// <summary>The text size of Windows, up to 225 %. Only the text grows, and the rows that hold it; icons and glass keep their
/// size. An element that follows it passes it on to everything inside, also to what is added later. At 100 % it does nothing.</summary>
internal static class TextScale
{
    internal const double Most = 2.25;

    /// <summary>A row has air around its text, so it does not have to grow as much as the text does. With less than this the two
    /// lines of a result do not fit at 225 %.</summary>
    const double RowShare = 0.64;

    static UISettings? windows;
    static double? current;

    /// <summary>Raised on the thread of the interface.</summary>
    internal static event Action? Changed;

    /// <summary>1 to <see cref="Most"/>.</summary>
    internal static double Current => current ??= Read();

    /// <summary>What a height or a width that holds text is multiplied by.</summary>
    internal static double Row => RowOf(Current);
    internal static double RowOf(double text) => 1.0 + (text - 1.0) * RowShare;

    static double Read()
    {
        try
        {
            if (windows is null)
            {
                windows = new UISettings();
                windows.TextScaleFactorChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    double next = Read();
                    if (next == current)
                        return;
                    current = next;
                    Changed?.Invoke();
                });
            }
            return Math.Clamp(windows.TextScaleFactor, 1.0, Most);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or TypeLoadException or InvalidOperationException)
        {
            return 1.0; // Without an answer the text keeps its size.
        }
    }

    /// <summary>With this text, what goes beside a line goes under it.</summary>
    internal static bool IsLarge => Current > 1.3;

    /// <summary>As if Windows had this size. Only for tests.</summary>
    internal static void Pretend(double text)
    {
        current = text;
        Changed?.Invoke();
    }

    /// <summary>For a window that opens and closes: it is as large as the text needs, and never larger than the screen.</summary>
    internal static void Fit(Window window, FrameworkElement content)
    {
        SetFactor(content, Current);
        if (Current == 1.0)
            return;
        var screen = SystemParameters.WorkArea;
        window.Width = Math.Min(window.Width * Row, Math.Max(window.Width, screen.Width - 40.0));
        if (!double.IsNaN(window.Height))
            window.Height = Math.Min(window.Height * Row, Math.Max(window.Height, screen.Height - 40.0));
    }

    /// <summary>For something that lasts as long as Scout.</summary>
    /// <param name="limit">For a piece whose shape cannot grow.</param>
    internal static void Follow(FrameworkElement root, double limit = Most)
    {
        void Show() => SetFactor(root, Math.Min(Current, limit));
        Show();
        Changed += Show;
    }

    /// <summary>How large the text is from here down.</summary>
    internal static readonly DependencyProperty FactorProperty = DependencyProperty.RegisterAttached("Factor", typeof(double), typeof(TextScale),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.Inherits, OnFactorChanged));
    internal static double GetFactor(DependencyObject o) => (double)o.GetValue(FactorProperty);
    internal static void SetFactor(DependencyObject o, double value) => o.SetValue(FactorProperty, value);

    /// <summary>The size an element had before growing.</summary>
    static readonly DependencyProperty OwnProperty = DependencyProperty.RegisterAttached("Own", typeof(double), typeof(TextScale), new PropertyMetadata(double.NaN));

    static void OnFactorChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not FrameworkElement element || element is not (TextBlock or TextBoxBase or Grid or Button or LiquidSegments))
            return;
        if (element.IsInitialized)
            Apply(element);
        else
            // A template hangs its pieces before giving them their sizes.
            element.Initialized += OnInitialized;
    }

    static void OnInitialized(object? sender, EventArgs e)
    {
        var element = (FrameworkElement)sender!;
        element.Initialized -= OnInitialized;
        Apply(element);
    }

    static void Apply(FrameworkElement element)
    {
        double factor = GetFactor(element);
        switch (element)
        {
            // It does not touch the font size, which belongs to styles and triggers. Its own MaxWidth or Height grow too.
            case TextBlock when factor == 1.0:
                element.ClearValue(FrameworkElement.LayoutTransformProperty);
                break;
            case TextBlock:
                var larger = new ScaleTransform(factor, factor);
                larger.Freeze();
                element.LayoutTransform = larger;
                break;
            // Its letters are part of the lens, so the whole piece grows, and nothing inside grows again.
            case LiquidSegments { Child: { } pieces }:
                SetFactor(pieces, 1.0);
                element.LayoutTransform = factor == 1.0 ? Transform.Identity : new ScaleTransform(RowOf(factor), RowOf(factor));
                break;
            case TextBoxBase:
                Grow(element, Control.FontSizeProperty, factor);
                break;
            // A height without a width is a row; with both, the box of an icon.
            case Grid { Width: double.NaN }:
                Grow(element, FrameworkElement.HeightProperty, RowOf(factor));
                break;
            case Button { Content: string }:
                Grow(element, FrameworkElement.WidthProperty, RowOf(factor));
                break;
        }
    }

    static void Grow(FrameworkElement element, DependencyProperty size, double by)
    {
        double own = (double)element.GetValue(OwnProperty);
        if (double.IsNaN(own))
        {
            own = (double)element.GetValue(size);
            if (double.IsNaN(own))
                return;
            element.SetValue(OwnProperty, own);
        }
        element.SetCurrentValue(size, own * by);
    }
}
