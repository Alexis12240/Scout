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

    internal Tally Counts { get; } = new();

    /// <summary>Whether to look from now on. Asked twice each second and when the window appears.</summary>
    internal void Follow(bool inUse)
    {
        if (inUse == following) return;
        following = inUse;
        if (inUse)
        {
            last = 0; startedAt = Stopwatch.GetTimestamp(); cpuAtStart = ThreadCpu();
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
            if (gap < AsleepMs) Counts.Add(scene, load, gap);
        }
        last = now;
    }

    internal string Report()
    {
        if (following) { Follow(false); Follow(true); }
        if (Counts.Seconds < 1) return UiText.Get(Core.UiStrings.FramesNone);
        var text = new StringBuilder(UiText.Get(Core.UiStrings.FramesTitle, ScreenHz(), Math.Round(100 * cpuMs / Math.Max(1, watchedMs))));
        foreach (var line in Counts.Worst(10))
            text.Append('\n').Append(UiText.Get(Core.UiStrings.FramesLine, line.Name, Math.Round(line.Frames / Math.Max(.001, line.Seconds)),
                Math.Round(100.0 * line.Late / line.Frames, 1), line.Stumbles, Math.Round(line.WorstMs), Math.Round(line.Seconds, 1)));
        return text.ToString();
    }

    /// <summary>The counts, apart from the screen they come from.</summary>
    internal sealed class Tally
    {
        sealed class Count { public int Frames, Late, Stumbles; public double Ms, WorstMs; }
        internal readonly record struct Line(string Name, int Frames, int Late, int Stumbles, double Seconds, double WorstMs);
        readonly Dictionary<(string, FrameLoad), Count> counts = [];

        internal double Seconds => counts.Values.Sum(count => count.Ms) / 1000;

        internal void Add(string scene, FrameLoad load, double ms)
        {
            if (!counts.TryGetValue((scene, load), out var count)) counts[(scene, load)] = count = new();
            count.Frames++; count.Ms += ms; count.WorstMs = Math.Max(count.WorstMs, ms);
            if (ms > LateMs) count.Late++;
            if (ms > StumbleMs) count.Stumbles++;
        }

        /// <summary>First what lost the most time in late frames.</summary>
        internal Line[] Worst(int most) => [.. counts
            .Select(pair => new Line(Name(pair.Key.Item1, pair.Key.Item2), pair.Value.Frames, pair.Value.Late, pair.Value.Stumbles, pair.Value.Ms / 1000, pair.Value.WorstMs))
            .Where(line => line.Seconds >= .25)
            .OrderByDescending(line => line.Late).ThenByDescending(line => line.Seconds).Take(most)];

        static string Name(string scene, FrameLoad load) => load == FrameLoad.None ? scene
            : scene + " + " + load.ToString().ToLower(CultureInfo.InvariantCulture).Replace(", ", " + ");
    }

    static int ScreenHz()
    {
        IntPtr screen = GetDC(IntPtr.Zero);
        try { return GetDeviceCaps(screen, 116); }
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
