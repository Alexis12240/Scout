using System;

namespace Scout.Core;

/// <summary>The live engines lose or mistake the first word when the voice begins at once: they hear a quiet room first.</summary>
public static class VoiceLeadIn
{
    /// <summary>0.6 s at 16 kHz.</summary>
    public const int Samples = 9600;

    public static float[] Quiet()
    {
        var random = new Random(1);
        var quiet = new float[Samples];
        for (int i = 0; i < quiet.Length; i++)
        {
            quiet[i] = (random.NextSingle() - .5f) * 3e-4f;
        }

        return quiet;
    }
}
