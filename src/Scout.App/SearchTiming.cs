using System;
using System.Diagnostics;
using System.Threading;
using Scout.Core;

namespace Scout;

/// <summary>
/// Owns the timing of the latest launcher search as Diagnostics reports it: the
/// pending keystroke timestamp, the debounce it adds, which scope the numbers
/// cover, and the launcher/first/first-local/complete marks. Display marks include
/// the debounce when the search came from typing; Work* marks exclude debounce.
/// Timestamps are <see cref="Stopwatch"/> ticks passed in by the caller so the
/// rules can be checked without a real clock.
/// UI thread only, except <see cref="NoteInput"/>/<see cref="SinceInput"/>, which
/// use the same interlocked handoff as the window code they replace.
/// </summary>
internal sealed class SearchTiming
{
    long pendingInput;
    long generation;
    Run? activeRun;

    public UiString Scope { get; private set; } = UiStrings.InternalQuery;
    public double DebounceMs { get; private set; }
    public bool IsTyped { get; private set; }
    public double? LauncherMs { get; private set; }
    public double? FirstMs { get; private set; }
    public double? LocalFirstMs { get; private set; }
    public double? CompleteMs { get; private set; }
    public double? WorkLauncherMs { get; private set; }
    public double? WorkFirstMs { get; private set; }
    public double? WorkLocalFirstMs { get; private set; }
    public double? WorkCompleteMs { get; private set; }

    /// <summary>A keystroke or filter change scheduled a search.</summary>
    public void NoteInput(long timestamp) => Volatile.Write(ref pendingInput, timestamp);

    /// <summary>Time since the pending keystroke. Once a search consumed it this
    /// measures from timestamp zero, i.e. "no recent unconsumed input".</summary>
    public TimeSpan SinceInput(long now) => Stopwatch.GetElapsedTime(Volatile.Read(ref pendingInput), now);

    /// <summary>Starts timing a search: consumes the pending keystroke, if any,
    /// as its debounce and clears the previous search's marks.</summary>
    public void Begin(long now) => BeginRun(now);

    /// <summary>Starts an isolated timing run for one search invocation so overlapping
    /// cancelled searches cannot overwrite the telemetry marks of another run.</summary>
    public Run BeginRun(long now)
    {
        long requested = Interlocked.Exchange(ref pendingInput, 0L);
        double debounce = requested > 0 ? Stopwatch.GetElapsedTime(requested, now).TotalMilliseconds : 0;
        bool typed = requested > 0;
        long runId = ++generation;
        var run = new Run(this, runId, now, debounce, typed);
        activeRun = run;

        DebounceMs = debounce;
        IsTyped = typed;
        Scope = typed ? UiStrings.FromUIRequestIncluding : UiStrings.InternalQueryExcludingDebounce;
        LauncherMs = FirstMs = LocalFirstMs = CompleteMs = null;
        WorkLauncherMs = WorkFirstMs = WorkLocalFirstMs = WorkCompleteMs = null;
        return run;
    }

    public double Elapsed(long now) => activeRun?.Elapsed(now) ?? 0;

    /// <summary>The launcher rows (apps, commands) were published before documents.</summary>
    public void LauncherPublished(long now) => activeRun?.LauncherPublished(now);

    /// <summary>Any publication; keeps the earliest.</summary>
    public void FirstPublished(long now) => activeRun?.FirstPublished(now);

    /// <summary>The first file or folder row became visible; keeps the earliest.</summary>
    public void LocalPublished(long now) => activeRun?.LocalPublished(now);

    public void Completed(long now) => activeRun?.Completed(now);

    void SyncFrom(Run run)
    {
        if (run.Generation != generation) return;
        LauncherMs = run.LauncherMs;
        FirstMs = run.FirstMs;
        LocalFirstMs = run.LocalFirstMs;
        CompleteMs = run.CompleteMs;
        WorkLauncherMs = run.WorkLauncherMs;
        WorkFirstMs = run.WorkFirstMs;
        WorkLocalFirstMs = run.WorkLocalFirstMs;
        WorkCompleteMs = run.WorkCompleteMs;
    }

    internal sealed class Run(SearchTiming owner, long generation, long started, double debounceMs, bool isTyped)
    {
        public long Generation => generation;
        public double DebounceMs => debounceMs;
        public bool IsTyped => isTyped;
        public double? LauncherMs { get; private set; }
        public double? FirstMs { get; private set; }
        public double? LocalFirstMs { get; private set; }
        public double? CompleteMs { get; private set; }
        public double? WorkLauncherMs { get; private set; }
        public double? WorkFirstMs { get; private set; }
        public double? WorkLocalFirstMs { get; private set; }
        public double? WorkCompleteMs { get; private set; }

        public double WorkElapsed(long now) => Math.Max(0, Stopwatch.GetElapsedTime(started, now).TotalMilliseconds);
        public double Elapsed(long now) => DebounceMs + WorkElapsed(now);

        public void LauncherPublished(long now)
        {
            double work = WorkElapsed(now);
            double total = DebounceMs + work;
            LauncherMs ??= total;
            WorkLauncherMs ??= work;
            FirstMs ??= total;
            WorkFirstMs ??= work;
            owner.SyncFrom(this);
        }

        public void FirstPublished(long now)
        {
            double work = WorkElapsed(now);
            double total = DebounceMs + work;
            FirstMs ??= total;
            WorkFirstMs ??= work;
            owner.SyncFrom(this);
        }

        public void LocalPublished(long now)
        {
            double work = WorkElapsed(now);
            double total = DebounceMs + work;
            LocalFirstMs ??= total;
            WorkLocalFirstMs ??= work;
            owner.SyncFrom(this);
        }

        public void Completed(long now)
        {
            double work = WorkElapsed(now);
            double total = DebounceMs + work;
            CompleteMs = total;
            WorkCompleteMs = work;
            FirstMs ??= total;
            WorkFirstMs ??= work;
            owner.SyncFrom(this);
        }
    }
}
