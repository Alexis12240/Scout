using System;

namespace Scout.Core;

/// <summary>What was dictated is heard twice: by the engine that writes while the person speaks, and, once they stop, by a
/// larger one that has the whole phrase. This decides which of the two is believed.</summary>
public static class SecondHearing
{
    /// <summary>The careful one, also when both have little in common: that is when the live one heard worst. It stays silent
    /// with noise and music alone. Only an order that the live one got whole is not lost to a phrase that is none, which is
    /// what the careful one writes when somebody else talks louder, in a film.</summary>
    /// <param name="understood">Whether Scout can carry out these words as they are.</param>
    public static string Choose(string? live, string? careful, Func<string, bool> understood)
    {
        ArgumentNullException.ThrowIfNull(understood);
        live = (live ?? "").Trim();
        careful = (careful ?? "").Trim();
        if (DictationText.Letters(careful).Length == 0) return live;
        return live.Length > 0 && !understood(careful) && understood(live) ? live : careful;
    }
}
