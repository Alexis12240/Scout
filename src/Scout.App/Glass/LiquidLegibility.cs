using System;
using System.Collections.Generic;
using System.Windows.Controls;
using System.Windows.Media;

namespace Scout.Glass;

/// <summary>Keeps the text on one island readable while the desktop behind it changes: more tint where the text would
/// not be readable (in a tall piece, only in that strip), more shadow over a busy background and under a taller piece, more light on the
/// edge over an almost black one. The tint never drops below the one the user chose.</summary>
public sealed class LiquidLegibility
{
    // Rising to protect the text is quick; giving transparency back is slow, so video behind the glass does not pulse.
    const double ProtectSeconds = 0.06;
    const double RelaxSeconds = 0.30;
    // A panel that grows and shrinks while one types gets there in about 200 ms.
    const double ThickenSeconds = 0.05;
    const double LevelStep = 8.0;
    const int BusySteps = 6;
    // Mean level of the desktop under which it counts as black, and the one from which it no longer does.
    const double BlackBelow = 20.0, BlackUntil = 26.0;

    static readonly Dictionary<(Brush Base, long Steps, Color Text, double TextBottom, bool Cards), Brush> cache = [];

    readonly Border tint;
    readonly ContactShadow? shadow;
    readonly GlassRim? rim;
    readonly double textBottom;
    readonly bool slim;
    Brush? baseline;
    Brush? shown;
    bool dark;
    Color text;
    bool sampled;
    // One level for a thin piece, and one per strip for a tall one.
    readonly double[] levels, targetLevels;
    double busy, targetBusy, boost = 1.0, targetBoost = 1.0, thickness, targetThickness;
    bool joined, solid;
    long holdUntil;
    bool held, cards;
    BackdropSample? waiting;

    /// <param name="slim">A capsule of one line, like the bar and the player: its tint answers as a whole and not by strips.</param>
    public LiquidLegibility(Border tint, ContactShadow? shadow, double textBottom = 1.0, bool slim = false, GlassRim? rim = null)
    {
        this.slim = slim;
        levels = new double[slim ? 1 : BackdropSample.Rows];
        targetLevels = new double[levels.Length];
        this.textBottom = textBottom;
        this.tint = tint;
        this.shadow = shadow;
        this.rim = rim;
        // What was behind it the last time says nothing about where it comes back.
        tint.IsVisibleChanged += (_, _) => Forget();
        tint.SizeChanged += (_, _) => Thicken();
        Thicken();
    }

    /// <summary>The height changed by itself, with nothing new behind the glass; <see cref="Advance"/> takes the shadow there.</summary>
    internal event Action? Unsettled;

    /// <summary>While it is one body with the bar it casts the shadow of the bar, and it thickens when it lets go.</summary>
    internal bool Joined
    {
        get => joined;
        set
        {
            if (joined == value) return;
            joined = value;
            Thicken();
        }
    }

    void Thicken()
    {
        targetThickness = joined ? 0.0 : GlassThickness.Of(tint.ActualHeight);
        if (joined || !sampled || baseline is null)
        {
            // Nobody has seen it with another shadow yet, or the glass of the bar draws it.
            thickness = targetThickness;
            if (!solid) ShowShadow(sampled ? busy : 0.5);
            return;
        }
        Settled = Arrived;
        if (!Settled) Unsettled?.Invoke();
    }

    void ShowShadow(double over)
    {
        if (shadow is not null) shadow.Strength = GlassThickness.Shadow(thickness, Math.Round(over * BusySteps) / BusySteps);
    }

    public bool Settled { get; private set; } = true;

    /// <summary>While the glass travels or changes shape its tint stays as it is, whatever goes by behind it. The last thing
    /// seen counts when it is let go. The desktop itself stays live.</summary>
    public bool Held
    {
        get => held;
        set
        {
            held = value;
            if (held || waiting is not { } last) return;
            waiting = null;
            Observe(last);
        }
    }

    /// <summary>The text is on cards, as in the settings, and they are lighter than the glass.</summary>
    public bool Cards
    {
        get => cards;
        set
        {
            if (cards == value) return;
            cards = value;
            if (sampled && baseline is not null) Show();
        }
    }

    /// <summary>The next look at the desktop counts as the first one, and is applied at once.</summary>
    void Forget()
    {
        sampled = false;
        waiting = null;
        thickness = targetThickness;
        Settled = true;
    }

