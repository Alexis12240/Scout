using System.Reflection;
using Microsoft.Data.Sqlite;
using Scout.Core;

static class UsnPumpAndJournalChecks
{
    public static async Task RunAsync(string folder, Action<bool, string> check)
    {
        string root = Path.Combine(folder, "usn-pump-root");
        Directory.CreateDirectory(root);

        // 1. Resolve memoization, ordinary directory events without root gap, and exception handling.
        {
            var clock = new FakeClock();
            var source = new MockNtfsSource(root);
            await using var journal = new ChangeJournal(Path.Combine(folder, "usn-cache.sqlite"));
            await journal.CommitNtfsAsync(null, new(source.Key, "000000000000000A", 100), [], [root]);
            await journal.ConfirmAsync(await journal.SnapshotAsync(), [root]);

            source.Pages[100] = new(110,
            [
                new(5, 1, 101, 0x80008000, FileAttributes.Directory, "usn-pump-root"),
                new(42, 5, 102, 0x01, 0, "a.txt"),
                new(42, 5, 103, 0x02, 0, "a.txt"),
                new(42, 5, 104, 0x80000000, 0, "a.txt")
            ]);
            source.State = new(10, 0, 110, 0);

            var pump = new NtfsChangePump(_ => (source, "fixture"), clock);
            await pump.PollAsync([root], journal);
            var snapshot = await journal.SnapshotAsync();

            check(source.ResolveCalls.GetValueOrDefault(42UL) == 1, "USN pump memoizes source.Resolve per MFT file ID within a pass");
            check(snapshot.Gaps.Count == 0 && snapshot.Events.Any(e => e.Path == Path.Combine(root, "a.txt") && e.ContentChanged), "ordinary directory metadata update does not mark a root reconciliation gap");

            // Directory rename still produces a namespace reconciliation gap.
            clock.Advance(TimeSpan.FromSeconds(6));
            source.Pages[110] = new(120, [new(5, 1, 111, 0x00001000, FileAttributes.Directory, "renamed-dir")]);
            source.State = new(10, 0, 120, 0);
            await pump.PollAsync([root], journal);
            snapshot = await journal.SnapshotAsync();
            check(snapshot.Gaps.Single() is { Reason: "usn-namespace-change", IntegrityGeneration: 0 }, "directory rename triggers namespace reconciliation gap without integrity audit");

            // InvalidDataException and OverflowException trigger fallback gap instead of escaping PollAsync.
            await journal.ConfirmAsync(snapshot, [root]);
            clock.Advance(TimeSpan.FromSeconds(6));
            source.ReadException = new OverflowException("simulated overflow");
            source.State = new(10, 0, 130, 0);
            await pump.PollAsync([root], journal);
            check(journal.ReadNtfsCursor(source.Key)!.NextUsn == 120 && (await journal.SnapshotAsync()).Gaps.Any(g => g.Reason == "usn-read-gap"), "OverflowException during USN read retains cursor and records usn-read-gap");

            await pump.RetryUnavailableAsync();
            source.ReadException = null;
            source.QueryException = new InvalidDataException("simulated bad boundaries");
            await pump.PollAsync([root], journal);
            check((await journal.SnapshotAsync()).Gaps.Any(g => g.Reason == "usn-volume-unavailable"), "InvalidDataException during USN query records usn-volume-unavailable");
        }

        // 2. 250 ms budget expiration advances cursor only to the first unprocessed USN without losing contentChanges.
        {
            var clock = new FakeClock();
            var source = new MockNtfsSource(root) { ResolveDelayMs = 140 };
            await using var journal = new ChangeJournal(Path.Combine(folder, "usn-budget.sqlite"));
            await journal.CommitNtfsAsync(null, new(source.Key, "000000000000000A", 100), [], [root]);
            await journal.ConfirmAsync(await journal.SnapshotAsync(), [root]);

            source.Pages[100] = new(200,
            [
                new(42, 5, 101, 0x01, 0, "a.txt"),
                new(43, 5, 102, 0x01, 0, "b.txt"),
                new(44, 5, 103, 0x02, 0, "c.txt")
            ]);
            source.Pages[103] = new(200,
            [
                new(44, 5, 103, 0x02, 0, "c.txt")
            ]);
            source.State = new(10, 0, 200, 0);

            var pump = new NtfsChangePump(_ => (source, "fixture"), clock);
            await pump.PollAsync([root], journal);
            long midCursor = journal.ReadNtfsCursor(source.Key)!.NextUsn;
            check(midCursor == 103, "250 ms budget expiry advances cursor only up to the first unprocessed USN");

            source.ResolveDelayMs = 0;
            clock.Advance(TimeSpan.FromSeconds(6));
            await pump.PollAsync([root], journal);
            var after = await journal.SnapshotAsync();
            check(journal.ReadNtfsCursor(source.Key)!.NextUsn == 200 && after.Events.Any(e => e.Path == Path.Combine(root, "c.txt") && e.ContentChanged), "next USN poll resumes at unprocessed USN and preserves contentChanges");
        }

        // 2b. A content write through an out-of-root hard link still reaches the in-root name.
        {
            var clock = new FakeClock();
            var source = new MockNtfsSource(root);
            string outsideDir = Path.Combine(folder, "usn-outside");
            string outsideAlias = Path.Combine(outsideDir, "alias.txt"), inRoot = Path.Combine(root, "linked.txt");
            source.Extra[9] = outsideDir; source.Extra[77] = outsideAlias; source.Extra[78] = Path.Combine(outsideDir, "churn.tmp");
            source.LinkMap[77] = [outsideAlias, inRoot];
            await using var journal = new ChangeJournal(Path.Combine(folder, "usn-hardlink.sqlite"));
            await journal.CommitNtfsAsync(null, new(source.Key, "000000000000000A", 100), [], [root]);
            await journal.ConfirmAsync(await journal.SnapshotAsync(), [root]);
            source.Pages[100] = new(110, [new(77, 9, 101, 0x01, 0, "alias.txt"), new(78, 9, 102, 0x01, 0, "churn.tmp")]);
            source.State = new(10, 0, 110, 0);
            await new NtfsChangePump(_ => (source, "fixture"), clock).PollAsync([root], journal);
            var snapshot = await journal.SnapshotAsync();
            check(snapshot.Events.Any(e => e.Path == inRoot && e.ContentChanged) && journal.ReadNtfsCursor(source.Key)!.NextUsn == 110,
                "content written through an out-of-root hard link is recorded for its in-root name");
            check(snapshot.Gaps.Count == 0 && !snapshot.Events.Any(e => e.Path.StartsWith(outsideDir, StringComparison.OrdinalIgnoreCase)),
                "single-link churn outside the roots stays unrelated and out-of-root names are never recorded");

            // Broker-side filtering: the same page classified with links keeps the record
            // and answers only with the in-root name.
            var placements = NtfsRecordScope.Classify(source.Pages[100].Records, [root], source.Resolve, source.Links);
            check(placements[0] is { Kind: NtfsRecordScope.Kind.Relevant } p0 && p0.Present == inRoot && placements[1].Kind == NtfsRecordScope.Kind.Unrelated,
                "broker classification keeps a hard-linked write by its in-root name and drops single-link churn");
        }

        // 3. DirectoryId high-64-bit validation.
        {
            var parseMethod = typeof(NtfsVolume).GetMethod("TryParseDirectoryId", BindingFlags.Static | BindingFlags.NonPublic)!;
            ulong? valid = (ulong?)parseMethod.Invoke(null, ["000000000000002A0000000000000000"]);
            ulong? highBitsSet = (ulong?)parseMethod.Invoke(null, ["000000000000002A0000000000000001"]);
            ulong? shortId = (ulong?)parseMethod.Invoke(null, ["000000000000002A"]);
            check(valid == 42UL && highBitsSet is null && shortId is null, "DirectoryId validates high 64 bits and rejects non-64-bit identifiers");
        }

        // 4. ChangeJournal preserves synchronous=FULL and serializes concurrent writers cleanly.
        {
            string concurrentDb = Path.Combine(folder, "concurrent-journal.sqlite");
            await using var journal = new ChangeJournal(concurrentDb);
            using (var db = new SqliteConnection($"Data Source={concurrentDb}"))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = "PRAGMA synchronous";
                long syncMode = Convert.ToInt64(cmd.ExecuteScalar());
                check(syncMode == 2, "ChangeJournal preserves synchronous=FULL durability for USN cursors");
            }

            await journal.CommitNtfsAsync(null, new("vol", "0000000000000001", 10), [], [root]);
            var writerTask = Task.Run(async () =>
            {
                for (int i = 0; i < 40; i++)
                {
                    journal.TryRecord(root, Path.Combine(root, $"f-{i}.txt"), i % 2 == 0);
                }
                await journal.FlushAsync();
            });
            var snapshotTask = Task.Run(async () =>
            {
                for (int i = 0; i < 10; i++)
                {
                    _ = await journal.IncrementalSnapshotAsync(64, [root]);
                }
            });
            var ntfsTask = Task.Run(async () =>
            {
                for (long usn = 10; usn < 20; usn++)
                {
                    await journal.CommitNtfsAsync(new("vol", "0000000000000001", usn), new("vol", "0000000000000001", usn + 1), [(root, Path.Combine(root, $"n-{usn}.txt"))], [], "usn-namespace-change");
                }
            });
            await Task.WhenAll(writerTask, snapshotTask, ntfsTask);
            check(journal.ReadNtfsCursor("vol")!.NextUsn == 20 && (await journal.SnapshotAsync()).Events.Count >= 40, "concurrent ChangeJournal writers serialize cleanly without SQLITE_BUSY failure");
        }
    }

    sealed class FakeClock : TimeProvider
    {
        long stamp = 1000;
        readonly DateTimeOffset epoch = DateTimeOffset.UtcNow;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => stamp;
        public override DateTimeOffset GetUtcNow() => epoch.AddMilliseconds(stamp);
        public void Advance(TimeSpan elapsed) => stamp += (long)elapsed.TotalMilliseconds;
    }

    sealed class MockNtfsSource(string root) : INtfsChangeSource
    {
        public string Key => "mock-ntfs-volume";
        public NtfsJournalState State = new(10, 0, 100, 0);
        public Dictionary<long, NtfsPage> Pages = new();
        public Dictionary<ulong, int> ResolveCalls = new();
        public Exception? QueryException;
        public Exception? ReadException;
        public int ResolveDelayMs;

        public NtfsJournalState Query()
        {
            if (QueryException is not null)
            {
                throw QueryException;
            }
            return State;
        }

        public NtfsPage Read(long start, ulong journal)
        {
            if (ReadException is not null)
            {
                throw ReadException;
            }
            return Pages.TryGetValue(start, out var page) ? page : new((ulong)State.Next, []);
        }

        public Dictionary<ulong, string> Extra = new();
        public Dictionary<ulong, string[]> LinkMap = new();
        public IReadOnlyList<string> Links(ulong id) => LinkMap.TryGetValue(id, out var links) ? links : [];

        public string? Resolve(ulong id)
        {
            if (Extra.TryGetValue(id, out var extra))
            {
                return extra;
            }
            ResolveCalls[id] = ResolveCalls.GetValueOrDefault(id) + 1;
            if (ResolveDelayMs > 0)
            {
                Thread.Sleep(ResolveDelayMs);
            }
            return id switch
            {
                5 => root,
                1 => Path.GetDirectoryName(root)!,
                42 => Path.Combine(root, "a.txt"),
                43 => Path.Combine(root, "b.txt"),
                44 => Path.Combine(root, "c.txt"),
                _ => null
            };
        }

        public void Dispose() { }
    }
}
