using Microsoft.Data.Sqlite;
using Scout.Core;

static class CompactionChecks
{
    internal static void Run(Action<bool, string> check)
    {
        string directory = Path.Combine(Path.GetTempPath(), "Scout-workgraph-compact-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var time = new CompactionTime();
        try
        {
            string path = Path.Combine(directory, "work-graph.sqlite");
            var graph = new DurableWorkGraph(path, time);
            var budget = new WorkBudget(10, 100000, 100000, 100000, 100000);

            long Count(string sql, params (string Name, object Value)[] args)
            {
                using var db = new SqliteConnection("Data Source=" + path);
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = sql;
                foreach (var (name, value) in args)
                {
                    cmd.Parameters.AddWithValue(name, value);
                }
                return Convert.ToInt64(cmd.ExecuteScalar());
            }

            // 1. Old completed chain -> eligible for full bottom-up pruning.
            var oldDoc = new IndexedDocument("old.txt", "old", directory, 1, 100);
            graph.Bind("old-src", oldDoc, "profile");
            string o1 = graph.Enqueue("old-src", "observe");
            string o2 = graph.Enqueue("old-src", "media", o1);
            string o3 = graph.Enqueue("old-src", "publish", o2);
            foreach (string id in new[] { o1, o2, o3 })
            {
                graph.Complete(graph.ClaimScheduled(id, budget)!, "ok-" + id, () => true);
            }

            // 2. Old terminal node with confirmed=0 in work_outbox -> MUST be preserved.
            graph.Bind("unconfirmed-src", oldDoc with { Path = "unconfirmed.txt" }, "profile");
            string unconfirmedNode = graph.Enqueue("unconfirmed-src", "publish");
            graph.Complete(graph.ClaimScheduled(unconfirmedNode, budget)!, "pending-receipt", () => true);
            using (var db = new SqliteConnection("Data Source=" + path))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = "UPDATE work_outbox SET confirmed=0 WHERE node=$id";
                cmd.Parameters.AddWithValue("$id", unconfirmedNode);
                cmd.ExecuteNonQuery();
            }

            // 3. Old completed prerequisite with a still-ready child -> MUST preserve both.
            graph.Bind("partial-src", oldDoc with { Path = "partial.txt" }, "profile");
            string pObs = graph.Enqueue("partial-src", "observe");
            string pMed = graph.Enqueue("partial-src", "media", pObs);
            graph.Complete(graph.ClaimScheduled(pObs, budget)!, "obs", () => true);

            // 4. Bulk old completed nodes to exercise bounded pruning + WAL shrink.
            for (int i = 0; i < 40; i++)
            {
                string src = $"bulk-{i:D2}";
                graph.Bind(src, oldDoc with { Path = $"bulk-{i:D2}.txt", Title = new string('x', 512) }, "profile");
                string n = graph.Enqueue(src, "publish");
                graph.Complete(graph.ClaimScheduled(n, budget)!, new string('r', 512), () => true);
            }

            // Advance 10 days so all above are older than 7-day retention.
            time.Advance(TimeSpan.FromDays(10));

            // 5. Recent completed, running, retry, blocked, failed nodes -> MUST be preserved.
            graph.Bind("recent-src", oldDoc with { Path = "recent.txt" }, "profile");
            string recentNode = graph.Enqueue("recent-src", "publish");
            graph.Complete(graph.ClaimScheduled(recentNode, budget)!, "recent-ok", () => true);

            string runningNode = graph.Enqueue("live-src", "running");
            var runningLease = graph.ClaimScheduled(runningNode, budget)!;

            string retryNode = graph.Enqueue("retry-src", "retry");
            var retryLease = graph.ClaimScheduled(retryNode, budget)!;
            graph.Yield(retryLease, "transient", TimeSpan.FromMinutes(1));

            using (var db = new SqliteConnection("Data Source=" + path))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO work_node(id,source,stage,state) VALUES('blocked-src/step','blocked-src','step','blocked');
                    INSERT INTO work_node(id,source,stage,state) VALUES('failed-src/step','failed-src','step','failed');
                    INSERT INTO work_edge(node,dependency) VALUES('orphan-src/ghost','orphan-src/missing');
                    INSERT INTO work_source(source,path) VALUES('orphan-src','orphan.txt');
                    """;
                cmd.ExecuteNonQuery();
            }

            long nodesBefore = Count("SELECT count(*) FROM work_node");
            var firstPass = graph.CompactTerminalWork(
                minAge: TimeSpan.FromDays(7),
                maxNodes: 20,
                walCheckpointThresholdBytes: 0);
            check(firstPass.DeletedNodes == 20 && Count("SELECT count(*) FROM work_node") == nodesBefore - 20,
                "DurableWorkGraph.CompactTerminalWork respects bounded maxNodes limit");

            var secondPass = graph.CompactTerminalWork(
                minAge: TimeSpan.FromDays(7),
                maxNodes: 512,
                walCheckpointThresholdBytes: 0);
            check(secondPass.DeletedNodes > 0
                && Count("SELECT count(*) FROM work_node WHERE source='old-src'") == 0
                && Count("SELECT count(*) FROM work_source WHERE source='old-src'") == 0
                && Count("SELECT count(*) FROM work_source WHERE source='orphan-src'") == 0
                && Count("SELECT count(*) FROM work_edge WHERE node='orphan-src/ghost'") == 0,
                "DurableWorkGraph.CompactTerminalWork prunes old terminal chains, orphan edges, and unreferenced sources");

            check(Count("SELECT count(*) FROM work_node WHERE id=$u", ("$u", unconfirmedNode)) == 1
                && Count("SELECT count(*) FROM work_outbox WHERE node=$u AND confirmed=0", ("$u", unconfirmedNode)) == 1,
                "DurableWorkGraph.CompactTerminalWork preserves terminal nodes with unconfirmed (confirmed=0) outbox receipts");

            check(Count("SELECT count(*) FROM work_node WHERE id IN ($obs,$med)", ("$obs", pObs), ("$med", pMed)) == 2
                && graph.Completed(pObs),
                "DurableWorkGraph.CompactTerminalWork preserves completed dependencies of pending nodes");

            check(Count("SELECT count(*) FROM work_node WHERE id IN ($rec,$run,$ret,'blocked-src/step','failed-src/step')",
                    ("$rec", recentNode), ("$run", runningNode), ("$ret", retryNode)) == 5,
                "DurableWorkGraph.CompactTerminalWork preserves recent completed, running, retry, blocked, and failed nodes");

            // Running lease remains valid after compaction.
            graph.Complete(runningLease, "live-finished", () => true);
            check(graph.Completed(runningNode),
                "active lease completes cleanly after DurableWorkGraph compaction");

            // Concurrent reader snapshot must not fail or corrupt during WAL checkpoint.
            using (var reader = new SqliteConnection("Data Source=" + path + ";Mode=ReadOnly"))
            {
                reader.Open();
                using var readTx = reader.BeginTransaction(deferred: true);
                using var readCmd = reader.CreateCommand();
                readCmd.Transaction = readTx;
                readCmd.CommandText = "SELECT count(*) FROM work_node";
                long snapshotCount = Convert.ToInt64(readCmd.ExecuteScalar());

                var underReader = graph.CompactTerminalWork(minAge: TimeSpan.FromDays(7), maxNodes: 64, walCheckpointThresholdBytes: 0);
                long afterSnapshotCount = Convert.ToInt64(readCmd.ExecuteScalar());
                check(snapshotCount == afterSnapshotCount && underReader.WalBytesAfter >= 0,
                    "DurableWorkGraph WAL checkpoint does not fail or corrupt under concurrent readers");

                // The periodic background pass must not hold the writer lock waiting for this
                // reader: that stalled every other writer and surfaced as "database is locked".
                string busyTarget = graph.Enqueue("passive-src", "unit");
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var passive = graph.CompactTerminalWork(minAge: TimeSpan.FromDays(7), maxNodes: 64, walCheckpointThresholdBytes: 0, truncateWal: false);
                watch.Stop();
                var writer = new DurableWorkGraph(path, time);
                var writeWatch = System.Diagnostics.Stopwatch.StartNew();
                writer.Complete(writer.ClaimScheduled(busyTarget, budget)!, "passive-done", () => true);
                writeWatch.Stop();
                check(watch.ElapsedMilliseconds < 2000 && !passive.WalTruncated && writeWatch.ElapsedMilliseconds < 2000,
                    $"periodic WAL upkeep is passive under a reader and never blocks writers ({watch.ElapsedMilliseconds} ms, write {writeWatch.ElapsedMilliseconds} ms)");
                readTx.Commit();
            }

            // Force a WAL write and verify checkpoint truncates WAL when readers are gone.
            string walTarget = graph.Enqueue("wal-chk", "unit");
            graph.Complete(graph.ClaimScheduled(walTarget, budget)!, "wal-done", () => true);
            time.Advance(TimeSpan.FromDays(10));
            var truncated = graph.CompactTerminalWork(minAge: TimeSpan.FromDays(7), maxNodes: 64, walCheckpointThresholdBytes: 0);
            check(truncated.WalCheckpointed && truncated.WalTruncated && truncated.WalBytesAfter == 0,
                "DurableWorkGraph WAL checkpoint truncates WAL cleanly once readers release");

            // Terminal node without outbox or schedule timestamp is preserved under minAge > 0 and pruned under TimeSpan.Zero.
            using (var db = new SqliteConnection("Data Source=" + path))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = "INSERT INTO work_node(id,source,stage,state) VALUES('timeless-src/step','timeless-src','step','obsolete')";
                cmd.ExecuteNonQuery();
            }
            graph.CompactTerminalWork(minAge: TimeSpan.FromDays(7), maxNodes: 64, walCheckpointThresholdBytes: 0);
            bool keptWithAge = Count("SELECT count(*) FROM work_node WHERE id='timeless-src/step'") == 1;
            graph.CompactTerminalWork(minAge: TimeSpan.Zero, maxNodes: 64, walCheckpointThresholdBytes: 0);
            check(keptWithAge && Count("SELECT count(*) FROM work_node WHERE id='timeless-src/step'") == 0,
                "DurableWorkGraph.CompactTerminalWork preserves timeless terminal nodes when minAge > 0 and prunes them on TimeSpan.Zero");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, true);
        }
    }

    sealed class CompactionTime : TimeProvider
    {
        DateTimeOffset now = DateTimeOffset.FromUnixTimeMilliseconds(200_000_000_000);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan elapsed) => now += elapsed;
    }
}
