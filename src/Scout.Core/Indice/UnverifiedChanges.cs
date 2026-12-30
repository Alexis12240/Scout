namespace Scout.Core;

/// <summary>
/// Changes the catalog could not confirm yet: a file that was written again while it was being
/// looked at, one another program holds shut, a folder still being filled. Each one used to ask
/// for a sweep of every selected folder, so a single busy file kept the whole catalog being
/// reread for as long as it was busy. The event stays in the journal and is tried again by
/// itself; only one that stays unconfirmed asks for the sweep, and the same path asks less and
/// less often. Nothing is forgotten: the event leaves the journal when it is confirmed or when a
/// complete sweep covers it.
/// </summary>
public sealed class UnverifiedChanges(TimeProvider clock)
{
    public static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(2), LongestRetry = TimeSpan.FromSeconds(30);
    /// <summary>How long a change is tried by itself before a sweep is asked for.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromMinutes(1);
    /// <summary>The rest between two sweeps asked for by the same path.</summary>
    public static readonly TimeSpan FirstRest = TimeSpan.FromMinutes(5), LongestRest = TimeSpan.FromHours(1);
    /// <summary>Waiting changes share the journal's page with new ones and may fill half of it.</summary>
    public const int WaitingLimit = 256;
    const int Remembered = 4096;

    sealed class Entry
    {
        public bool Waiting;
        public int Tries, Sweeps;
        public long Since, NextTry, NextSweep;
    }

    // The metadata lane asks and records; a sweep ends on the discovery lane.
    readonly object gate = new();
    readonly Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
    int waiting;

    long After(TimeSpan delay) => clock.GetTimestamp() + (long)(delay.TotalSeconds * clock.TimestampFrequency);
    static TimeSpan Grow(TimeSpan first, int times, TimeSpan longest)
        => TimeSpan.FromTicks(Math.Min(longest.Ticks, first.Ticks << Math.Min(times, 10)));

    /// <summary>False while an unconfirmed path waits for its next try.</summary>
    public bool Due(string path)
    {
        lock (gate) return !entries.TryGetValue(path, out var entry) || !entry.Waiting || clock.GetTimestamp() >= entry.NextTry;
    }

    public void Confirmed(string path)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(path, out var entry)) return;
            Stop(entry);
            // A path that asked for a sweep a moment ago keeps its rest: confirming it once does
            // not make it quiet.
            if (entry.Sweeps == 0 || clock.GetTimestamp() >= entry.NextSweep) entries.Remove(path);
        }
    }

    /// <summary>Records a failed confirmation. True when it is time to sweep.</summary>
    /// <param name="atOnce">Trying again would not help: there is no other source for what is missing.</param>
    public bool Failed(string path, bool atOnce) { lock (gate) return FailedCore(path, atOnce); }

    bool FailedCore(string path, bool atOnce)
    {
        long now = clock.GetTimestamp();
        if (!entries.TryGetValue(path, out var entry))
        {
            if (entries.Count >= Remembered) Trim(now);
            entries[path] = entry = new Entry();
        }
        if (!entry.Waiting) { entry.Waiting = true; entry.Tries = 0; entry.Since = now; waiting++; }
        entry.NextTry = After(Grow(FirstRetry, entry.Tries++, LongestRetry));
        if (entry.Sweeps > 0 && now < entry.NextSweep) return false;
        if (!atOnce && waiting <= WaitingLimit && clock.GetElapsedTime(entry.Since, now) < Patience) return false;
        entry.NextSweep = After(Grow(FirstRest, entry.Sweeps++, LongestRest));
        return true;
    }

    void Stop(Entry entry) { if (entry.Waiting) { entry.Waiting = false; waiting--; } }

    void Trim(long now)
    {
        foreach (var (path, entry) in entries.ToArray())
            if (!entry.Waiting && now >= entry.NextSweep) entries.Remove(path);
        if (entries.Count < Remembered) return;
        entries.Clear();
        waiting = 0;
    }

    /// <summary>A complete sweep covered everything that was waiting; the rests stay.</summary>
    public void Swept() { lock (gate) foreach (var entry in entries.Values) Stop(entry); }
}
