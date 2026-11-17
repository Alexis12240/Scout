using System.Diagnostics;
using Scout;
using Scout.Core;

static class SearchTimingChecks
{
    public static void Run(Action<bool, string> check)
    {
        long Ms(double ms) => (long)(ms * Stopwatch.Frequency / 1000);
        bool Near(double? value, double expected) => value is { } v && Math.Abs(v - expected) < 0.01;
        long t0 = Ms(TimeSpan.FromDays(10).TotalMilliseconds);

        var timing = new SearchTiming();
        check(ReferenceEquals(timing.Scope, UiStrings.InternalQuery) && timing.FirstMs is null && timing.CompleteMs is null,
            "fresh timing reports the internal-query scope and no marks");

        timing.NoteInput(t0);
        check(Near(timing.SinceInput(t0 + Ms(40)).TotalMilliseconds, 40), "pending keystroke age is measured from the input timestamp");
        timing.Begin(t0 + Ms(120));
        check(Near(timing.DebounceMs, 120) && ReferenceEquals(timing.Scope, UiStrings.FromUIRequestIncluding),
            "typed search consumes its keystroke as debounce and reports the UI-request scope");
        check(timing.SinceInput(t0 + Ms(200)) > TimeSpan.FromDays(1),
            "consumed keystroke no longer counts as recent input");

        timing.LauncherPublished(t0 + Ms(130));
        timing.FirstPublished(t0 + Ms(500));
        check(Near(timing.FirstMs, 130), "launcher rows set the first-result mark and later publications keep the earliest");
        timing.LocalPublished(t0 + Ms(170));
        timing.LocalPublished(t0 + Ms(400));
        check(Near(timing.LocalFirstMs, 170), "first local file mark keeps the earliest file publication, including debounce");
        timing.Completed(t0 + Ms(620));
        check(Near(timing.CompleteMs, 620) && Near(timing.FirstMs, 130), "completion is measured from the keystroke and keeps the first mark");

        timing.Begin(t0 + Ms(5000));
        check(timing.DebounceMs == 0 && ReferenceEquals(timing.Scope, UiStrings.InternalQueryExcludingDebounce)
            && timing.FirstMs is null && timing.LocalFirstMs is null && timing.CompleteMs is null,
            "search without a pending keystroke resets marks and excludes debounce from its scope");
        timing.Completed(t0 + Ms(5030));
        check(Near(timing.CompleteMs, 30) && Near(timing.FirstMs, 30), "search without earlier publications takes completion as its first result");
    }
}
