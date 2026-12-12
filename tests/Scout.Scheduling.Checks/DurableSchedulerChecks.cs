using Microsoft.Data.Sqlite;
using Scout.Core;

static class DurableSchedulerChecks
{
    internal static async Task Run(Action<bool, string> check)
    {
        string directory = Path.Combine(Path.GetTempPath(), "Scout-durable-scheduler-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var time = new SchedulerTime();
        var roomy = new WorkBudget(10, 10000, 10000, 10000, 10000);
        try
        {
            string path = Path.Combine(directory, "graph.sqlite");
            var graph = new DurableWorkGraph(path, time);
            string root = graph.Enqueue("source", "observe"), child = graph.Enqueue("source", "derive", root);
            graph.Schedule(root, new("observe", 10, new(10, 20, 10, 5, 5)));
            graph.Schedule(child, new("derive", 100, new(10, 20, 10, 5, 5)));
            check(graph.ReadyWork(roomy).Select(w => w.Id).SequenceEqual(new[] { root }), "scheduler does not admit blocked dependencies despite their priority");
            var observed = graph.ClaimNext(roomy)!;
            check(observed.Id == root && graph.ClaimScheduled(child, roomy) is null, "atomic scheduler claim retains dependency barrier");
            graph.Complete(observed, "observed", () => true);
            var derived = graph.ClaimNext(roomy)!;
            check(derived.Id == child, "completed prerequisite enables its dependent node");
            graph.Complete(derived, "committed", () => true);
            check(new DurableWorkGraph(path, time).Completed(child), "scheduled publication receipt survives graph reconstruction");

            string old = graph.Enqueue("aging", "old"), later;
            graph.Schedule(old, new("aging", -10));
            long queued = graph.ReadyWork(roomy).Single(w => w.Id == old).QueuedAt;
            time.Advance(TimeSpan.FromMinutes(10));
            later = graph.Enqueue("aging", "interactive"); graph.Schedule(later, new("interactive", 100));
            graph.Schedule(old, new("aging", -10));
            check(graph.ReadyWork(roomy).First().Id == old && graph.ReadyWork(roomy).First().QueuedAt == queued,
                "persisted queue age defeats sustained newer priority and rescheduling cannot reset aging");
            var oldLease = graph.ClaimScheduled(old, roomy)!;
            graph.Yield(oldLease, "normal bounded unit", TimeSpan.Zero);
            var resumed = graph.ClaimScheduled(old, roomy)!;
            check(resumed.Fence > oldLease.Fence, "zero-backoff cooperative yield is immediately resumable with a new fence");
            bool stale = false; try { graph.Complete(oldLease, "stale", () => true); } catch (SemanticSourceChangedException) { stale = true; }
            check(stale, "immediate resumption never lets the previous owner publish");
            graph.Complete(resumed, "resumed", () => true);
            var interactive = graph.ClaimScheduled(later, roomy)!;
            graph.Yield(interactive, "transient failure");
            check(graph.ClaimScheduled(later, roomy) is null, "default retry backoff still delays failed work");
            time.Advance(TimeSpan.FromSeconds(5));
            var afterBackoff = graph.ClaimScheduled(later, roomy)!;
            bool invalidDelay = false; try { graph.Yield(afterBackoff, "invalid", TimeSpan.FromMilliseconds(-1)); } catch (ArgumentOutOfRangeException) { invalidDelay = true; }
            check(invalidDelay, "negative retry intervals cannot bypass admission");
            graph.Complete(afterBackoff, "retried", () => true);

            string aggregatePath = Path.Combine(directory, "aggregate.sqlite");
            var first = new DurableWorkGraph(aggregatePath, time); var second = new DurableWorkGraph(aggregatePath, time);
            string one = first.Enqueue("quota", "one"), two = first.Enqueue("quota", "two");
            first.Schedule(one, new("payload", Estimate: new(10, 60, 60, 60, 60)));
            first.Schedule(two, new("payload", Estimate: new(10, 60, 60, 60, 60)));
            var quota = new WorkBudget(2, 100, 100, 100, 100);
            var running = first.ClaimScheduled(one, quota)!;
            check(second.ClaimScheduled(two, quota) is null, "separate graph connections enforce aggregate RAM VRAM and I/O reservations");
            first.Schedule(one, new("payload", Estimate: new()));
            check(second.ClaimScheduled(two, quota) is null, "rescheduling cannot shrink a live reservation to admit excess work");
            first.Complete(running, "unit", () => true);
            var released = second.ClaimScheduled(two, quota)!;
            check(released is not null, "committed work releases its reservation for the next connection");
            second.Complete(released!, "unit", () => true);

            first.RecordCost("learned", new(100, 80, 20, 10, 10));
            first.RecordCost("learned", new(300, 40, 10, 5, 5), .25);
            check(first.CostEstimate("learned") == new WorkCostEstimate(150, 80, 20, 10, 10), "time EWMA and resource high-water predictions persist by workload family");
            string learnedA = first.Enqueue("learned", "a"), learnedB = first.Enqueue("learned", "b");
            first.Schedule(learnedA, new("learned")); first.Schedule(learnedB, new("learned"));
            var predicted = second.ReadyWork(roomy).Single(w => w.Id == learnedA);
            check(predicted.Estimate == new WorkCostEstimate(150, 80, 20, 10, 10), "another graph uses the durable learned family cost");
            var learnedLease = first.ClaimScheduled(learnedA, quota)!;
            check(second.ClaimScheduled(learnedB, quota) is null, "learned costs are frozen into the running aggregate reservation");
            first.RecordCost("learned", new(1, 200));
            first.Complete(learnedLease, "learned", () => true);
            check(second.ClaimScheduled(learnedB, quota) is null, "new observed high-water costs cannot be silently ignored to fit a smaller budget");
            var learnedComplete = second.ClaimScheduled(learnedB, roomy)!; second.Complete(learnedComplete, "learned", () => true);

            string expiry = first.Enqueue("recover", "unit"); first.Schedule(expiry, new("recover", Estimate: new(1, 80)));
            var abandoned = first.ClaimScheduled(expiry, quota)!;
            time.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromMilliseconds(1));
            var recovered = second.ClaimScheduled(expiry, quota)!;
            check(recovered.Fence > abandoned.Fence, "expired reservations are reclaimed atomically with a new owner fence");
            stale = false; try { first.Checkpoint(abandoned, 99); } catch (SemanticSourceChangedException) { stale = true; }
            check(stale, "expired owner cannot renew a reclaimed scheduled node");
            second.Complete(recovered, "recovered", () => true);

            string bound = first.Enqueue("bound", "unit");
            var document = new IndexedDocument("fixture.txt", "fixture", "fixture", 1, 3, ContentVersion: 17, RevisionEpoch: 3);
            first.Bind("bound", document, "profile");
            check(second.ReadyWork(roomy).Single(w => w.Id == bound).Binding?.Document == document,
                "ready work exposes persisted full source revision for coordinator recovery");
            string bindingStage = first.Enqueue("bound", "publish");
            var refreshedDocument = document with { ContentVersion = 18 };
            first.Bind("bound", refreshedDocument, "profile");
            check(second.PendingBindings("profile").Single(binding => binding.Source == "bound").Document.ContentVersion == 18,
                "same-source extractor metadata can refresh after publication ownership is absent");
            var bindingOwner = first.ClaimScheduled(bound, roomy)!;
            var nextDocument = refreshedDocument with { ContentVersion = 19 };
            second.Bind("bound", nextDocument, "profile");
            check(second.PendingBindings("profile").Single(binding => binding.Source == "bound").Document.ContentVersion == 18,
                "binding refresh cannot overwrite a live owner's expected extraction version");
            first.Yield(bindingOwner, "cooperative binding refresh", TimeSpan.Zero);
            second.Bind("bound", nextDocument, "profile");
            check(second.PendingBindings("profile").Single(binding => binding.Source == "bound").Document.ContentVersion == 19,
                "yielded ownership permits full recovery metadata to refresh without changing source IDs");
            var expiringOwner = first.ClaimScheduled(bound, roomy)!;
            time.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromMilliseconds(1));
            second.Bind("bound", nextDocument with { ContentVersion = 20 }, "profile");
            check(second.PendingBindings("profile").Single(binding => binding.Source == "bound").Document.ContentVersion == 20,
                "expired ownership cannot prevent a newer extractor version from being recovered");
            bool rebound = false;
            try { second.Bind("bound", document with { Path = "another.txt" }, "profile"); } catch (ArgumentException) { rebound = true; }
            check(rebound, "same durable ID cannot be rebound to another physical source path");
            rebound = false;
            try { second.Bind("bound", document, "another-profile"); } catch (ArgumentException) { rebound = true; }
            check(rebound, "same durable ID cannot be rebound to a different model profile");
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel(); bool cancelled = false;
                try { second.ClaimScheduled(bound, roomy, cancellation.Token); } catch (OperationCanceledException) { cancelled = true; }
                check(cancelled && second.ClaimScheduled(bound, roomy) is not null, "pre-cancellation creates no lease or resource reservation");
            }

