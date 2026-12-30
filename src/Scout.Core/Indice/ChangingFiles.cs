using System.Collections.Concurrent;

namespace Scout.Core;

/// <summary>Files another program keeps rewriting: a log, a database, a chat history. The first
/// reads are immediate, so a document being edited is searchable as always; from then on each new
/// version waits longer, up to five minutes, or until the file has been quiet for a while. The
/// last version is always read. Text already replaced is never offered as current, so while it
/// waits the file is found by its name. Kept in memory: paths never leave the process.</summary>
public sealed class ChangingFiles(TimeProvider? timeProvider = null)
{
    public const int PromptReads = 3;
    public static readonly TimeSpan MaximumWait = TimeSpan.FromMinutes(5);
    static readonly TimeSpan CalmAfter = TimeSpan.FromMinutes(10);
    const int Capacity = 4096;

    readonly record struct Reading(long Stamp, int Streak, DateTimeOffset At);
    readonly ConcurrentDictionary<string, Reading> readings = new(StringComparer.OrdinalIgnoreCase);
    readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    public static TimeSpan WaitAfter(int streak) => streak < PromptReads
        ? TimeSpan.Zero
        : TimeSpan.FromMinutes(Math.Min(MaximumWait.TotalMinutes, Math.Pow(2, Math.Min(streak - PromptReads, 10))));

    /// <summary>A read of this version starts, whether it ends well or the file turns out to be in use.</summary>
    public void ReadStarted(string path, long stamp)
    {
        var now = clock.GetUtcNow();
        if (readings.Count >= Capacity && !readings.ContainsKey(path))
            foreach (var old in readings)
                if (now - old.Value.At > MaximumWait + CalmAfter) readings.TryRemove(old);
        if (readings.Count >= Capacity && !readings.ContainsKey(path)) return;
        readings.AddOrUpdate(path, _ => new(stamp, 1, now), (_, last) =>
            last.Stamp == stamp ? last
            : now - last.At > WaitAfter(last.Streak) + CalmAfter ? new(stamp, 1, now)
            : new(stamp, last.Streak + 1, now));
    }

    /// <summary>True while a new version of a file that keeps changing should wait.</summary>
    /// <param name="stamp">Last write of the version to read, in UTC ticks.</param>
    public bool ShouldWait(string path, long stamp)
    {
        if (!readings.TryGetValue(path, out var last) || last.Stamp == stamp) return false;
        var wait = WaitAfter(last.Streak);
        if (wait == TimeSpan.Zero) return false;
        var now = clock.GetUtcNow();
        if (now - last.At >= wait) return false;
        // Quiet for half the wait, and never less than a minute: the program is done with it, no need to wait more.
        return now.UtcTicks - stamp < Math.Max(TimeSpan.TicksPerMinute, wait.Ticks / 2);
    }
}
