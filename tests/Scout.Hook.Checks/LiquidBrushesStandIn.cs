namespace Scout.Glass;
/// <summary>The only thing the edge and the shadow ask of the brushes of the glass, for the suites that do not carry them.</summary>
internal static class LiquidBrushes
{
    internal static bool IsHighContrast=>ThemePalette.HighContrast||System.Windows.SystemParameters.HighContrast;
}
