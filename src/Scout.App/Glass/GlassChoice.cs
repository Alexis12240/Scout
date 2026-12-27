using System;
using System.Windows;
using System.Windows.Media;

namespace Scout.Glass;

/// <summary>The glass the user chose in the settings. It is the only place that turns those numbers into a look, for the
/// launcher and for the sample in the settings, so what the sample shows is what the bar gets.</summary>
/// <param name="Tint">0 to 100.</param>
/// <param name="Intensity">How much it bends, 0 to 100.</param>
/// <param name="Relief">Light on the edge, 0 to 100.</param>
/// <param name="Transparency">Off, all of Scout is plain and opaque.</param>
/// <param name="FrostFromDesktop">Too little intensity to bend still shows the desktop, blurred.</param>
internal readonly record struct GlassChoice(int Tint, int Intensity, int Relief, bool Transparency, bool FrostFromDesktop)
{
    /// <summary>Intensity from which the glass bends.</summary>
    internal const int BendsFrom = 15;

    /// <summary>Relief at which the edge looks as designed.</summary>
    internal const int DesignedRelief = 72;

    internal bool Bends => Intensity >= BendsFrom;

    /// <param name="contrast">High contrast of Windows.</param>
    /// <param name="effects">"Transparency effects" of Windows.</param>
    /// <param name="unread">The desktop cannot be read.</param>
    internal GlassLook Look(bool contrast, bool effects, bool unread)
    {
        bool wanted = Transparency && effects && !contrast && (Bends || FrostFromDesktop);
        return new(contrast, !contrast && (!wanted || unread), wanted, wanted && !unread, Bends ? Math.Clamp(Intensity, 0, 100) : 0,
            contrast ? 0.0 : Math.Clamp(Relief / (double)DesignedRelief, 0.0, 1.0));
    }
}

/// <param name="Frosted">A solid material takes the place of the glass.</param>
/// <param name="Wanted">There would be glass if the desktop could be read.</param>
/// <param name="Live">What is behind is seen.</param>
/// <param name="Power">Intensity for the lens; 0 only blurs.</param>
/// <param name="Edge">How much of the light on the edge is seen.</param>
internal readonly record struct GlassLook(bool Contrast, bool Frosted, bool Wanted, bool Live, int Power, double Edge)
{
    /// <summary>Line around it: only high contrast has one, thick enough to be seen.</summary>
    internal Thickness Border => new(Contrast ? 2.0 : 0.0);
}
