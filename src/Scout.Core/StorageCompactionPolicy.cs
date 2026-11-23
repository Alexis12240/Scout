namespace Scout.Core;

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
