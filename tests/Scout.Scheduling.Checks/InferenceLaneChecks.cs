using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>Text and media share the inference lane: after two units of one route the
/// other route gets a turn even when its work is younger. The catalog, metadata and
/// extraction turns released through the cross-domain dispatcher every few hundred
/// milliseconds must not reset that history, or old media plans starve a new text
/// profile forever (observed: 15,917 v2 text units ready, 2 completed, against
/// 97,607 older media units).</summary>
static class InferenceLaneChecks
{
    internal static async Task Run(Action<bool, string> check)
    {
        string directory = Path.Combine(Path.GetTempPath(), "Scout-inference-lane-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var time = new FixtureTime();
            var graph = new DurableWorkGraph(Path.Combine(directory, "graph.sqlite"), time);
            var dispatcher = new DurableWorkDispatcher(graph);
            var budget = new WorkBudget(4, 1_000, long.MaxValue, long.MaxValue, long.MaxValue);
            void Add(string source, WorkDispatchRoute route)
            {
                graph.Bind(source, new(source + ".txt", source, "root", 1, 1), "profile");
                graph.Schedule(graph.Enqueue(source, "unit"), new(route.ToString(), 10, new(MemoryBytes: 1)));
                dispatcher.Register(source, route);
            }
            // Old media plans, then a new text profile planned much later.
            for (int i = 0; i < 4; i++) Add("media-" + i, WorkDispatchRoute.Media);
            time.Advance((long)TimeSpan.FromDays(9).TotalMilliseconds);
            Add("text-new", WorkDispatchRoute.Text);

            for (int i = 0; i < 2; i++)
            {
                var media = dispatcher.NextForDispatch(budget)!;
                check(media.Route == WorkDispatchRoute.Media, $"older media unit {i + 1} is selected first by age");
                graph.Complete(graph.ClaimScheduled(media.Work.Id, budget)!, "media", () => true);
                dispatcher.Defer(media.Work.Source);
                // Catalog and metadata turns end through the cross-domain dispatcher in between.
                await ReleaseTurns(graph, WorkDispatchRoute.Catalog, WorkDispatchRoute.Metadata);
            }
            check(dispatcher.NextForDispatch(budget)?.Route == WorkDispatchRoute.Text,
                "after two media units a younger text unit gets its turn although catalog and metadata turns were released in between");
            using var db = new SqliteConnection("Data Source=" + graph.DatabasePath + ";Pooling=False"); db.Open();
            using var lane = db.CreateCommand(); lane.CommandText = "SELECT route FROM work_dispatch_lane WHERE id=1";
            check((WorkDispatchRoute)Convert.ToInt32(lane.ExecuteScalar()) is WorkDispatchRoute.Maintenance or WorkDispatchRoute.Metadata,
                "the cross-domain lane still observes every released route for its own fairness");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
    }

    // A release is persisted before the next turn is granted, so entering one more
    // turn after the last release proves every earlier release reached the graph.
    static async Task ReleaseTurns(DurableWorkGraph graph, params WorkDispatchRoute[] routes)
    {
        await using var cross = new CrossDomainDispatcher(graph, () => new(1, long.MaxValue, long.MaxValue, long.MaxValue, long.MaxValue));
        foreach (var route in routes.Append(WorkDispatchRoute.Maintenance))
            (await cross.EnterAsync(new(new(route + "/fixture", "turn-" + route, "fixture", "fixture", 10, 0, new()), route))).Dispose();
        await cross.EnterAsync(new(new("flush/fixture", "turn-flush", "fixture", "fixture", 10, 0, new()), WorkDispatchRoute.Metadata)).ContinueWith(t => t.Result.Dispose());
    }
}