            string racePath = Path.Combine(directory, "race.sqlite");
            var racers = new[] { new DurableWorkGraph(racePath, time), new DurableWorkGraph(racePath, time) };
            racers[0].Enqueue("race", "first"); racers[0].Enqueue("race", "second");
            var capacity = new WorkBudget(1, 100, 100, 100, 100);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var tasks = racers.Select(racer => Task.Run(async () => { await gate.Task; return racer.ClaimNext(capacity); })).ToArray();
            gate.SetResult(); var won = await Task.WhenAll(tasks);
            check(won.Count(lease => lease is not null) == 1, "concurrent scheduler connections cannot overbook one remaining slot");

            string oldPath = Path.Combine(directory, "legacy.sqlite");
            using (var db = new SqliteConnection("Data Source=" + oldPath))
            {
                db.Open(); using var create = db.CreateCommand();
                create.CommandText = """
                    CREATE TABLE work_node(id TEXT PRIMARY KEY,source TEXT NOT NULL,stage TEXT NOT NULL,state TEXT NOT NULL DEFAULT 'ready',owner TEXT,fence INTEGER NOT NULL DEFAULT 0,lease_until INTEGER NOT NULL DEFAULT 0,retry_at INTEGER NOT NULL DEFAULT 0,attempts INTEGER NOT NULL DEFAULT 0,checkpoint INTEGER NOT NULL DEFAULT 0,error TEXT);
                    INSERT INTO work_node(id,source,stage,checkpoint) VALUES('legacy/unit','legacy','unit',37);
                    """;
                create.ExecuteNonQuery();
            }
            var migrated = new DurableWorkGraph(oldPath, time);
            check(migrated.ReadyWork(roomy).Single().Id == "legacy/unit", "legacy nodes acquire scheduler metadata without changing their identifiers");
            using (var db = new SqliteConnection("Data Source=" + oldPath))
            {
                db.Open(); using var read = db.CreateCommand(); read.CommandText = "SELECT checkpoint FROM work_node WHERE id='legacy/unit'";
                check(Convert.ToInt32(read.ExecuteScalar()) == 37, "scheduler migration preserves durable checkpoints");
                read.CommandText = "CREATE TRIGGER reject_rescan BEFORE INSERT ON work_schedule BEGIN SELECT RAISE(ABORT,'legacy rescan'); END;"; read.ExecuteNonQuery();
            }
            check(new DurableWorkGraph(oldPath, time).ReadyWork(roomy).Count == 1, "reopening graph does not rescan or reinsert every legacy scheduling row");
            check(migrated.ReadyWork(new WorkBudget(0, 100, 100, 100, 100)).Count == 0, "zero concurrency pauses new scheduler admission without discarding ready nodes");

