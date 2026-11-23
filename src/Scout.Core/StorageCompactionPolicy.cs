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
    public static bool CanRun(StorageCompactionConditions c) =>
        !c.Exiting && !c.Paused && !c.ConfigurationChanging && !c.ManualInitialization && c.IndexReady
        && !c.WindowVisible && !c.ForegroundRecentlyActive && !c.IndexingBusy && !c.QueryBusy;
}
