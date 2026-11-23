namespace Scout.Core;

/// <summary>One database in a background compaction pass: rows pruned, bytes returned to the
/// disk, bytes still free inside the file, and whether a busy writer cut the pass short.</summary>
public sealed record StorageCompactionDatabase(string Name, int PrunedRows, long ReclaimedBytes, long FreeBytesAfter, bool Yielded)
{
    public static StorageCompactionDatabase From(string path, DatabaseCompactionResult result)
        => new(Path.GetFileName(path), result.PrunedRows, result.ReclaimedBytes, result.FreeBytesAfter, result.VacuumYielded);
}

/// <summary>The last background compaction pass, kept so diagnostics can show whether the
/// pass ran, what it returned and what is left.</summary>
public sealed record StorageCompactionPass(DateTimeOffset At, IReadOnlyList<StorageCompactionDatabase> Databases)
{
    public long ReclaimedBytes => Databases.Sum(d => d.ReclaimedBytes);
    public long FreeBytesAfter => Databases.Sum(d => d.FreeBytesAfter);
}

/// <summary>State the background storage compaction pass is admitted against.</summary>
public sealed record StorageCompactionConditions(bool Exiting, bool Paused, bool ConfigurationChanging, bool ManualInitialization,
    bool IndexReady, bool WindowVisible, bool ForegroundRecentlyActive, bool IndexingBusy, bool QueryBusy);

/// <summary>
/// When the background storage compaction pass may run. It yields to the user (visible
/// window, recent input, queries), to pausing and to catalog reconfiguration or a full
/// indexing run. It does not wait for semantic work: while a profile is being built that work
/// runs almost continuously, which kept compaction from ever running, and the pass is made of
/// short steps (bounded row pruning, 2 MB incremental_vacuum steps, PASSIVE checkpoints) that
/// release the writer between them.
/// </summary>
public static class StorageCompactionPolicy
{
    /// <summary>Pause after a pass that left nothing worth returning soon.</summary>
    public static readonly TimeSpan RestInterval = TimeSpan.FromHours(6);
    /// <summary>Pause between passes while a database still has a backlog of free pages.</summary>
    public static readonly TimeSpan ContinueInterval = TimeSpan.FromMinutes(2);
    /// <summary>Free space below which a database waits for the rest interval.</summary>
    public const long ContinueFreeBytes = 16L * 1024 * 1024;

    /// <summary>
    /// When the next pass may run. Each pass returns a bounded amount per database (64 MB in
    /// 2 MB steps); waiting 6 h after every pass left 533 MB of retired plans inside the work
    /// graph for days. A pass continues soon while some database returned pages and still has
    /// at least <see cref="ContinueFreeBytes"/> free, or a busy writer cut it short; a database
    /// that cannot return pages (no incremental auto-vacuum) does not keep it awake.
    /// </summary>
    public static TimeSpan NextDelay(StorageCompactionPass? pass) =>
        pass is not null && pass.Databases.Any(d => d.Yielded || d.ReclaimedBytes > 0 && d.FreeBytesAfter >= ContinueFreeBytes)
            ? ContinueInterval
            : RestInterval;

    public static bool CanRun(StorageCompactionConditions c) =>
        !c.Exiting && !c.Paused && !c.ConfigurationChanging && !c.ManualInitialization && c.IndexReady
        && !c.WindowVisible && !c.ForegroundRecentlyActive && !c.IndexingBusy && !c.QueryBusy;
}