            var beforeEpoch = document with { RevisionEpoch = 1 }; var afterEpoch = document with { RevisionEpoch = 2 };
            string priorSource = DurableWorkGraph.Source(beforeEpoch, "epoch-profile"), nextSource = DurableWorkGraph.Source(afterEpoch, "epoch-profile");
            check(priorSource != nextSource, "same-size same-stamp files with a new content epoch receive a different durable source identity");
            string priorNode = first.Enqueue(priorSource, "publish"), nextNode = first.Enqueue(nextSource, "publish");
            var staleRevision = first.ClaimScheduled(priorNode, roomy)!;
            bool revisionRejected = false; try { first.Complete(staleRevision, "must-not-publish", () => false); } catch (SemanticSourceChangedException) { revisionRejected = true; }
            check(revisionRejected && !first.Completed(priorNode) && first.ClaimScheduled(priorNode, roomy) is null
                && first.ClaimScheduled(nextNode, roomy) is not null,
                "obsolete epoch cannot publish or be reclaimed while the new epoch remains independently admissible");

            using (var db = new SqliteConnection("Data Source=" + path))
            {
                db.Open();
                using var indexCheck = db.CreateCommand();
                indexCheck.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='index' AND name='work_edge_dependency'";
                check(Convert.ToInt64(indexCheck.ExecuteScalar()) == 1, "work_edge dependency index exists for recursive invalidation");
            }

