using System.Windows;
using System.Windows.Controls;

namespace Scout.Glass;

/// <summary>This suite checks what the settings save. The real sample needs the whole glass and the capture of the desktop;
/// Scout.Screens.Checks draws it.</summary>
public sealed class GlassSample : Decorator
{
    internal bool Lens { get; init; } = true;
    public FrameworkElement? Scene { get; set; }
    public int BackdropTint { get; set; }
    public int LiquidGlassIntensity { get; set; }
    public int GlassRelief { get; set; }
    public bool UseBackdrop { get; set; }
    public bool FrostFromDesktop { get; set; }
}

/// <summary>The size of the text is read from Windows Runtime, which this suite does not have.</summary>
internal static class TextScale
{
    internal const double Current = 1, Row = 1;
    internal static bool IsLarge => false;
    internal static void SetFactor(DependencyObject o, double value) { }
}
