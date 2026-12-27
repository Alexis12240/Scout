using System;
using System.Windows;
using System.Windows.Media;

namespace Scout.Glass;

/// <summary>How tall each bar is while something plays: pure functions, without a clock or a sound card.</summary>
internal static class BarRhythm
{
    public const int Count = 5;

    /// <summary>Nothing has played yet: the button still has to look like music.</summary>
    static readonly double[] Idle = [0.42, 0.78, 1.0, 0.66, 0.42];
    static readonly double[] Weight = [0.62, 0.86, 1.0, 0.80, 0.58];

    public static double Still(int bar) => Idle[bar];

    /// <param name="loudness">What is heard now, 0 to 1, or null when Windows does not say.</param>
    public static double At(int bar, double seconds, double? loudness)
    {
        double swing = 0.5 + 0.5 * Math.Sin(seconds * (7.0 + bar * 2.3) + bar * 2.7) * Math.Sin(seconds * (3.1 + bar) + bar);
        double level = loudness ?? 0.35 + 0.65 * Math.Pow(1.0 - seconds * 2.0 % 1.0, 2.0);
        return Math.Clamp(level * (Weight[bar] * 0.45 + 0.70 * swing), 0.0, 1.0);
    }
}

/// <summary>Turns the level of the sound card into how loud this moment is for this song, so a quiet one also moves.</summary>
internal struct Loudness
{
    double high, low;

    /// <summary>Null when nothing has been heard for a while: it plays without sound here, or on another device.</summary>
    public double? Hear(double peak, double seconds)
    {
        peak = Math.Clamp(peak, 0.0, 1.0);
        double ease = 1.0 - Math.Exp(-seconds / 2.5);
        high = Math.Max(peak, high + (peak - high) * ease);
        low = Math.Min(peak, low + (peak - low) * ease);
        if (high < 0.003)
            return null;
        double span = Math.Max(high - low, high * 0.35);
        return Math.Clamp((peak - low) / span * 0.8 + 0.2 * peak / high, 0.0, 1.0);
    }
}

/// <summary>The button of the music in the bar: the cover and five bars with its colour, as wide as what it has to show.
/// In pause the cover stays and the bars rest as dots.</summary>
internal sealed class PlayingBars : FrameworkElement
{
    const double High = 32.0, BarWide = 3.0, BarGap = 2.0, Tallest = 18.0, Lowest = 3.0;
    internal const double CoverSize = 22.0, Narrow = 36.0, Wide = Narrow + CoverRoom;
    const double CoverRoom = 30.0;