            string multiSource = "multi-part-doc";
            graph.Bind(multiSource, new(multiSource + ".txt", multiSource, "root", 1, 1), "profile");
            string multiNode = graph.Enqueue(multiSource, "embedding");
            graph.Schedule(multiNode, new("text/embedding", 10));
            long initialQueuedAt = graph.ReadyWork(roomy).Single(w => w.Id == multiNode).QueuedAt;
            time.Advance(TimeSpan.FromMinutes(10));
            var dispatcher = new DurableWorkDispatcher(graph);
            dispatcher.Register(multiSource, WorkDispatchRoute.Text);
            var multiClaim = graph.ClaimScheduled(multiNode, roomy)!;
            graph.Yield(multiClaim, "quantum", TimeSpan.Zero);
            dispatcher.Yield(multiSource);
            string freshSource = "fresh-doc";
            graph.Bind(freshSource, new(freshSource + ".txt", freshSource, "root", 1, 1), "profile");
            string freshNode = graph.Enqueue(freshSource, "embedding");
            graph.Schedule(freshNode, new("text/embedding", 10));
            dispatcher.Register(freshSource, WorkDispatchRoute.Text);
            long afterYieldQueuedAt = graph.ReadyWork(roomy).Single(w => w.Id == multiNode).QueuedAt;
            check(afterYieldQueuedAt == initialQueuedAt && dispatcher.NextForDispatch(roomy)?.Work.Id == multiNode,
                "cooperative yield rotation preserves queued_at so aged multi-part documents do not starve");

            string coopSource = "coop-many";
            string coopNode = graph.Enqueue(coopSource, "embedding");
            for (int i = 0; i < 10; i++)
            {
                var coopClaim = graph.ClaimScheduled(coopNode, roomy);
                check(coopClaim is not null, $"cooperative zero-delay yield #{i + 1} stays claimable");
                graph.Yield(coopClaim!, "cooperative", TimeSpan.Zero);
            }
            graph.Complete(graph.ClaimScheduled(coopNode, roomy)!, "done", () => true);

            string poisonSource = "poison-node";
            string poisonNode = graph.Enqueue(poisonSource, "embedding");
            for (int i = 0; i < 8; i++)
            {
                var poisonClaim = graph.ClaimScheduled(poisonNode, roomy);
                check(poisonClaim is not null, $"failing node claim attempt #{i + 1} admitted up to limit");
                graph.Yield(poisonClaim!, "persistent-failure", TimeSpan.FromSeconds(1));
                time.Advance(TimeSpan.FromSeconds(2));
            }
            check(graph.ClaimScheduled(poisonNode, roomy) is null && graph.ReadyWork(roomy).All(w => w.Id != poisonNode),
                "repeated failed attempts move node to dead_letter instead of retrying forever");
            using (var db = new SqliteConnection("Data Source=" + path))
            {
                db.Open();
                using var stateCheck = db.CreateCommand();
                stateCheck.CommandText = "SELECT state,attempts FROM work_node WHERE id=$id";
                stateCheck.Parameters.AddWithValue("$id", poisonNode);
                using var r = stateCheck.ExecuteReader();
                r.Read();
                check(r.GetString(0) == "dead_letter" && r.GetInt32(1) == 8, "dead_letter state and attempt count are persisted");
            }

