using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;

namespace Scout;

/// <summary>
/// Which frames arrived late while Scout was being used, and what it was doing. It only looks while the window is in use,
/// keeps nothing but counts by category in memory, and is read in the status report. Window thread only, except <see cref="Tally"/>.
/// </summary>
internal sealed class FrameLog(Func<(string Scene, FrameLoad Load)> context)
{
    /// <summary>Longer than this one frame was missed on any screen of 60 Hz or more.</summary>
    internal const double LateMs = 25;
    /// <summary>Longer than this it is seen as a stumble.</summary>
    internal const double StumbleMs = 50;
    /// <summary>The machine slept, or the thread was stopped from outside: it says nothing about the drawing.</summary>
    const double AsleepMs = 5000;

    bool following;
    long last;
    long cpuAtStart, startedAt;
    double cpuMs, watchedMs;
    int hz = 60;

    // The glass: how long after the desktop it shows each picture, and how many it takes when nobody uses Scout.
    readonly Spread delays = new();
    long restingSince;
    double restedMs;
    int restingPictures;

    internal void Glass(TimeSpan after)
    {
        if (restingSince != 0) restingPictures++;
        else delays.Add(after.TotalMilliseconds);
    }

    void Rest(bool resting)
    {
        if (resting == (restingSince != 0)) return;
        if (!resting) restedMs += Stopwatch.GetElapsedTime(restingSince).TotalMilliseconds;
        restingSince = resting ? Stopwatch.GetTimestamp() : 0;
    }

    internal Tally Counts { get; } = new();
    /// <summary>The same, only since it was last asked for.</summary>
    Tally recent = new();
    internal int Hz => hz;

    internal Tally.Line[] Since()
    {
        var lines = recent.Worst(12);
        recent = new();
        return lines;
    }

    /// <summary>Whether to look from now on. Asked twice each second and when the window appears.</summary>
    /// <param name="shown">It is on the screen, used or not.</param>
    internal void Follow(bool inUse, bool shown = true)
    {
        Rest(shown && !inUse);
        if (inUse == following) return;
        following = inUse;
        if (inUse)
        {
            hz = ScreenHz(); last = 0; startedAt = Stopwatch.GetTimestamp(); cpuAtStart = ThreadCpu();
            CompositionTarget.Rendering += OnFrame;
            return;
        }
        CompositionTarget.Rendering -= OnFrame;
        watchedMs += Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
        cpuMs += (ThreadCpu() - cpuAtStart) / 10000.0;
    }

    void OnFrame(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        if (last != 0)
        {
            double gap = Stopwatch.GetElapsedTime(last, now).TotalMilliseconds;
            var (scene, load) = context();
            if (gap < AsleepMs)
            {
                Counts.Add(scene, load, gap, 1500.0 / hz);
                recent.Add(scene, load, gap, 1500.0 / hz);
            }
        }
        last = now;
    }

    internal string Report()
    {
        if (following) { Follow(false); Follow(true); }
        if (Counts.Seconds < 1) return UiText.Get(Core.UiStrings.FramesNone);
        var text = new StringBuilder(UiText.Get(Core.UiStrings.FramesTitle, hz, Math.Round(100 * cpuMs / Math.Max(1, watchedMs))));
        foreach (var line in Counts.Worst(10))
            text.Append('\n').Append(UiText.Get(Core.UiStrings.FramesLine, line.Name, Math.Round(line.Frames / Math.Max(.001, line.Seconds)),
                Math.Round(100.0 * line.Late / line.Frames, 1), line.Stumbles, Math.Round(line.WorstMs), Math.Round(line.Seconds, 1),
                Math.Round(line.MostMs, 1), Math.Round(100.0 * line.Missed / line.Frames, 1)));
        if (restingSince != 0) { Rest(false); Rest(true); }
        if (delays.Count > 0)
            text.Append('\n').Append(UiText.Get(Core.UiStrings.FramesGlass, Math.Round(delays.Most, 1), Math.Round(delays.Most * hz / 1000, 1), restingPictures, Math.Round(restedMs / 1000)));
        return text.ToString();
    }

    /// <summary>The counts, apart from the screen they come from.</summary>
    internal sealed class Tally
    {
        sealed class Count { public int Frames, Late, Missed, Stumbles; public double Ms, WorstMs; public readonly Spread Times = new(); }
        internal readonly record struct Line(string Name, int Frames, int Late, int Stumbles, double Seconds, double WorstMs, double MostMs, int Missed);
        readonly Dictionary<(string, FrameLoad), Count> counts = [];

        internal double Seconds => counts.Values.Sum(count => count.Ms) / 1000;

        /// <param name="beat">Longer than this, it missed its turn on the screen it is on.</param>
        internal void Add(string scene, FrameLoad load, double ms, double beat = LateMs)
        {
            if (!counts.TryGetValue((scene, load), out var count)) counts[(scene, load)] = count = new();
            count.Frames++; count.Ms += ms; count.WorstMs = Math.Max(count.WorstMs, ms);
            count.Times.Add(ms);
            if (ms > beat) count.Missed++;
            if (ms > LateMs) count.Late++;
            if (ms > StumbleMs) count.Stumbles++;
        }

        /// <summary>First what lost the most time in late frames.</summary>
        internal Line[] Worst(int most) => [.. counts
            .Select(pair => new Line(Name(pair.Key.Item1, pair.Key.Item2), pair.Value.Frames, pair.Value.Late, pair.Value.Stumbles, pair.Value.Ms / 1000, pair.Value.WorstMs, pair.Value.Times.Most, pair.Value.Missed))
            .Where(line => line.Seconds >= .25)
            .OrderByDescending(line => line.Late).ThenByDescending(line => line.Seconds).Take(most)];

        static string Name(string scene, FrameLoad load) => load == FrameLoad.None ? scene
            : scene + " + " + load.ToString().ToLower(CultureInfo.InvariantCulture).Replace(", ", " + ");
    }

    /// <summary>Times in half milliseconds. An average hides the very stumbles that are seen.</summary>
    internal sealed class Spread
    {
        readonly int[] steps = new int[401];
        internal int Count { get; private set; }
        internal void Add(double ms) { steps[(int)Math.Clamp(Math.Ceiling(ms * 2), 0, 400)]++; Count++; }

        /// <summary>95 of each 100 took this or less.</summary>
        internal double Most
        {
            get
            {
                int seen = 0;
                for (int i = 0; i < steps.Length; i++)
                    if ((seen += steps[i]) >= Count * .95) return i / 2.0;
                return 0;
            }
        }
    }

    static int ScreenHz()
    {
        IntPtr screen = GetDC(IntPtr.Zero);
        try { return Math.Max(30, GetDeviceCaps(screen, 116)); }
        finally { _ = ReleaseDC(IntPtr.Zero, screen); }
    }

    static long ThreadCpu() => GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user) ? kernel + user : 0;

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] static extern int GetDeviceCaps(IntPtr dc, int index);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] static extern bool GetThreadTimes(IntPtr thread, out long created, out long exited, out long kernel, out long user);
}

/// <summary>What else Scout, or the machine, had to do meanwhile.</summary>
[Flags]
internal enum FrameLoad { None = 0, Meaning = 1, Files = 2, Query = 4, Dictation = 8, Apps = 16, Battery = 32 }
