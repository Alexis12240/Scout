using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>A pass selects every unit from the durable order of all its sources. Sorting
/// every ready stage of the pass per unit cost 300-430 ms on a 7,600-document text
/// backlog (about 45,000 stages) while the GPU waited, close to half of each pass.
/// The dispatcher now serves consecutive units from one ordered window; each served unit
/// must still be exactly the unit the full durable query would choose at that moment,
/// including the text/media lane turn, claims by other domains, timed retries and
/// sources registered mid-pass.</summary>
static class DispatchWindowChecks
{
    internal static void Run(Action<bool, string> check)
    {
        string directory = Path.Combine(Path.GetTempPath(), "Scout-dispatch-window-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var time = new FixtureTime();
            var graph = new DurableWorkGraph(Path.Combine(directory, "graph.sqlite"), time);
            var budget = new WorkBudget(1, 1_000, long.MaxValue, long.MaxValue, long.MaxValue);
            var routes = new Dictionary<string, WorkDispatchRoute>(StringComparer.Ordinal);
            var deferred = new HashSet<string>(StringComparer.Ordinal);
            void Plan(string source, int priority, params string[] stages)
            {
                graph.Bind(source, new(source + ".txt", source, "root", 1, 1), "profile");
                string? previous = null;
                foreach (string stage in stages)
                {
                    string node = previous is null ? graph.Enqueue(source, stage) : graph.Enqueue(source, stage, previous);
                    graph.Schedule(node, new("family/" + stage, priority, new(MemoryBytes: 1)));
                    previous = node;
                }
            }
            var texts = new List<string>();
            for (int i = 0; i < 40; i++)
            {
                string source = $"text-{i:D2}";
                Plan(source, 10, "observe", "embedding");
                texts.Add(source); routes[source] = WorkDispatchRoute.Text;
                // Spread the backlog over several aging buckets.
                time.Advance(700);
            }
            Plan("media-0", 12, "unit"); routes["media-0"] = WorkDispatchRoute.Media;
            // Planned but not registered by this pass: never selected.
            Plan("other-profile", 1000, "observe");

            var dispatcher = new DurableWorkDispatcher(graph);
            dispatcher.RegisterBatch(texts, WorkDispatchRoute.Text);
            dispatcher.Register("media-0", WorkDispatchRoute.Media);

            ScheduledWork? First(Func<ScheduledWork, bool> accept) => graph.DispatchCandidates(budget,
                work => work.Binding is not null && routes.ContainsKey(work.Source) && !deferred.Contains(work.Source) && accept(work), 1).FirstOrDefault();
            WorkDispatch? Expected()
            {
                var work = First(_ => true);
                if (work is null) return null;
                if (graph.InferenceLane() is { Burst: >= 2 } lane && routes[work.Source] == lane.Route)
                {
                    int priority = work.Priority;
                    work = First(candidate => routes[candidate.Source] != lane.Route && candidate.Priority >= priority) ?? work;
                }
                return new(work, routes[work.Source]);
            }

            long scopedBefore = graph.ScopedCandidateQueries;
            int served = 0;
            string? mismatch = null;
            for (int unit = 0; unit < 36 && mismatch is null; unit++)
            {
                var expected = Expected();
                var selected = dispatcher.NextForDispatch(budget);
                if (selected?.Work.Id != expected?.Work.Id || selected?.Route != expected?.Route)
                {
                    mismatch = $"unit {unit}: selected {selected?.Work.Id ?? "none"}, exact order {expected?.Work.Id ?? "none"}";
                    break;
                }
                if (selected is null) break;
                served++;
                var lease = graph.ClaimScheduled(selected.Work.Id, budget)!;
                graph.Complete(lease, "done", () => true);
                if (selected.Work.Stage == "observe") dispatcher.Yield(selected.Work.Source);
                else { dispatcher.Defer(selected.Work.Source); deferred.Add(selected.Work.Source); }
                time.Advance(300);
                if (unit == 8)
                {
                    // Another domain holds the next unit, then retries it in two seconds.
                    var held = Expected()!.Work;
                    var other = graph.ClaimScheduled(held.Id, budget)!;
                    var whileHeld = dispatcher.NextForDispatch(budget);
                    if (whileHeld?.Work.Id == held.Id) mismatch = "a stage claimed by another domain was still offered";
                    graph.Yield(other, "other domain", TimeSpan.FromSeconds(2));
                }
                if (unit == 14)
                {
                    Plan("text-late", 10, "observe");
                    routes["text-late"] = WorkDispatchRoute.Text;
                    dispatcher.Register("text-late", WorkDispatchRoute.Text);
                }
                if (unit == 20) time.Advance(2_000);
            }
            check(mismatch is null && served == 36,
                mismatch ?? $"every unit served from the dispatch window equals the exact durable order ({served} units)");
            long scoped = graph.ScopedCandidateQueries - scopedBefore;
            check(scoped <= 8,
                $"36 consecutive units cost {scoped} ordered queries over the whole pass instead of one or two per unit");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
    }
}
