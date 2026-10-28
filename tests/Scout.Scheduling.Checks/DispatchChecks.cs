using Microsoft.Data.Sqlite;
using Scout.Core;

static class DispatchChecks
{
    internal static void Run(Action<bool, string> check)
    {
        string directory = Path.Combine(Path.GetTempPath(), "Scout-dispatch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var time = new DispatchTime();
        var budget = new WorkBudget(1, 100, 100, 100, 100);
        try
        {
            string path = Path.Combine(directory, "graph.sqlite");
            var graph = new DurableWorkGraph(path, time);
            string Add(string source, string family, int priority = 10, long memory = 1)
            {
                graph.Bind(source, new(source + ".txt", source, "root", 1, 1), "profile");
                string node = graph.Enqueue(source, "unit");
                graph.Schedule(node, new(family, priority, new(MemoryBytes: memory)));
                return node;
            }
            string text = Add("a-text", "text/embedding");
            string media = Add("z-media", "media.unit");
            // More unrelated high-priority nodes than the old default page limit
            // must not hide the first supported candidate.
            for (int i = 0; i < 110; i++) Add("unavailable-" + i, "old-profile", 1000);
            var dispatcher = new DurableWorkDispatcher(graph);
            dispatcher.Register("z-media", WorkDispatchRoute.Media);
            dispatcher.Register("a-text", WorkDispatchRoute.Text);
            check(dispatcher.RegisteredCount == 2 && dispatcher.ActiveCount == 2,
                "dispatch registration tracks available source count independently of ready admission");
            var first = dispatcher.Next(budget)!;
            check(first.Work.Id == text && first.Route == WorkDispatchRoute.Text,
                "dispatch registration order cannot override durable scheduling or let unsupported nodes starve available routes");
            var owner = graph.ClaimScheduled(first.Work.Id, budget)!;
            check(owner is not null && dispatcher.Next(budget) is null,
                "selection adds no extra reservation and respects a one-slot executing stage");
            graph.Checkpoint(owner!, 7);
            dispatcher.Yield(first.Work.Source);
            graph.Checkpoint(owner!, 8);
            check(dispatcher.Next(budget) is null,
                "rotation during a live claim neither releases its reservation nor replaces its owner");
            graph.Yield(owner!, "bounded text checkpoint", TimeSpan.Zero);
            dispatcher.Yield(first.Work.Source);
            check(dispatcher.Next(budget)?.Work.Id == media,
                "bounded text yields to equally ranked media even when the clock has not advanced");

            var reopened = new DurableWorkGraph(path, time);
            var recovered = new DurableWorkDispatcher(reopened);
            recovered.Register("a-text", WorkDispatchRoute.Text);
            recovered.Register("z-media", WorkDispatchRoute.Media);
            check(recovered.Next(budget)?.Work.Id == media,
                "source fairness and unfinished work survive dispatcher and graph recreation");
            using (var db = new SqliteConnection("Data Source=" + path))
            {
                db.Open(); using var command = db.CreateCommand();
                command.CommandText = "SELECT checkpoint FROM work_node WHERE id=$id";
                command.Parameters.AddWithValue("$id", text);
                check(Convert.ToInt32(command.ExecuteScalar()) == 8,
                    "dispatch rotation preserves the durable checkpoint");
            }
            var selectedByFirst = dispatcher.Next(budget)!;
            var selectedBySecond = recovered.Next(budget)!;
            var firstClaim = graph.ClaimScheduled(selectedByFirst.Work.Id, budget);
            var secondClaim = reopened.ClaimScheduled(selectedBySecond.Work.Id, budget);
            check(selectedByFirst.Work.Id == selectedBySecond.Work.Id && firstClaim is not null && secondClaim is null,
                "two advisory selectors still produce exactly one fenced stage owner");
            graph.Yield(firstClaim!, "decoder retry", TimeSpan.FromSeconds(5));
            dispatcher.Yield("z-media");
            dispatcher.Defer("a-text");
            dispatcher.Defer("not-registered");
            check(dispatcher.RegisteredCount == 2 && dispatcher.ActiveCount == 1,
                "deferred source count ignores unknown sources and retains blocked active work");
            check(dispatcher.Next(budget) is null,
                "rotation does not remove retry backoff and defer skips only the current pass");
            check(recovered.Next(budget)?.Work.Id == text,
                "a new dispatcher can resume a source deferred by the previous pass");
            time.Advance(TimeSpan.FromSeconds(5));
            check(dispatcher.Next(budget)?.Work.Id == media,
                "retry becomes dispatchable at its durable deadline");

            var mediaOwner = reopened.ClaimScheduled(media, budget)!;
            bool stale = false;
            try { reopened.Complete(mediaOwner, "obsolete", () => false); }
            catch (SemanticSourceChangedException) { stale = true; }
            check(stale && dispatcher.Next(budget) is null,
                "source invalidation during routed execution prevents stale publication and reselection");

            string expensive = Add("expensive", "media.unit", 100, 101);
            recovered.Register("expensive", WorkDispatchRoute.Media);
            check(recovered.Next(budget)?.Work.Id == text,
                "global routing skips an over-budget high-priority unit without blocking affordable work");
            graph.Schedule(expensive, new("media.unit", 100, new(MemoryBytes: 1)));
            check(recovered.Next(budget)?.Work.Id == expensive,
                "higher durable priority wins across text and media when its cost fits");
            recovered.Defer("expensive");
            var textOwner = graph.ClaimScheduled(text, budget)!;
            graph.Complete(textOwner, "text committed", () => true);
            check(recovered.Next(budget) is null,
                "completed text and obsolete media cannot be rerouted as unfinished work");

            bool cancelled = false;
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            try { recovered.Next(budget, cancellation.Token); }
            catch (OperationCanceledException) { cancelled = true; }
            check(cancelled && graph.ClaimScheduled(expensive, budget) is not null,
                "cancelled routing creates no lease or resource reservation");

            string lanePath = Path.Combine(directory, "lanes.sqlite");
            var laneGraph = new DurableWorkGraph(lanePath, time);
            var laneDispatcher = new DurableWorkDispatcher(laneGraph);
            string AddLane(string source, WorkDispatchRoute route)
            {
                laneGraph.Bind(source, new(source + ".txt", source, "root", 1, 1), "profile");
                string node = laneGraph.Enqueue(source, "unit");
                laneGraph.Schedule(node, new(route.ToString(), 10, new(MemoryBytes: 1)));
                laneDispatcher.Register(source, route);
                return node;
            }
            for (int i = 0; i < 4; i++) AddLane("text-" + i, WorkDispatchRoute.Text);
            time.Advance(TimeSpan.FromMinutes(10));
            string lateMedia = AddLane("media", WorkDispatchRoute.Media);
            var firstText = laneDispatcher.Next(budget)!;
            laneGraph.Complete(laneGraph.ClaimScheduled(firstText.Work.Id, budget)!, "text", () => true);
            laneDispatcher.Defer(firstText.Work.Source);
            laneDispatcher.Defer(firstText.Work.Source);
            var secondText = laneDispatcher.Next(budget)!;
            check(secondText.Route == WorkDispatchRoute.Text,
                "repeated defer is idempotent and does not consume multiple route turns");
            laneGraph.Complete(laneGraph.ClaimScheduled(secondText.Work.Id, budget)!, "text", () => true);
            laneDispatcher.Defer(secondText.Work.Source);
            var laneReopened = new DurableWorkGraph(lanePath, time);
            var resumedLane = new DurableWorkDispatcher(laneReopened);
            for (int i = 0; i < 4; i++) resumedLane.Register("text-" + i, WorkDispatchRoute.Text);
            resumedLane.Register("media", WorkDispatchRoute.Media);
            check(resumedLane.Next(budget)?.Work.Id == lateMedia,
                "two completed text units yield to comparable media across restart despite text's older queue age");
            laneReopened.Schedule(lateMedia, new("Media", 9, new(MemoryBytes: 1)));
            check(resumedLane.Next(budget)?.Route == WorkDispatchRoute.Text,
                "route fairness never promotes an alternative below the selected work's explicit priority");
            laneReopened.Schedule(lateMedia, new("Media", 10, new(MemoryBytes: 101)));
            check(resumedLane.Next(budget)?.Route == WorkDispatchRoute.Text,
                "route fairness keeps affordable work moving when the other route exceeds budget");
            laneReopened.Schedule(lateMedia, new("Media", 10, new(MemoryBytes: 1)));
            var mediaTurn = resumedLane.Next(budget)!;
            laneReopened.Complete(laneReopened.ClaimScheduled(mediaTurn.Work.Id, budget)!, "media", () => true);
            resumedLane.Defer(mediaTurn.Work.Source);
            check(resumedLane.Next(budget)?.Route == WorkDispatchRoute.Text,
                "completing the alternate route resets its burst without holding a scheduler reservation");

            string deferredPath = Path.Combine(directory, "deferred.sqlite");
            var deferredGraph = new DurableWorkGraph(deferredPath, time);
            var firstPass = new DurableWorkDispatcher(deferredGraph);
            foreach (string source in new[] { "first", "second" })
            {
                deferredGraph.Bind(source, new(source + ".txt", source, "root", 1, 1), "profile");
                deferredGraph.Schedule(deferredGraph.Enqueue(source, "unit"), new("text/embedding", 10));
                firstPass.Register(source, WorkDispatchRoute.Text);
            }
            var deferredUnit = firstPass.Next(budget)!;
            firstPass.Defer(deferredUnit.Work.Source);
            var nextPass = new DurableWorkDispatcher(new DurableWorkGraph(deferredPath, time));
            nextPass.Register("first", WorkDispatchRoute.Text);
            nextPass.Register("second", WorkDispatchRoute.Text);
            check(nextPass.Next(budget)?.Work.Source != deferredUnit.Work.Source,
                "deferred sources rotate durably so a new bounded pass reaches other equally ranked work");
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(directory, true); }
    }

    sealed class DispatchTime : TimeProvider
    {
        DateTimeOffset now = DateTimeOffset.FromUnixTimeMilliseconds(100000000);
        public override DateTimeOffset GetUtcNow() => now;
        internal void Advance(TimeSpan elapsed) => now += elapsed;
    }
}