            string busyNode = graph.Enqueue("busy-heartbeat", "embedding");
            var busyLease = graph.ClaimScheduled(busyNode, roomy)!;
            var busyClock = new BusyTimerClock();
            await using (var hb = new WorkLeaseHeartbeat(graph, busyLease, clock: busyClock))
            {
                using (var blocker = new SqliteConnection("Data Source=" + path))
                {
                    blocker.Open();
                    using var begin = blocker.CreateCommand();
                    begin.CommandText = "BEGIN IMMEDIATE";
                    begin.ExecuteNonQuery();
                    busyClock.Tick();
                    begin.CommandText = "ROLLBACK";
                    begin.ExecuteNonQuery();
                }
                check(!hb.Token.IsCancellationRequested, "WorkLeaseHeartbeat tolerates transient SQLITE_BUSY without cancelling a 10-minute lease");
                busyClock.Tick();
                hb.Complete("after-busy", () => true);
                check(graph.Completed(busyNode), "WorkLeaseHeartbeat completes cleanly after transient SQLITE_BUSY clears");
            }

            using (var planDb = new SqliteConnection("Data Source=" + path))
            {
                planDb.Open();
                using var planCmd = planDb.CreateCommand();
                planCmd.CommandText = """
                    EXPLAIN QUERY PLAN
                    WITH runnable(id,source,stage) AS (
                      SELECT n.id,n.source,n.stage FROM work_node n
                      WHERE 1 AND n.state IN ('ready','retry') AND n.retry_at<=0 AND n.attempts<8
                      UNION ALL
                      SELECT n.id,n.source,n.stage FROM work_node n
                      WHERE 1 AND n.state='running' AND n.lease_until<0 AND n.attempts<8
                    )
                    SELECT n.id FROM runnable n JOIN work_schedule s ON s.node=n.id
                    """;
                using var planRows = planCmd.ExecuteReader();
                string detail = "";
                while (planRows.Read()) detail += planRows.GetString(3) + ";";
                check(detail.Contains("work_node_ready_retry", StringComparison.Ordinal)
                      && detail.Contains("work_node_running_lease", StringComparison.Ordinal)
                      && !detail.Contains("MULTI-INDEX OR", StringComparison.Ordinal),
                    "CandidateRows runnable CTE uses partial covering indexes without MULTI-INDEX OR (" + detail + ")");
            }

