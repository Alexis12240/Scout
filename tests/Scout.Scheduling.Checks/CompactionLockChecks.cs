using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>The periodic graph upkeep searched 142,594 completed stages for prunable ones
/// inside its write transaction: 8.6 s for the terminal-node query plus orphan scans,
/// repeated when a pass found fewer nodes than its quota. Every graph write of the
/// running text pass (cost samples, yields, completions) and the cross-domain turn
/// waited behind it and failed after the 10 s busy timeout with "database is locked",
/// which stopped automatic indexing. Upkeep may search for as long as it needs; the
/// writer lock may only be held for the short, re-validated deletions.</summary>
static class CompactionLockChecks
{
    internal static void Run(Action<bool, string> check)
    {
        string directory = Path.Combine(Path.GetTempPath(), "Scout-compaction-lock-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "work-graph.sqlite");
            var time = new LockTime();
            var graph = new DurableWorkGraph(path, time);
            long old = time.GetUtcNow().ToUnixTimeMilliseconds() - (long)TimeSpan.FromDays(30).TotalMilliseconds;
            string[] stages = ["observe", "extract", "fts", "embedding", "verify", "publish"];
            using (var db = new SqliteConnection("Data Source=" + path + ";Pooling=False"))
            {
                db.Open();
                using var tx = db.BeginTransaction();
                using var node = db.CreateCommand(); node.Transaction = tx;
                node.CommandText = """
                    INSERT INTO work_node(id,source,stage,state) VALUES($id,$source,$stage,'completed');
                    INSERT INTO work_schedule(node,family,queued_at) VALUES($id,$stage,$old);
                    INSERT INTO work_outbox(node,receipt,confirmed) VALUES($id,'done',$old);
                    """;
                var id = node.Parameters.Add("$id", SqliteType.Text);
                var source = node.Parameters.Add("$source", SqliteType.Text);
                var stage = node.Parameters.Add("$stage", SqliteType.Text);
                node.Parameters.AddWithValue("$old", old);
                using var edge = db.CreateCommand(); edge.Transaction = tx;
                edge.CommandText = "INSERT INTO work_edge(node,dependency) VALUES($node,$dependency)";
                var child = edge.Parameters.Add("$node", SqliteType.Text);
                var parent = edge.Parameters.Add("$dependency", SqliteType.Text);
                // Completed documents, plus pending ones whose completed stages must stay.
                for (int s = 0; s < 20_000; s++)
                {
                    string name = $"src-{s:D5}";
                    for (int i = 0; i < stages.Length; i++)
                    {
                        id.Value = name + "/" + stages[i]; source.Value = name; stage.Value = stages[i];
                        node.ExecuteNonQuery();
                        if (i > 0) { child.Value = name + "/" + stages[i]; parent.Value = name + "/" + stages[i - 1]; edge.ExecuteNonQuery(); }
                    }
                }
                tx.Commit();
            }

            // The probe writer measures how long each write transaction waits to begin.
            using var probe = new SqliteConnection("Data Source=" + path + ";Default Timeout=30;Pooling=False");
            probe.Open();
            using var begin = probe.CreateCommand();
            long longestBlocked = 0;
            var compaction = Task.Run(() => graph.CompactTerminalWork(minAge: TimeSpan.FromDays(7), maxNodes: 256,
                walCheckpointThresholdBytes: long.MaxValue, truncateWal: false));
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            while (!compaction.IsCompleted)
            {
                var wait = System.Diagnostics.Stopwatch.StartNew();
                begin.CommandText = "BEGIN IMMEDIATE"; begin.ExecuteNonQuery();
                longestBlocked = Math.Max(longestBlocked, wait.ElapsedMilliseconds);
                begin.CommandText = "ROLLBACK"; begin.ExecuteNonQuery();
                Thread.Sleep(5);
            }
            var result = compaction.GetAwaiter().GetResult();
            check(result.DeletedNodes > 0 && longestBlocked < 250,
                $"graph upkeep holds the writer lock only for its deletions (longest wait {longestBlocked} ms of a {elapsed.ElapsedMilliseconds} ms pass, {result.DeletedNodes} nodes pruned)");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
    }

    sealed class LockTime : TimeProvider
    {
        readonly DateTimeOffset now = DateTimeOffset.FromUnixTimeMilliseconds(200_000_000_000);
        public override DateTimeOffset GetUtcNow() => now;
    }
}
