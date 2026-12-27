using System.Windows;

namespace Scout.Glass;

/// <summary>The size of the text is read from Windows Runtime, which the suites that link this file do not have.
/// Scout.Screens.Checks draws every screen with the real one.</summary>
internal static class TextScale
{
    internal const double Current = 1, Row = 1;
    internal static bool IsLarge => false;
    internal static void SetFactor(DependencyObject o, double value) { }
    internal static void Fit(Window window, FrameworkElement content) { }
}