    /// <summary>The tint the user chose. Null turns the adaptation off, as in high contrast.</summary>
    public void SetBaseline(Brush? brush, bool isDark, Color textColor)
    {
        if (dark != isDark)
        {
            // The theme change blends the glass by itself first.
            sampled = false;
            waiting = null;
            holdUntil = Environment.TickCount64 + 300;
        }
        baseline = brush as LinearGradientBrush;
        dark = isDark;
        text = textColor;
        shown = null;
        solid = baseline is null;
        if (solid)
        {
            Settled = true;
            // The solid material has the same shadow over everything.
            if (shadow is not null) shadow.Strength = ContactShadow.SolidRest;
            boost = targetBoost = 1.0;
            if (rim is not null) rim.Boost = 1.0;
            return;
        }
        if (sampled) Show();
        else Thicken();
    }

    public void Observe(BackdropSample sample)
    {
        if (baseline is null || Environment.TickCount64 < holdUntil)
        {
            return;
        }
        if (held && sampled)
        {
            waiting = sample;
            return;
        }
        double Worst(int strip) => levels.Length > 1 && sample.Strips is { } strips
            ? dark ? strips[strip].Brightest : strips[strip].Darkest
            : dark ? sample.Brightest : sample.Darkest;
        if (!sampled)
        {
            sampled = true;
            for (int i = 0; i < levels.Length; i++) levels[i] = targetLevels[i] = Worst(i);
            busy = targetBusy = sample.Busy;
            boost = targetBoost = BoostOver(sample.Average);
            thickness = targetThickness;
            Show();
            return;
        }
        // A dead band: noise, a blinking caret or a cursor behind the glass must not move it, as long as the tint covers them.
        for (int i = 0; i < levels.Length; i++)
        {
            double worst = Worst(i), covered = Step(targetLevels[i]) * LevelStep;
            if (Math.Abs(worst - targetLevels[i]) > 6.0 || (dark ? worst > covered : worst < covered)) targetLevels[i] = worst;
        }
        if (Math.Abs(sample.Busy - targetBusy) > 0.12) targetBusy = sample.Busy;
        targetBoost = BoostOver(sample.Average);
        Settled = Arrived;
        if (Settled && !ReferenceEquals(tint.Background, shown)) Show();
    }

    public void Advance(double seconds, bool animate)
    {
        if (Settled || baseline is null)
        {
            Settled = true;
            return;
        }
        if (!animate)
        {
            targetLevels.CopyTo(levels, 0);
            busy = targetBusy;
            boost = targetBoost;
            thickness = targetThickness;
        }
        else
        {
            for (int i = 0; i < levels.Length; i++)
            {
                bool worse = dark ? targetLevels[i] > levels[i] : targetLevels[i] < levels[i];
                levels[i] = Approach(levels[i], targetLevels[i], seconds, worse ? ProtectSeconds : RelaxSeconds, 1.0);
            }
            busy = Approach(busy, targetBusy, seconds, targetBusy > busy ? ProtectSeconds : RelaxSeconds, 0.02);
            boost = Approach(boost, targetBoost, seconds, RelaxSeconds, 0.005);
            thickness = Approach(thickness, targetThickness, seconds, ThickenSeconds, 0.02);
        }
        Settled = Arrived;
        Show();
    }

    bool Arrived => levels.AsSpan().SequenceEqual(targetLevels) && busy == targetBusy && boost == targetBoost && thickness == targetThickness;

    // Two limits, so a desktop that is about that dark does not make the edge blink.
    double BoostOver(double average) => average < (targetBoost > 1.0 ? BlackUntil : BlackBelow) ? GlassRim.OverBlack : 1.0;

    static double Approach(double value, double target, double seconds, double time, double snap)
    {
        value += (target - value) * (1.0 - Math.Exp(-Math.Max(0.0, seconds) / time));
        return Math.Abs(target - value) <= snap ? target : value;
    }

    // Rounded towards the unfavourable side, so a step never leaves the text short of contrast.
    int Step(double value) => (int)(dark ? Math.Ceiling(value / LevelStep) : Math.Floor(value / LevelStep));

    void Show()
    {
        if (baseline is not LinearGradientBrush source)
        {
            return;
        }
        Span<double> shownLevels = stackalloc double[levels.Length];
        long steps = 0;
        for (int i = 0; i < levels.Length; i++)
        {
            int step = Step(levels[i]);
            steps = steps << 6 | (uint)step;
            shownLevels[i] = Math.Clamp(step * LevelStep, 0.0, 255.0);
        }
        var key = ((Brush)source, steps, text, textBottom, cards);
        if (!cache.TryGetValue(key, out var brush))
        {
            if (cache.Count > 512) cache.Clear();
            brush = slim ? GlassContrast.Adapt(source, dark, text, shownLevels[0], textBottom) : GlassContrast.Adapt(source, dark, text, shownLevels, cards);
            cache[key] = brush;
        }
        if (!ReferenceEquals(tint.Background, brush)) tint.Background = brush;
        shown = brush;
        if (rim is not null) rim.Boost = boost;
        ShowShadow(busy);
    }
}
