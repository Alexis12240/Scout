using Scout;
using Scout.Core;

static class LauncherSurfaceChecks
{
    public static void Run(Action<bool, string> check)
    {
        var ready = new LauncherSurfaceState(QueryBusy: false, WebVisible: false, Paused: false, IndexReady: true,
            IndexingBusy: false, SemanticBusy: false, MediaProcessing: false, StartupFailed: false, Ntfs: NtfsRuntimeState.Ready);

        var idle = LauncherSurface.Footer(ready);
        check(idle.ShowsCount && ReferenceEquals(idle.Message, UiStrings.FooterCount) && !idle.NtfsPending,
            "ready idle launcher shows the file count and shortcut without NTFS notice");

        check(ReferenceEquals(LauncherSurface.Footer(ready with { QueryBusy = true, WebVisible = true, Paused = true, IndexReady = false }).Message, UiStrings.FooterSearching),
            "a running search outranks web, pause and preparation in the footer");
        check(ReferenceEquals(LauncherSurface.Footer(ready with { WebVisible = true, Paused = true, IndexReady = false }).Message, UiStrings.FooterWeb),
            "visible web panel outranks pause and preparation");
        check(ReferenceEquals(LauncherSurface.Footer(ready with { Paused = true, IndexReady = false }).Message, UiStrings.FooterPaused),
            "pause outranks index preparation");
        var preparing = LauncherSurface.Footer(ready with { IndexReady = false });
        check(ReferenceEquals(preparing.Message, UiStrings.FooterPreparing) && !preparing.ShowsCount,
            "unready index says preparing instead of a count");

        check(LauncherSurface.Footer(ready with { IndexingBusy = true }).ShowsCount,
            "routine indexing keeps the stable count footer; progress belongs in Estado");

        foreach (var state in new[] { NtfsRuntimeState.AuthorizationRequired, NtfsRuntimeState.ComponentMissing, NtfsRuntimeState.Degraded, NtfsRuntimeState.Faulted })
            check(LauncherSurface.Footer(ready with { Ntfs = state }).NtfsPending, $"NTFS {state} is announced in an idle footer");
        foreach (var state in new[] { NtfsRuntimeState.NotChecked, NtfsRuntimeState.Checking, NtfsRuntimeState.NoRoots, NtfsRuntimeState.Compatible, NtfsRuntimeState.Preparing, NtfsRuntimeState.Ready })
            check(!LauncherSurface.Footer(ready with { Ntfs = state }).NtfsPending, $"NTFS {state} is not announced as pending");

        var degraded = ready with { Ntfs = NtfsRuntimeState.Degraded };
        check(!LauncherSurface.Footer(degraded with { IndexReady = false }).NtfsPending
            && !LauncherSurface.Footer(degraded with { IndexingBusy = true }).NtfsPending
            && !LauncherSurface.Footer(degraded with { SemanticBusy = true }).NtfsPending
            && !LauncherSurface.Footer(degraded with { QueryBusy = true }).NtfsPending,
            "NTFS notice waits until the index is ready and no indexing, semantic or query work is running");

        string[] names = ["Presupuesto 2026", "Bloc de notas", "Calculadora", "Configuración"];
        check(NearName.Find("presupesto", names) == "presupuesto" && NearName.Find("calcualdora", names) == "calculadora" && NearName.Find("bloc de ntoas", names) == "bloc de notas",
            "a missing letter or two swapped ones still find the word that was meant");
        check(NearName.Find("configuracion", names) is null && NearName.Find("notas", names) is null,
            "a word that already exists, with or without its accent, is not corrected");
        check(NearName.Find("zanahoria", names) is null && NearName.Find("blo", names) is null && NearName.Find("presupesto zanahoria", names) is null && NearName.Find("", names) is null,
            "nothing is suggested when no word is near enough");

        var none = LauncherSurface.Empty(ready, complete: true);
        check(ReferenceEquals(none.Title, UiStrings.EmptyTitle) && ReferenceEquals(none.Detail, UiStrings.EmptyScopeHint),
            "final empty results on a ready idle index suggest checking the search scope");
        check(ReferenceEquals(LauncherSurface.Empty(ready, complete: false).Title, UiStrings.EmptySearching),
            "empty panel says searching while results are not final");
        check(ReferenceEquals(LauncherSurface.Empty(ready with { IndexingBusy = true }, true).Detail, UiStrings.EmptyPendingHintBrief)
            && ReferenceEquals(LauncherSurface.Empty(ready with { MediaProcessing = true }, true).Detail, UiStrings.EmptyPendingHintBrief),
            "indexing or media processing explains that matches may still be pending");
        var failed = LauncherSurface.Empty(ready with { IndexReady = false, StartupFailed = true }, complete: true);
        check(ReferenceEquals(failed.Title, UiStrings.EmptyIndexUnavailable) && ReferenceEquals(failed.Detail, UiStrings.EmptyIndexHintBrief),
            "failed startup reports the index as unavailable instead of no matches");
        var starting = LauncherSurface.Empty(ready with { IndexReady = false }, complete: true);
        check(ReferenceEquals(starting.Title, UiStrings.EmptyTitle) && ReferenceEquals(starting.Detail, UiStrings.EmptyIndexHintBrief),
            "unready index without failure keeps the plain title and explains the index is not ready");
    }
}
