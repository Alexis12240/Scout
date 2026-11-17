using System;
using System.Diagnostics;
using System.Threading;
using Scout.Core;

namespace Scout;

/// <summary>
/// Owns the timing of the latest launcher search as Diagnostics reports it: the
/// pending keystroke timestamp, the debounce it adds, which scope the numbers
/// cover, and the first/first-local/complete marks. All marks include the debounce
/// when the search came from typing. Timestamps are <see cref="Stopwatch"/> ticks
/// passed in by the caller so the rules can be checked without a real clock.
/// UI thread only, except <see cref="NoteInput"/>/<see cref="SinceInput"/>, which
/// use the same interlocked handoff as the window code they replace.
/// </summary>
internal sealed class SearchTiming
{
    long pendingInput;
    long started;
    public UiString Scope { get; private set; } = UiStrings.InternalQuery;
    public double DebounceMs { get; private set; }
    public double? FirstMs { get; private set; }
    public double? LocalFirstMs { get; private set; }
    public double? CompleteMs { get; private set; }

    /// <summary>A keystroke or filter change scheduled a search.</summary>
    public void NoteInput(long timestamp) => Volatile.Write(ref pendingInput, timestamp);

    /// <summary>Time since the pending keystroke. Once a search consumed it this
    /// measures from timestamp zero, i.e. "no recent unconsumed input".</summary>
    public TimeSpan SinceInput(long now) => Stopwatch.GetElapsedTime(Volatile.Read(ref pendingInput), now);

    /// <summary>Starts timing a search: consumes the pending keystroke, if any,
    /// as its debounce and clears the previous search's marks.</summary>
    public void Begin(long now)
    {
        long requested = Interlocked.Exchange(ref pendingInput, 0L);
        DebounceMs = requested > 0 ? Stopwatch.GetElapsedTime(requested, now).TotalMilliseconds : 0;
        Scope = requested > 0 ? UiStrings.FromUIRequestIncluding : UiStrings.InternalQueryExcludingDebounce;
        started = now;
        FirstMs = LocalFirstMs = CompleteMs = null;
    }

    public double Elapsed(long now) => DebounceMs + Stopwatch.GetElapsedTime(started, now).TotalMilliseconds;

    /// <summary>The launcher rows (apps, commands) were published before documents.</summary>
    public void LauncherPublished(long now) => FirstMs = Elapsed(now);

    /// <summary>Any publication; keeps the earliest.</summary>
    public void FirstPublished(long now) => FirstMs ??= Elapsed(now);

    /// <summary>The first file or folder row became visible; keeps the earliest.</summary>
    public void LocalPublished(long now) => LocalFirstMs ??= Elapsed(now);

    public void Completed(long now)
    {
        CompleteMs = Elapsed(now);
        FirstMs ??= CompleteMs;
    }
}
