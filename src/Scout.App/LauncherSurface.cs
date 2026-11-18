using Scout.Core;

namespace Scout;

/// <summary>What the launcher's footer and empty state need to know, captured by
/// the window from its own fields. Plain values only: no controls, no WPF.</summary>
internal readonly record struct LauncherSurfaceState(
    bool QueryBusy,
    bool WebVisible,
    bool Paused,
    bool IndexReady,
    bool IndexingBusy,
    bool SemanticBusy,
    bool MediaProcessing,
    bool StartupFailed,
    NtfsRuntimeState Ntfs);

/// <summary>Footer text choice. <see cref="Message"/> is <see cref="UiStrings.FooterCount"/>
/// when the footer shows the file count and shortcut; the window formats that one
/// with its count and either the shortcut or <see cref="UiStrings.FooterShortcutBusy"/>.</summary>
internal readonly record struct LauncherFooter(UiString Message, bool NtfsPending)
{
    public bool ShowsCount => ReferenceEquals(Message, UiStrings.FooterCount);
}

internal readonly record struct LauncherEmptyState(UiString Title, UiString Detail);

/// <summary>
/// Rules for the launcher's footer status and its "no local matches" panel.
/// Pure functions of <see cref="LauncherSurfaceState"/>; the window owns the
/// controls and only applies the result. Routine background work (indexing,
/// semantics) stays out of the footer and belongs in the Estado page, so the
/// search surface stays stable while Scout works.
/// </summary>
internal static class LauncherSurface
{
    public static LauncherFooter Footer(in LauncherSurfaceState state)
    {
        var message = state.QueryBusy ? UiStrings.FooterSearching
            : state.WebVisible ? UiStrings.FooterWeb
            : state.Paused ? UiStrings.FooterPaused
            : !state.IndexReady ? UiStrings.FooterPreparing
            : UiStrings.FooterCount;
        bool ntfsPending = state.IndexReady && !state.IndexingBusy && !state.SemanticBusy && !state.QueryBusy
            && NtfsNeedsAttention(state.Ntfs);
        return new(message, ntfsPending);
    }

    /// <summary>Only states the user can act on from Estado; transient checking or
    /// preparation is not announced in the footer.</summary>
    public static bool NtfsNeedsAttention(NtfsRuntimeState state)
        => state is NtfsRuntimeState.AuthorizationRequired or NtfsRuntimeState.ComponentMissing
            or NtfsRuntimeState.Degraded or NtfsRuntimeState.Faulted;

    /// <param name="complete">The visible results are the final ones for the query.</param>
    public static LauncherEmptyState Empty(in LauncherSurfaceState state, bool complete)
    {
        var title = !state.IndexReady && state.StartupFailed ? UiStrings.EmptyIndexUnavailable
            : complete ? UiStrings.EmptyTitle
            : UiStrings.EmptySearching;
        var detail = !state.IndexReady ? UiStrings.EmptyIndexHintBrief
            : state.IndexingBusy || state.MediaProcessing ? UiStrings.EmptyPendingHintBrief
            : UiStrings.EmptyScopeHint;
        return new(title, detail);
    }
}