            {
                // Regression (#14): CompleteSourceBatch (>= 256 sources) must trigger MaybeRunPeriodicMaintenance
                // and checkpoint/truncate a bloated WAL instead of resetting completionCounter to 0 beforehand.
                string batchMaintPath = Path.Combine(directory, "batch-maint.sqlite");
                var batchGraph = new DurableWorkGraph(batchMaintPath, time);
                var batchSources = new List<(string Source, string Receipt, int CompletedChunks)>(260);
                for (int i = 0; i < 260; i++)
                {
                    string src = "batch-src-" + i;
                    batchGraph.Enqueue(src, "embedding");
                    batchGraph.Enqueue(src, "publish");
                    batchSources.Add((src, "rcpt-" + i, 1));
                }
                using (var pinReader = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = batchMaintPath, Mode = SqliteOpenMode.ReadOnly }.ToString()))
                {
                    pinReader.Open();
                    using var pinTx = pinReader.BeginTransaction();
                    using (var pinCmd = pinReader.CreateCommand())
                    {
                        pinCmd.Transaction = pinTx;
                        pinCmd.CommandText = "SELECT count(*) FROM work_node";
                        _ = pinCmd.ExecuteScalar();
                    }
                    // Inflate WAL above 8 MiB while the read snapshot pins checkpoints.
                    using var writer = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = batchMaintPath }.ToString());
                    writer.Open();
                    using var padTx = writer.BeginTransaction();
                    using var padCmd = writer.CreateCommand();
                    padCmd.Transaction = padTx;
                    padCmd.CommandText = "CREATE TABLE IF NOT EXISTS wal_pad(id INTEGER PRIMARY KEY, payload BLOB); INSERT INTO wal_pad(payload) VALUES($p);";
                    padCmd.Parameters.AddWithValue("$p", new byte[9 * 1024 * 1024]);
                    padCmd.ExecuteNonQuery();
                    padCmd.CommandText = "DROP TABLE wal_pad;";
                    padCmd.Parameters.Clear();
                    padCmd.ExecuteNonQuery();
                    padTx.Commit();
                }

                string walPath = batchMaintPath + "-wal";
                long walBefore = File.Exists(walPath) ? new FileInfo(walPath).Length : 0;
                check(walBefore >= 8L * 1024 * 1024, $"CompleteSourceBatch test WAL inflated >= 8 MiB ({walBefore} bytes)");
                batchGraph.CompleteSourceBatch(batchSources);
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (DateTime.UtcNow < deadline && (batchGraph.PeriodicMaintenanceRuns == 0 || (File.Exists(walPath) && new FileInfo(walPath).Length >= 8L * 1024 * 1024)))
                {
                    await Task.Delay(25);
                }
                long walAfter = File.Exists(walPath) ? new FileInfo(walPath).Length : 0;
                check(batchGraph.PeriodicMaintenanceRuns > 0 && walAfter < 8L * 1024 * 1024,
                    $"CompleteSourceBatch triggers periodic WAL maintenance ({batchGraph.PeriodicMaintenanceRuns} run(s), WAL {walBefore} -> {walAfter} bytes)");
            }

            {
                // Regression (#18): RearmImageDimensionRetries resets retry_ms for both legacy Spanish error text
                // and language-neutral media-exit:6: prefix without disturbing unrelated errors.
                string rearmPath = Path.Combine(directory, "rearm-image-dim.sqlite");
                var rearmGraph = new DurableWorkGraph(rearmPath, time);
                var nowUtc = time.GetUtcNow().ToUnixTimeMilliseconds();
                rearmGraph.Bind("rearm-new", new(@"C:\img\a.jpg", "a", @"C:\img", 1, 100), "p1");
                rearmGraph.Enqueue("rearm-new", "media");
                rearmGraph.Bind("rearm-legacy", new(@"C:\img\b.png", "b", @"C:\img", 1, 100), "p1");
                rearmGraph.Enqueue("rearm-legacy", "media");
                rearmGraph.Bind("rearm-other", new(@"C:\img\c.jpg", "c", @"C:\img", 1, 100), "p1");
                rearmGraph.Enqueue("rearm-other", "media");
                using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = rearmPath }.ToString()))
                {
                    db.Open();
                    using var c = db.CreateCommand();
                    c.CommandText = """
                        UPDATE work_node SET state='retry', retry_at=$retry, attempts=1, error='media-exit:6: El lector multimedia terminó con error 6' WHERE source='rearm-new' AND stage='media';
                        UPDATE work_node SET state='retry', retry_at=$retry, attempts=1, error='El lector multimedia terminó con error 6' WHERE source='rearm-legacy' AND stage='media';
                        UPDATE work_node SET state='retry', retry_at=$retry, attempts=1, error='media-exit:2: failed' WHERE source='rearm-other' AND stage='media';
                        """;
                    c.Parameters.AddWithValue("$retry", nowUtc + 600_000);
                    c.ExecuteNonQuery();
                }
                int reset = rearmGraph.RearmImageDimensionRetries("p1");
                using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = rearmPath }.ToString()))
                {
                    db.Open();
                    long CountZero(string src)
                    {
                        using var c = db.CreateCommand();
                        c.CommandText = "SELECT retry_at FROM work_node WHERE source=$s AND stage='media'";
                        c.Parameters.AddWithValue("$s", src);
                        return Convert.ToInt64(c.ExecuteScalar());
                    }
                    check(reset == 2 && CountZero("rearm-new") == 0 && CountZero("rearm-legacy") == 0 && CountZero("rearm-other") > 0,
                        $"RearmImageDimensionRetries resets both media-exit:6 prefix and legacy Spanish text (reset={reset})");
                }
            }

            {
                // Regression (#23): PendingBindings / UnfinishedPublications exclude terminal failure states
                // ('empty', 'obsolete', 'dead_letter'), exhausted dispatch windows skip spurious 5s rebuilds,
                // and TextFirst dominance cache tolerates fluctuating MemoryBytes.
                string dispatchOptPath = Path.Combine(directory, "dispatch-opt.sqlite");
                var optTime = new SchedulerTime();
                var optGraph = new DurableWorkGraph(dispatchOptPath, optTime);
                foreach (var (src, state) in new[]
                {
                    ("pub-ready", "ready"),
                    ("pub-retry", "retry"),
                    ("pub-running", "running"),
                    ("pub-empty", "empty"),
                    ("pub-obsolete", "obsolete"),
                    ("pub-dead", "dead_letter"),
                    ("pub-done", "completed")
                })
                {
                    optGraph.Bind(src, new(src + ".txt", src, "root", 1, 10), "p23");
                    optGraph.Enqueue(src, "publish");
                    using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dispatchOptPath }.ToString());
                    db.Open();
                    using var c = db.CreateCommand();
                    c.CommandText = "UPDATE work_node SET state=$state WHERE source=$src AND stage='publish'";
                    c.Parameters.AddWithValue("$state", state);
                    c.Parameters.AddWithValue("$src", src);
                    c.ExecuteNonQuery();
                }

                var pendingSet = optGraph.PendingBindings("p23").Select(b => b.Source).ToHashSet(StringComparer.Ordinal);
                check(pendingSet.SetEquals(["pub-ready", "pub-retry", "pub-running"]),
                    $"PendingBindings excludes empty/obsolete/dead_letter/completed ({string.Join(",", pendingSet)})");
                var unfinishedSet = optGraph.UnfinishedPublications(["pub-ready", "pub-retry", "pub-running", "pub-empty", "pub-obsolete", "pub-dead", "pub-done"]);
                check(unfinishedSet.SetEquals(["pub-ready", "pub-retry", "pub-running"]),
                    $"UnfinishedPublications excludes empty/obsolete/dead_letter/completed ({string.Join(",", unfinishedSet)})");

                string textFirstPath = Path.Combine(directory, "textfirst-opt.sqlite");
                var tfGraph = new DurableWorkGraph(textFirstPath, optTime);
                tfGraph.Bind("t1", new("t1.txt", "t1", "root", 1, 10), "p23");
                tfGraph.Schedule(tfGraph.Enqueue("t1", "embedding"), new("text", 1, new(MemoryBytes: 100)));
                tfGraph.Bind("m1", new("m1.png", "m1", "root", 1, 10), "p23");
                tfGraph.Schedule(tfGraph.Enqueue("m1", "media"), new("media", 5, new(MemoryBytes: 500_000_000)));
                var tfDispatcher = new DurableWorkDispatcher(tfGraph);
                tfDispatcher.Register("t1", WorkDispatchRoute.Text);
                tfDispatcher.Register("m1", WorkDispatchRoute.Media);
                var bHigh = new WorkBudget(2, 100_000_000, long.MaxValue, long.MaxValue, long.MaxValue);
                var bLow = new WorkBudget(2, 95_000_000, long.MaxValue, long.MaxValue, long.MaxValue);
                var firstPick = tfDispatcher.NextForDispatch(bHigh, DispatchLanePolicy.TextFirst);
                long queriesAfterFirst = tfGraph.ScopedCandidateQueries;
                optTime.Advance(TimeSpan.FromSeconds(10));
                var secondPick = tfDispatcher.NextForDispatch(bLow, DispatchLanePolicy.TextFirst);
                check(firstPick?.Work.Source == "t1" && secondPick?.Work.Source == "t1"
                      && tfDispatcher.WindowBuilds == 1
                      && tfGraph.ScopedCandidateQueries == queriesAfterFirst,
                    $"Exhausted DispatchWindow & WorkBudget dominance cache avoid extra SQLite builds/scans (builds={tfDispatcher.WindowBuilds})");
            }
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(directory, true); }
    }

    sealed class BusyTimerClock : TimeProvider
    {
        readonly List<Timer> timers = [];
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var t = new Timer(callback, state);
            timers.Add(t);
            return t;
        }
        public void Tick() { foreach (var t in timers.ToArray()) t.Fire(); }
        sealed class Timer(TimerCallback callback, object? state) : ITimer
        {
            bool disposed;
            public void Fire() { if (!disposed) callback(state); }
            public bool Change(TimeSpan dueTime, TimeSpan period) => !disposed;
            public void Dispose() => disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    sealed class SchedulerTime : TimeProvider
    {
        DateTimeOffset now = DateTimeOffset.FromUnixTimeMilliseconds(100000000);
        public override DateTimeOffset GetUtcNow() => now;
        internal void Advance(TimeSpan elapsed) => now += elapsed;
    }
}
