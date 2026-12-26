using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Scout.Core;
using Scout.Glass;

namespace Scout;

/// <summary>A small search bar over a made-up wallpaper, in Settings. It changes with the sliders of the glass. What is behind
/// is always the same drawing, never the desktop, so two settings can be compared and nothing of the user shows.</summary>
internal sealed class GlassPreview : Grid
{
    const double Tall = 104, BarHeight = 44, BarMargin = 28, Corner = 12;

    readonly Grid scene = new() { ClipToBounds = true };

    internal GlassPreview()
    {
        Height = Tall;
        // It is a picture of the bar.
        TextScale.SetFactor(this, 1.0);
        IsHitTestVisible = false;
        Paint();
        Children.Add(scene);
        Children.Add(Bar());
    }

    /// <summary>The values that are on the screen, saved or not.</summary>
    internal void Show(int tint, int intensity, int relief, bool transparency, bool frost)
    {
        glass.BackdropTint = tint;
        glass.LiquidGlassIntensity = intensity;
        glass.GlassRelief = relief;
        glass.UseBackdrop = transparency;
        glass.FrostFromDesktop = frost;
    }

    // Behind the icon and the words, so it does not bend them.
    /// <summary>Off only to draw it in a test: a picture taken of a window leaves out what the graphics card bends.</summary>
    internal static bool Lens { get; set; } = true;

    readonly GlassSample glass = new() { Lens = Lens, Height = BarHeight, Margin = new Thickness(BarMargin, 0, BarMargin, 0), VerticalAlignment = VerticalAlignment.Center };

    // Large shapes for the colour that comes through, and thin lines that show how the edge bends.
    void Paint()
    {
        var drawing = new DrawingGroup();
        void Add(string shape, Brush fill) => drawing.Children.Add(new GeometryDrawing(fill, null, Geometry.Parse(shape)));
        Add("M0,0 H640 V104 H0 Z", Slope("#2C6E9E", "#12325C"));
        Add("M250,0 C330,60 470,8 640,34 V0 Z", Solid("#F2A35E"));
        Add("M0,70 C120,24 260,96 400,56 S580,40 640,62 V104 H0 Z", Slope("#F7C98B", "#D9653B"));
        Add("M0,92 C150,62 300,110 460,82 S600,84 640,78 V104 H0 Z", Solid("#4A2A66"));
        var line = new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)), 1.5);
        for (double x = 24; x < 640; x += 44) drawing.Children.Add(new GeometryDrawing(null, line, new LineGeometry(new Point(x, 0), new Point(x - 22, Tall))));
        drawing.ClipGeometry = new RectangleGeometry(new Rect(0, 0, 640, Tall));
        drawing.Freeze();
        scene.Children.Add(new Rectangle { Fill = new DrawingBrush(drawing) { Stretch = Stretch.UniformToFill } });
    }

    UIElement Bar()
    {
        var bar = new Grid();
        glass.Scene = scene;
        bar.Children.Add(glass);
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(BarMargin + 18, 0, BarMargin + 18, 0) };
        var icon = new Path { Width = 17, Height = 17, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(Path.DataProperty, "SearchMaterialIcon");
        icon.SetResourceReference(Shape.FillProperty, "Ink");
        var words = new TextBlock { FontSize = 15, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        words.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        UiText.Bind(words, TextBlock.TextProperty, UiStrings.SearchPlaceholder);
        row.Children.Add(icon);
        row.Children.Add(words);
        bar.Children.Add(row);
        return bar;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        scene.Clip = new RectangleGeometry(new Rect(info.NewSize), Corner, Corner);
    }

    static Brush Solid(string color) => (Brush)new BrushConverter().ConvertFromInvariantString(color)!;
    static Brush Slope(string from, string to) => new LinearGradientBrush((Color)ColorConverter.ConvertFromString(from), (Color)ColorConverter.ConvertFromString(to), 90);
}