    static readonly Brush Pill = Frozen(new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)));

    readonly double[] height = new double[BarRhythm.Count], speed = new double[BarRhythm.Count];
    double seconds, room, roomSpeed, away;
    Loudness loudness;
    Brush bars = Brushes.White;
    ImageBrush? cover;

    public PlayingBars()
    {
        IsHitTestVisible = false;
        Rest();
    }

    static Brush Frozen(Brush brush) { brush.Freeze(); return brush; }

    internal bool Playing { get; set; }

    /// <summary>Somebody is using Scout. Otherwise the bars settle and wait, without drawing anything more.</summary>
    internal bool Live { get; set; } = true;

    /// <summary>There is a song, playing or in pause.</summary>
    internal bool HasTrack { get; set; }

    /// <summary>Peak of the sound card, 0 to 1. Null when it cannot be read; then the bars keep a rhythm of their own.</summary>
    internal Func<double?>? Level { get; set; }

    /// <summary>How much of the cover is in the island instead of here, 0 to 1. It is never in both.</summary>
    internal double CoverAway
    {
        get => away;
        set
        {
            if (away == value)
                return;
            away = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>The cover is here, whole, and can leave from here.</summary>
    internal bool CoverHere => cover is not null && away == 0.0 && room > 0.5;

    internal void Wear(ImageBrush? art, Color color)
    {
        cover = art;
        bars = art is null ? Brushes.White : Paint(color);
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>The colour of the cover, as light as it needs to be over black.</summary>
    internal static Color Light(Color color)
    {
        double top = Math.Max(1.0, Math.Max(color.R, Math.Max(color.G, color.B))), r = color.R / top, g = color.G / top, b = color.B / top;
        for (double white = 0.0; ; white += 0.05)
        {
            var lighter = Color.FromRgb(Mix(r, white), Mix(g, white), Mix(b, white));
            if (white >= 1.0 || Luminance(lighter) >= 0.28)
                return lighter;
        }
        static byte Mix(double value, double white) => (byte)Math.Round(255.0 * (value + (1.0 - value) * white));
    }
    static double Luminance(Color c)
    {
        static double Linear(byte v) { double x = v / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }
    static Brush Paint(Color color)
    {
        var low = Light(color);
        byte Up(byte v) => (byte)(v + (255 - v) * 0.4);
        // Over the whole height, so a low bar has the middle colour and not both ends.
        var brush = new LinearGradientBrush(Color.FromRgb(Up(low.R), Up(low.G), Up(low.B)), low, new Point(0, (High - Tallest) / 2), new Point(0, (High + Tallest) / 2)) { MappingMode = BrushMappingMode.Absolute };
        return Frozen(brush);
    }

    double RoomWanted => (Playing || HasTrack) && cover is not null && !LiquidBrushes.IsHighContrast ? 1.0 : 0.0;
    double Target(int bar, double? heard) => Playing ? Live ? BarRhythm.At(bar, seconds, heard) : BarRhythm.Still(bar) : HasTrack ? 0.0 : BarRhythm.Still(bar);

    /// <summary>One step. False once nothing else moves.</summary>
    internal bool Advance(double dt)
    {
        seconds += dt;
        double? heard = Playing && Live && Level?.Invoke() is { } peak ? loudness.Hear(peak, dt) : null;
        bool moves = Playing && Live;
        for (int i = 0; i < height.Length; i++)
        {
            double target = Target(i, heard);
            LiquidSpring.Step(ref height[i], ref speed[i], target, Spring.Response, dt);
            moves |= height[i] != target;
        }
        double before = room;
        LiquidSpring.Step(ref room, ref roomSpeed, RoomWanted, Spring.Shape, dt);
        moves |= room != RoomWanted;
        if (before != room)
            InvalidateMeasure();
        InvalidateVisual();
        return moves;
    }

    /// <summary>Everything in its place at once: hidden, without the focus or without movement.</summary>
    internal void Rest()
    {
        for (int i = 0; i < height.Length; i++)
        {
            // Without movement what plays still has to look different from a pause.
            height[i] = Playing ? BarRhythm.Still(i) : Target(i, null);
            speed[i] = 0.0;
        }
        room = RoomWanted;
        roomSpeed = 0.0;
        InvalidateMeasure();
        InvalidateVisual();
    }

    double Extra => CoverRoom * Math.Max(0.0, room) * (1.0 - away);
    protected override Size MeasureOverride(Size available) => new(Narrow + Extra, High);

    /// <summary>Middle of the cover, from the corner of the button.</summary>
    internal static Point CoverCentre => new(5.0 + CoverSize / 2, High / 2);

    protected override void OnRender(DrawingContext drawing)
    {
        double shown = Math.Clamp(room, 0.0, 1.0) * (1.0 - away), wide = Narrow + Extra;
        if (shown > 0.0)
        {
            drawing.PushOpacity(shown);
            drawing.DrawRoundedRectangle(Pill, null, new Rect(0, 0, wide, High), High / 2, High / 2);
            drawing.Pop();
        }
        if (cover is not null && away == 0.0 && shown > 0.0)
            drawing.DrawEllipse(cover, null, CoverCentre, CoverSize / 2 * shown, CoverSize / 2 * shown);
        var ink = LiquidBrushes.IsHighContrast ? SystemColors.WindowTextBrush : bars;
        double all = BarRhythm.Count * BarWide + (BarRhythm.Count - 1) * BarGap, left = wide - (Narrow + all) / 2;
        for (int i = 0; i < height.Length; i++)
        {
            double tall = Lowest + (Tallest - Lowest) * Math.Clamp(height[i], 0.0, 1.0);
            drawing.DrawRoundedRectangle(ink, null, new Rect(left + i * (BarWide + BarGap), (High - tall) / 2, BarWide, tall), BarWide / 2, BarWide / 2);
        }
    }
}
