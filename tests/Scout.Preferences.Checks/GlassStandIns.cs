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
