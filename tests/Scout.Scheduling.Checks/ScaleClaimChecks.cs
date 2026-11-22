using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>A real index plans hundreds of thousands of ready nodes. Claiming a named
/// node or one source's next node must seek it, not evaluate and sort the whole graph.</summary>
static class ScaleClaimChecks
{
    const int Ready = 200_000;

    internal static void Run(Action<bool, string> check)
    {
        string directory = Path.Combine(Path.GetTempPath(), "Scout-scale-claim-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "graph.sqlite");
            var graph = new DurableWorkGraph(path);
            string first = graph.Enqueue("source-first", "extract");
            graph.Schedule(first, new("extract", 10, new(1, 1, 0, 1, 1)));
            using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
            {
                db.Open();
                using var tx = db.BeginTransaction();
                using var node = db.CreateCommand(); node.Transaction = tx;
                node.CommandText = "INSERT INTO work_node(id,source,stage) VALUES($id,$source,'extract')";
                var id = node.Parameters.Add("$id", SqliteType.Text); var source = node.Parameters.Add("$source", SqliteType.Text);
                using var schedule = db.CreateCommand(); schedule.Transaction = tx;
                schedule.CommandText = "INSERT INTO work_schedule(node,family,priority,queued_at,estimated_ms,memory_bytes,read_bytes,write_bytes) VALUES($id,'extract',$p,0,1,1,1,1)";
                var sid = schedule.Parameters.Add("$id", SqliteType.Text); var priority = schedule.Parameters.Add("$p", SqliteType.Integer);
                // Every bulk source is bound, like the plans a previous profile leaves behind.
                using var bind = db.CreateCommand(); bind.Transaction = tx;
                bind.CommandText = "INSERT INTO work_source(source,path,title,root,stamp,bytes,epoch,profile) VALUES($source,$path,'t','r',1,1,0,'old-profile')";
                var bsource = bind.Parameters.Add("$source", SqliteType.Text); var bpath = bind.Parameters.Add("$path", SqliteType.Text);
                for (int i = 0; i < Ready; i++)
                {
                    id.Value = sid.Value = $"bulk/{i:D7}/extract"; source.Value = $"bulk/{i:D7}"; priority.Value = i % 50;
                    node.ExecuteNonQuery(); schedule.ExecuteNonQuery();
                    bsource.Value = source.Value; bpath.Value = Path.Combine(directory, "bulk", i.ToString("D7") + ".txt"); bind.ExecuteNonQuery();
                }
                tx.Commit();
            }

            var budget = new WorkBudget(64, 1_000_000, long.MaxValue, long.MaxValue, long.MaxValue);
            var watch = Stopwatch.StartNew();
            int found = 0;
            for (int i = 0; i < 50; i++)
                found += graph.SourceCandidates(budget, $"bulk/{i * 3000:D7}", 1).Count;
            double sourceMs = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            int claimed = 0;
            for (int i = 0; i < 50; i++)
                if (graph.ClaimScheduled($"bulk/{i * 3000 + 1:D7}/extract", budget) is { } lease) { claimed++; graph.Complete(lease, "done", () => true); }
            double claimMs = watch.Elapsed.TotalMilliseconds;
            check(found == 50 && claimed == 50 && sourceMs < 2000 && claimMs < 4000,
                $"with {Ready:N0} ready nodes, 50 source lookups ({sourceMs:F0} ms) and 50 named claims ({claimMs:F0} ms) seek their node instead of sorting the graph");
            // A pass registers only its own sources: dispatch must not evaluate the rest.
            var dispatcher = new DurableWorkDispatcher(graph);
            var registered = Enumerable.Range(0, 20).Select(i => $"bulk/{150_000 + i * 997:D7}").ToArray();
            dispatcher.RegisterBatch(registered, WorkDispatchRoute.Text);
            var expected = graph.DispatchCandidates(budget, work => registered.Contains(work.Source), 1).Single();
            watch.Restart();
            WorkDispatch? next = null;
            for (int i = 0; i < 20; i++) next = dispatcher.NextForDispatch(budget);
            double dispatchMs = watch.Elapsed.TotalMilliseconds;
            check(next?.Work.Id == expected.Id && dispatchMs < 2000,
                $"a dispatcher pass picks the same next unit as the global order ({dispatchMs:F0} ms for 20 selections) without sorting stale sources");
            foreach (var source in registered) dispatcher.Defer(source);
            check(dispatcher.NextForDispatch(budget) is null, "a pass with every source deferred selects nothing");
            check(graph.SourceCandidates(budget, "source-first", 5).Select(w => w.Id).SequenceEqual([first])
                && graph.DispatchCandidates(budget, work => work.Source == "source-first", 5).Select(w => w.Id).SequenceEqual([first]),
                "source candidates equal the globally ordered candidates filtered to that source");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
    }
}
