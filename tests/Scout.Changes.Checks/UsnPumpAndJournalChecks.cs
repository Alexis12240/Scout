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

        // 1b. A folder deleted or renamed inside a root is reconciled by exact receipts for
        // its bounded subtree; the root is only swept when that cannot be bounded.
        {
            string build = Path.Combine(root, "build"), obj = Path.Combine(build, "x.obj"), sub = Path.Combine(build, "sub");
            async Task<ChangeSnapshot> Poll(string name, NtfsPage page, Func<string, int, IReadOnlyList<string>?>? subtree, Action<MockNtfsSource>? arrange = null)
            {
                var source = new MockNtfsSource(root);
                arrange?.Invoke(source);
                await using var journal = new ChangeJournal(Path.Combine(folder, name + ".sqlite"));
                await journal.CommitNtfsAsync(null, new(source.Key, "000000000000000A", 100), [], [root]);
                await journal.ConfirmAsync(await journal.SnapshotAsync(), [root]);
                source.Pages[100] = page;
                source.State = new(10, 0, (long)page.Next, 0);
                await new NtfsChangePump(_ => (source, "fixture"), new FakeClock()).PollAsync([root], journal, catalogSubtree: subtree);
                return await journal.SnapshotAsync();
            }
            // Child-first deletion of root\build: the child cannot be resolved once its folder is gone.
            var deleted = new NtfsPage(130,
            [
                new(71, 70, 101, 0x80000200, 0, "x.obj"),
                new(72, 70, 102, 0x80000200, FileAttributes.Directory, "sub"),
                new(70, 5, 103, 0x80000200, FileAttributes.Directory, "build")
            ]);
            var listed = new List<string>();
            var scoped = await Poll("usn-subtree-delete", deleted, (path, limit) => { listed.Add(path); return [obj, sub]; });
            check(scoped.Gaps.Count == 0
                && new[] { build, obj, sub }.All(p => scoped.Events.Any(e => string.Equals(e.Path, p, StringComparison.OrdinalIgnoreCase)))
                && listed.SequenceEqual([build]),
                "deleting a folder inside a root records exact receipts for its cataloged subtree instead of sweeping the root");
            var unscoped = await Poll("usn-subtree-legacy", deleted, null);
            check(unscoped.Gaps.Count == 1, "without a catalog subtree lookup a folder delete keeps the whole-root reconciliation");
            var oversized = await Poll("usn-subtree-oversized", deleted, (_, _) => null);
            check(oversized.Gaps.Count == 1, "a folder subtree above the receipt limit keeps the whole-root reconciliation");

            // Rename root\old -> root\renamed: old cataloged entries and the entries now on disk become receipts.
            string renamed = Path.Combine(root, "renamed"), moved = Path.Combine(renamed, "f.txt"), old = Path.Combine(root, "old");
            Directory.CreateDirectory(renamed); File.WriteAllText(moved, "moved");
            var rename = new NtfsPage(130,
            [
                new(80, 5, 101, 0x00001000, FileAttributes.Directory, "old"),
                new(80, 5, 102, 0x80002000, FileAttributes.Directory, "renamed")
            ]);
            var renameSnapshot = await Poll("usn-subtree-rename", rename, (path, _) => path.Equals(old, StringComparison.OrdinalIgnoreCase) ? [Path.Combine(old, "f.txt")] : [], s => s.Extra[80] = renamed);
            check(renameSnapshot.Gaps.Count == 0
                && renameSnapshot.Events.Any(e => string.Equals(e.Path, Path.Combine(old, "f.txt"), StringComparison.OrdinalIgnoreCase))
                && renameSnapshot.Events.Any(e => string.Equals(e.Path, moved, StringComparison.OrdinalIgnoreCase)),
                "renaming a folder inside a root receipts its old cataloged entries and the entries now under the new name");

            // Churn inside folders the catalog never indexes (build outputs, VCS metadata) is not
            // evidence about the root: no receipt, no gap. Leaving such a folder is still seen.
            Func<string, string, bool> excludedObj = (path, _) => path.Split(Path.DirectorySeparatorChar).Any(n => n is "obj" or ".git");
            async Task<ChangeSnapshot> PollExcluded(string name, NtfsPage page, Action<MockNtfsSource>? arrange = null)
            {
                var source = new MockNtfsSource(root);
                arrange?.Invoke(source);
                await using var journal = new ChangeJournal(Path.Combine(folder, name + ".sqlite"));
                await journal.CommitNtfsAsync(null, new(source.Key, "000000000000000A", 100), [], [root]);
                await journal.ConfirmAsync(await journal.SnapshotAsync(), [root]);
                source.Pages[100] = page;
                source.State = new(10, 0, (long)page.Next, 0);
                await new NtfsChangePump(_ => (source, "fixture"), new FakeClock()).PollAsync([root], journal, catalogSubtree: (_, _) => [], excluded: excludedObj);
                return await journal.SnapshotAsync();
            }
            var objChurn = await PollExcluded("usn-excluded-churn", new NtfsPage(130,
            [
                new(91, 90, 101, 0x80000200, 0, "x.dll"),
                new(90, 5, 102, 0x80000200, FileAttributes.Directory, "obj"),
                new(93, 94, 103, 0x80000002, 0, "index")
            ]), s => { s.Extra[93] = Path.Combine(root, ".git", "index"); s.Extra[94] = Path.Combine(root, ".git"); });
            check(objChurn.Gaps.Count == 0 && objChurn.Events.Count == 0,
                "deleting a build-output folder and writing VCS metadata inside a root neither sweeps the root nor records receipts");
            string revealed = Path.Combine(root, "revealed");
            Directory.CreateDirectory(revealed); File.WriteAllText(Path.Combine(revealed, "r.txt"), "r");
            var leftExcluded = await PollExcluded("usn-excluded-rename", new NtfsPage(130,
            [
                new(95, 5, 101, 0x00001000, FileAttributes.Directory, "obj"),
                new(95, 5, 102, 0x80002000, FileAttributes.Directory, "revealed")
            ]), s => s.Extra[95] = revealed);
            check(leftExcluded.Gaps.Count == 0 && leftExcluded.Events.Any(e => string.Equals(e.Path, Path.Combine(revealed, "r.txt"), StringComparison.OrdinalIgnoreCase)),
                "a folder renamed out of an excluded name is cataloged from its new location without sweeping the root");

            // The selected root itself renamed is never narrowed to a subtree.
            var rootRename = new NtfsPage(130, [new(5, 1, 101, 0x00001000, FileAttributes.Directory, "renamed-root")]);
            var rootSnapshot = await Poll("usn-subtree-root", rootRename, (_, _) => []);
            check(rootSnapshot.Gaps.Count == 1, "renaming a selected root still reconciles the whole root");
        }

        // 2. 250 ms budget expiration advances cursor only to the first unprocessed USN without losing contentChanges.
        {
            var clock = new FakeClock();
            // Each resolution costs 140 ms of the pump's clock. The poll budget is measured on
            // that clock, never on wall time: a wall-clock budget expired early on a loaded
            // machine and made unrelated checks below fail intermittently.
            var source = new MockNtfsSource(root) { ResolveDelayMs = 140, Clock = clock };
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

        // 2b'. Journal pages with nothing about the roots do not write to the disk on every poll,
        // are not read twice, and never delay or lose the first change that does matter.
        {
            var clock = new FakeClock();
            var source = new MockNtfsSource(root);
            source.Extra[9] = Path.Combine(folder, "usn-foreign"); source.Extra[78] = Path.Combine(folder, "usn-foreign", "churn.tmp");
            NtfsPage Foreign(long from) => new((ulong)from + 10, [new(78, 9, from + 1, 0x01, 0, "churn.tmp")]);
            string database = Path.Combine(folder, "usn-quiet.sqlite");
            await using var journal = new ChangeJournal(database);
            await journal.CommitNtfsAsync(null, new(source.Key, "000000000000000A", 100), [], [root]);
            await journal.ConfirmAsync(await journal.SnapshotAsync(), [root]);
            using var observer = new SqliteConnection("Data Source=" + database); observer.Open();
            // Changes only when another connection has written to the file.
            long Written() { using var c = observer.CreateCommand(); c.CommandText = "PRAGMA data_version"; return (long)c.ExecuteScalar()!; }
            var pump = new NtfsChangePump(_ => (source, "fixture"), clock);
            async Task Poll(long next) { source.State = new(10, 0, next, 0); await pump.PollAsync([root], journal); clock.Advance(TimeSpan.FromSeconds(6)); }
            for (long at = 100; at < 200; at += 10) source.Pages[at] = Foreign(at);
            await Poll(110);
            long written = Written();
            for (int i = 0; i < 20; i++) await journal.IncrementalSnapshotAsync(512, [root]);
            await Poll(120); await Poll(130); await Poll(140);
            check(Written() == written && journal.ReadNtfsCursor(source.Key)!.NextUsn == 110,
                "a quiet journal and foreign USN records write nothing to the disk between saves");

            // Already read: reading them again would now report a change of a.txt.
            source.Pages[110] = new(120, [new(42, 5, 111, 0x01, 0, "a.txt")]);
            await Poll(150);
            check((await journal.SnapshotAsync()).Events.Count == 0, "foreign USN records already read are not read again");

            source.Pages[150] = new(160, [new(43, 5, 151, 0x01, 0, "b.txt")]);
            await Poll(160);
            var pending = await journal.IncrementalSnapshotAsync(512, [root]);
            check(pending.Events.Single() is { ContentChanged: true } only && only.Path == Path.Combine(root, "b.txt") && journal.ReadNtfsCursor(source.Key)!.NextUsn == 160,
                "the first change inside a root is recorded at once, with the cursor past everything read before it");

            await Poll(170);
            check(journal.ReadNtfsCursor(source.Key)!.NextUsn == 160, "after a change the next foreign records wait again");
            clock.Advance(TimeSpan.FromMinutes(1));
            await Poll(180);
            check(journal.ReadNtfsCursor(source.Key)!.NextUsn == 180, "the reading position is saved at least once a minute while the journal moves");

            await Poll(190);
            source.Pages[190] = new((ulong)(190 + NtfsChangePump.SkimLimit), [new(78, 9, 191, 0x01, 0, "churn.tmp")]);
            await Poll(190 + NtfsChangePump.SkimLimit);
            check(journal.ReadNtfsCursor(source.Key)!.NextUsn == 190 + NtfsChangePump.SkimLimit, "a long stretch of foreign records is saved without waiting for the minute");

            // A new process starts from the saved cursor and finds what came after it.
            long saved = 190 + NtfsChangePump.SkimLimit;
            source.Pages[saved] = Foreign(saved); await Poll(saved + 10);
            source.Pages[saved] = new((ulong)(saved + 20), [new(78, 9, saved + 1, 0x01, 0, "churn.tmp"), new(44, 5, saved + 11, 0x01, 0, "c.txt")]);
            source.State = new(10, 0, saved + 20, 0);
            await new NtfsChangePump(_ => (source, "fixture"), clock).PollAsync([root], journal);
            check((await journal.SnapshotAsync()).Events.Any(e => e.Path == Path.Combine(root, "c.txt")), "a restart rereads from the saved cursor and loses no change");
        }

        // 2c. A deleted out-of-root folder logged child-first across two journal pages is
        // settled by its own later record: no gap. A record no later page can place holds the
        // cursor for one more poll, then becomes the usual usn-unresolved gap.
        {
            var clock = new FakeClock();
            var source = new MockNtfsSource(root);
            source.Extra[7] = Path.Combine(folder, "outside-cache");
            await using var journal = new ChangeJournal(Path.Combine(folder, "usn-cross-page.sqlite"));
            await journal.CommitNtfsAsync(null, new(source.Key, "000000000000000A", 100), [], [root]);
            await journal.ConfirmAsync(await journal.SnapshotAsync(), [root]);
            source.Pages[100] = new(110, [new(91, 90, 101, 0x80000200, 0, "a.tmp"), new(92, 90, 102, 0x80000200, 0, "b.tmp")]);
            source.Pages[110] = new(120, [new(90, 7, 111, 0x80000200, FileAttributes.Directory, "tmp")]);
            source.State = new(10, 0, 120, 0);
            var pump = new NtfsChangePump(_ => (source, "fixture"), clock);
            await pump.PollAsync([root], journal);
            check((await journal.SnapshotAsync()).Gaps.Count == 0 && journal.ReadNtfsCursor(source.Key)!.NextUsn == 120,
                "a deleted out-of-root folder whose children precede it on an earlier journal page adds no reconciliation gap");

            var orphan = new NtfsPage(130, [new(95, 96, 121, 0x80000200, 0, "orphan.tmp")]);
            source.Pages[120] = orphan; source.Pages[121] = orphan;
            source.State = new(10, 0, 130, 0);
            clock.Advance(TimeSpan.FromSeconds(6));
            await pump.PollAsync([root], journal);
            check((await journal.SnapshotAsync()).Gaps.Count == 0 && journal.ReadNtfsCursor(source.Key)!.NextUsn == 121,
                "a record no page could place yet holds the cursor at that record instead of sweeping every root");
            clock.Advance(TimeSpan.FromSeconds(6));
            await pump.PollAsync([root], journal);
            var settled = await journal.SnapshotAsync();
            check(settled.Gaps.Count == 1 && settled.Gaps.All(g => g.Reason == "usn-unresolved" && g.IntegrityGeneration > 0) && journal.ReadNtfsCursor(source.Key)!.NextUsn == 130,
                "a record still unplaceable on the next poll becomes the conservative usn-unresolved gap and the cursor moves on");
        }

        // 2c-bis. What the system writes in folders this user cannot open is not evidence about
        // the roots, and neither is the last record of a file whose folder went polls ago.
        {
            var clock = new FakeClock();
            var source = new MockNtfsSource(root);
            source.Extra[7] = Path.Combine(folder, "outside-cache");
            source.Denied.Add(60);
            await using var journal = new ChangeJournal(Path.Combine(folder, "usn-closed-folder.sqlite"));
            await journal.CommitNtfsAsync(null, new(source.Key, "000000000000000A", 100), [], [root]);
            await journal.ConfirmAsync(await journal.SnapshotAsync(), [root]);
            var pump = new NtfsChangePump(_ => (source, "fixture"), clock);
            async Task Poll(long next, params NtfsRecord[] records)
            {
                source.Pages[source.State.Next] = new((ulong)next, records);
                source.State = new(10, 0, next, 0);
                clock.Advance(TimeSpan.FromSeconds(6));
                await pump.PollAsync([root], journal);
            }
            for (long at = 100; at < 200; at += 10)
                await Poll(at + 10, new(61, 60, at + 1, 0x02, 0, ""), new(62, 60, at + 2, 0x80000200, 0, ""));
            check((await journal.SnapshotAsync()).Gaps.Count == 0 && pump.UnresolvedSamples.Count == 0,
                "files written in a folder this user cannot open never ask for a sweep");

            // A whole tree deleted in there, child first.
            await Poll(210, new(64, 63, 201, 0x80000200, 0, ""), new(63, 60, 202, 0x80000200, FileAttributes.Directory, ""));
            check(pump.UnresolvedSamples.Count == 0, "a folder deleted inside a closed one is placed with its files");

            await Poll(220, new NtfsRecord(70, 7, 211, 0x80000200, FileAttributes.Directory, "tmp"));
            await Poll(230, new NtfsRecord(71, 70, 221, 0x80000200, 0, "late.tmp"));
            await Poll(240);
            check((await journal.SnapshotAsync()).Gaps.Count == 0 && pump.UnresolvedSamples.Count == 0,
                "a file let go after its folder was gone is placed by that folder");

            // Windows gives a standard user no name for what is gone: only the folder it was in.
            source.Extra[8] = Path.GetDirectoryName(root)!; source.Extra[9] = Path.GetPathRoot(root)!;
            await Poll(241, new(80, 8, 240, 0x80000200, 0, ""), new(81, 9, 240, 0x80000200, 0, ""), new(8, 9, 240, 0x80008000, FileAttributes.Directory, "x"));
            await Poll(242);
            check((await journal.SnapshotAsync()).Gaps.Count == 0 && pump.UnresolvedSamples.Count == 0,
                "a file deleted beside a selected folder, or a new date on the folder above, asks for no sweep");
            await Poll(243, new NtfsRecord(83, 5, 242, 0x80000200, FileAttributes.Directory, ""));
            var inside = await journal.SnapshotAsync();
            check(inside.Gaps.Count == 0 && inside.Events.Any(e => e.Path == root), "an unknown folder gone from a selected one has that one compared, without a sweep");
            await journal.ConfirmAsync(inside, [root]);

            // What does matter is still seen: a file brought out of the closed folder into a root.
            await Poll(250, new NtfsRecord(42, 60, 244, 0x80001000, 0, ""), new NtfsRecord(42, 5, 245, 0x80002000, 0, "a.txt"));
            check((await journal.SnapshotAsync()).Events.Any(e => e.Path == Path.Combine(root, "a.txt")), "a file brought from a closed folder into a root is recorded");

            // And what nobody can place still ends in a sweep.
            await Poll(255, new NtfsRecord(8, 9, 251, 0x80001000, FileAttributes.Directory, "x"));
            var moved = await journal.SnapshotAsync();
            check(moved.Gaps.Count == 1, "a rename of the folder above a selected one still asks for a sweep at once");
            await journal.ConfirmAsync(moved, [root]);
            await Poll(260, new NtfsRecord(95, 96, 256, 0x80000200, 0, "orphan.tmp"));
            await Poll(270);
            check((await journal.SnapshotAsync()).Gaps.Single().Reason == "usn-unresolved", "a record with no explanation still asks for a sweep");
            journal.TryGap(root, "usn-namespace-change"); await journal.FlushAsync();
            await Poll(280, new NtfsRecord(97, 98, 271, 0x80000200, 0, "orphan.tmp"));
            await Poll(290);
            check((await journal.SnapshotAsync()).Gaps.Single().Reason == "usn-namespace-change", "a gap with a known reason keeps it");
        }

        // 2d. Through the service (protocol 2) unplaced records never reach the client: the
        // page carries only the earliest held USN. It holds the cursor like a carried record,
        // becomes a gap only after a second poll, and the diagnostics sample shows both.
        {
            var clock = new FakeClock();
            var source = new MockNtfsSource(root);
            await using var journal = new ChangeJournal(Path.Combine(folder, "usn-broker-held.sqlite"));
            await journal.CommitNtfsAsync(null, new(source.Key, "000000000000000A", 200), [], [root]);
            await journal.ConfirmAsync(await journal.SnapshotAsync(), [root]);
            var held = new NtfsPage(220, [], Held: 205, HeldCount: 3);
            source.Pages[200] = held; source.Pages[205] = held;
            source.State = new(10, 0, 220, 0);
            var pump = new NtfsChangePump(_ => (source, "fixture"), clock);
            await pump.PollAsync([root], journal);
            check((await journal.SnapshotAsync()).Gaps.Count == 0 && journal.ReadNtfsCursor(source.Key)!.NextUsn == 205,
                "a USN the service still holds keeps the cursor there instead of sweeping every root");
            clock.Advance(TimeSpan.FromSeconds(6));
            await pump.PollAsync([root], journal);
            var after = await journal.SnapshotAsync();
            var samples = pump.UnresolvedSamples;
            check(after.Gaps.Count == 1 && after.Gaps.All(g => g.Reason == "usn-unresolved") && journal.ReadNtfsCursor(source.Key)!.NextUsn == 220
                  && samples.Count == 2 && samples[0] is { Gap: false, Usn: 205, Records: 3 } && samples[1] is { Gap: true, Usn: 205 }
                  && pump.Report.Contains("1 retenidas, 1 brechas", StringComparison.Ordinal),
                "a held USN still unplaced on the next poll becomes one gap, and diagnostics show the held poll and the gap: " + pump.Report);
        }

        // 2e. A backlog larger than one poll's window (after a restart or an install). The
        // folder record that places a held child lies beyond the first poll's eight pages: the
        // next poll reads on past them instead of rereading the same window, and no gap is
        // recorded. A held record becomes a gap only once polls have read to the journal's end
        // twice without placing it, or a bounded number of catch-up polls could not reach it.
        {
            var clock = new FakeClock();
            var source = new MockNtfsSource(root);
            source.Extra[7] = Path.Combine(folder, "outside-cache");
            await using var journal = new ChangeJournal(Path.Combine(folder, "usn-backlog.sqlite"));
            await journal.CommitNtfsAsync(null, new(source.Key, "000000000000000A", 300), [], [root]);
            await journal.ConfirmAsync(await journal.SnapshotAsync(), [root]);
            // Page 300 holds a child deleted inside an out-of-root folder; pages 310..390 are
            // other churn; page 400 holds the folder's own deletion, which places the child.
            source.Pages[300] = new(310, [new(91, 90, 300, 0x80000200, 0, "a.tmp")]);
            for (long start = 310; start < 400; start += 10) source.Pages[start] = new((ulong)(start + 10), []);
            source.Pages[400] = new(410, [new(90, 7, 400, 0x80000200, FileAttributes.Directory, "tmp")]);
            source.State = new(10, 0, 410, 0);
            var pump = new NtfsChangePump(_ => (source, "fixture"), clock);
            await pump.PollAsync([root], journal);
            check((await journal.SnapshotAsync()).Gaps.Count == 0 && journal.ReadNtfsCursor(source.Key)!.NextUsn == 300,
                "a record still unplaced when the first poll's window ends holds the cursor");
            clock.Advance(TimeSpan.FromSeconds(6));
            await pump.PollAsync([root], journal);
            check((await journal.SnapshotAsync()).Gaps.Count == 0 && journal.ReadNtfsCursor(source.Key)!.NextUsn == 410,
                "the next poll reads past the first window, places the record with its folder's later record and records no gap");

            // A backlog deeper than any single window (after a suspend: 200 pages before the
            // folder's record). Each poll reads on from where the previous one stopped, over
            // the same session, instead of rereading from the held record: no gap.
            await using var deep = new ChangeJournal(Path.Combine(folder, "usn-deep-backlog.sqlite"));
            var deepSource = new MockNtfsSource(root);
            deepSource.Extra[7] = Path.Combine(folder, "outside-cache");
            await deep.CommitNtfsAsync(null, new(deepSource.Key, "000000000000000A", 1000), [], [root]);
            await deep.ConfirmAsync(await deep.SnapshotAsync(), [root]);
            deepSource.Pages[1000] = new(1010, [new(91, 90, 1000, 0x80000200, 0, "a.tmp")]);
            for (long start = 1010; start < 3000; start += 10) deepSource.Pages[start] = new((ulong)(start + 10), []);
            deepSource.Pages[3000] = new(3010, [new(90, 7, 3000, 0x80000200, FileAttributes.Directory, "tmp")]);
            deepSource.State = new(10, 0, 3010, 0);
            int opened = 0;
            var deepPump = new NtfsChangePump(_ => { opened++; return (deepSource, "fixture"); }, clock);
            int polls = 0;
            while (deep.ReadNtfsCursor(deepSource.Key)!.NextUsn < 3010 && (await deep.SnapshotAsync()).Gaps.Count == 0 && polls < 20)
            { clock.Advance(TimeSpan.FromSeconds(6)); await deepPump.PollAsync([root], deep); polls++; }
            check((await deep.SnapshotAsync()).Gaps.Count == 0 && deep.ReadNtfsCursor(deepSource.Key)!.NextUsn == 3010 && opened == 1,
                $"a held record whose folder lies beyond every window is placed by reading on over one session ({polls} polls, {opened} sessions, cursor {deep.ReadNtfsCursor(deepSource.Key)!.NextUsn})");
            check(deepSource.Disposed == 1, "the session kept for the hold is closed once nothing is held");

            // A record nothing in the journal places: a gap once two polls have read to the end.
            await using var orphanJournal = new ChangeJournal(Path.Combine(folder, "usn-orphan-end.sqlite"));
            var orphanSource = new MockNtfsSource(root);
            await orphanJournal.CommitNtfsAsync(null, new(orphanSource.Key, "000000000000000A", 1000), [], [root]);
            await orphanJournal.ConfirmAsync(await orphanJournal.SnapshotAsync(), [root]);
            orphanSource.Pages[1000] = new(1010, [new(95, 96, 1000, 0x80000200, 0, "orphan.tmp")]);
            for (long start = 1010; start < 3000; start += 10) orphanSource.Pages[start] = new((ulong)(start + 10), []);
            orphanSource.State = new(10, 0, 3000, 0);
            var orphanPump = new NtfsChangePump(_ => (orphanSource, "fixture"), clock);
            polls = 0;
            while ((await orphanJournal.SnapshotAsync()).Gaps.Count == 0 && polls < 20) { clock.Advance(TimeSpan.FromSeconds(6)); await orphanPump.PollAsync([root], orphanJournal); polls++; }
            var orphanGaps = (await orphanJournal.SnapshotAsync()).Gaps;
            check(orphanGaps.Count == 1 && orphanGaps[0].Reason == "usn-unresolved" && orphanJournal.ReadNtfsCursor(orphanSource.Key)!.NextUsn == 3000 && orphanSource.Disposed == 1,
                $"a record still unplaced after two polls read to the journal's end becomes the conservative gap ({polls} polls)");

            // A session lost while a record is held (the service ends idle sessions; a suspend
            // drops the pipe): the next poll reopens and rereads from the held record, without
            // a gap. Losing the session over and over is the bounded fallback to the gap.
            await using var lost = new ChangeJournal(Path.Combine(folder, "usn-lost-session.sqlite"));
            var lostSource = new MockNtfsSource(root);
            lostSource.Extra[7] = Path.Combine(folder, "outside-cache");
            await lost.CommitNtfsAsync(null, new(lostSource.Key, "000000000000000A", 300), [], [root]);
            await lost.ConfirmAsync(await lost.SnapshotAsync(), [root]);
            lostSource.Pages[300] = new(310, [new(91, 90, 300, 0x80000200, 0, "a.tmp")]);
            for (long start = 310; start < 400; start += 10) lostSource.Pages[start] = new((ulong)(start + 10), []);
            lostSource.Pages[400] = new(410, [new(90, 7, 400, 0x80000200, FileAttributes.Directory, "tmp")]);
            lostSource.State = new(10, 0, 410, 0);
            int lostOpens = 0;
            var lostPump = new NtfsChangePump(_ => { lostOpens++; return (lostSource, "fixture"); }, clock);
            clock.Advance(TimeSpan.FromSeconds(6)); await lostPump.PollAsync([root], lost);
            lostSource.QueryFailures = 1;
            clock.Advance(TimeSpan.FromSeconds(6)); await lostPump.PollAsync([root], lost);
            check((await lost.SnapshotAsync()).Gaps.Count == 0 && lost.ReadNtfsCursor(lostSource.Key)!.NextUsn == 410 && lostOpens == 2,
                $"a held session lost between polls is reopened and the record is still placed without a gap ({lostOpens} sessions, cursor {lost.ReadNtfsCursor(lostSource.Key)!.NextUsn})");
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
        public HashSet<ulong> Denied = [];
        public bool Inaccessible(ulong id) => Denied.Contains(id);
        public Exception? ReadException;
        public int ResolveDelayMs;
        /// <summary>When set, a resolution delay advances this clock instead of sleeping.</summary>
        public FakeClock? Clock;

        /// <summary>Calls that fail before the source answers again, as a closed pipe does.</summary>
        public int QueryFailures;
        public NtfsJournalState Query()
        {
            if (QueryFailures > 0)
            {
                QueryFailures--;
                throw new IOException("pipe closed by the service");
            }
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
                if (Clock is not null) Clock.Advance(TimeSpan.FromMilliseconds(ResolveDelayMs));
                else Thread.Sleep(ResolveDelayMs);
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

        public int Disposed;
        public void Dispose() => Disposed++;
    }
}
