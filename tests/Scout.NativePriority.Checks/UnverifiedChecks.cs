using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>One busy file or folder must not keep the whole catalog being reread. An hour of
/// ordinary use goes through the production coordinator, sweeping whenever it asks to.</summary>
static class UnverifiedChecks
{
    sealed class Clock : TimeProvider
    {
        long stamp = 1000; readonly DateTimeOffset epoch = DateTimeOffset.UtcNow.AddDays(-1);
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => stamp;
        public override DateTimeOffset GetUtcNow() => epoch.AddMilliseconds(stamp);
        public void Advance(TimeSpan elapsed) => stamp += (long)elapsed.TotalMilliseconds;
    }
    sealed class Quiet(string root) : INtfsChangeSource
    {
        public string Key => "unverified-volume";
        public NtfsJournalState Query() => new(10, 0, 100, 0);
        public NtfsPage Read(long start, ulong journal) => new(100, []);
        public string? Resolve(ulong id) => root;
        public void Dispose() { }
    }
    /// <summary>The real catalog, except that <see cref="Held"/> can never be confirmed, as when
    /// another program keeps the file shut.</summary>
    sealed class Backend(IndexStore store) : ICatalogBackend
    {
        public string? Held;
        public int Sweeps;
        public void ConfigureAccess(IReadOnlyList<string> roots, IReadOnlyList<string> exclusions) => store.ConfigureAccess(roots, exclusions);
        public Task ScanAsync(IReadOnlyList<string> roots, IProgress<IndexProgress>? progress, CancellationToken token) { Sweeps++; return store.IndexMetadataAsync(roots, progress, token); }
        public Task UpdatePathsAsync(IReadOnlyList<string> paths, IReadOnlyList<string> roots, CancellationToken token) => store.UpdatePathsAsync(paths, roots, token);
        public Task SeedAsync(IReadOnlyList<string> seedRoots, IReadOnlyList<string> roots, CancellationToken token) => Task.CompletedTask;
        public Task<IReadOnlyList<string>> PendingMftRootsAsync(IReadOnlyList<string> roots, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<CatalogScanEvidence>> EvidenceAsync(IReadOnlyList<string> roots, CancellationToken token) => store.ReconciliationEvidenceAsync(roots, token);
        public async Task<IReadOnlyList<CatalogPathReceipt>> UpdateVerifiedPathsAsync(IReadOnlyList<string> paths, IReadOnlyList<string> roots, CancellationToken token, IReadOnlySet<string>? contentChanges = null)
            => (await store.UpdateVerifiedPathsAsync(paths, roots, token, contentChanges)).Select(r => r.Path == Held ? r with { Confirmed = false } : r).ToArray();
    }

    public static async Task Run(string temporary, Action<bool, string> check)
    {
        string directory = Path.Combine(temporary, "unverified"), root = Path.Combine(directory, "Documents"), work = Path.Combine(root, "Work");
        Directory.CreateDirectory(work);
        string held = Path.Combine(root, "mail.pst"), report = Path.Combine(work, "report.txt");
        File.WriteAllText(held, "mail"); File.WriteAllText(report, "report 0");
        for (int i = 0; i < 20; i++) File.WriteAllText(Path.Combine(work, $"old-{i:00}.txt"), "old");
        Directory.CreateDirectory(Path.Combine(work, "Deep", "Deeper")); File.WriteAllText(Path.Combine(work, "Deep", "Deeper", "x.txt"), "x");

        var clock = new Clock();
        var store = new IndexStore(Path.Combine(directory, "catalog.sqlite")); store.ConfigureAccess([root]);
        await using var journal = new ChangeJournal(Path.Combine(directory, "changes.sqlite"));
        await journal.CommitNtfsAsync(null, new("unverified-volume", "000000000000000A", 100), [], [root]);
        await using var maintenance = new MaintenanceCoordinator(store, journal);
        var backend = new Backend(store);
        await using var catalog = new CatalogCoordinator(backend, clock: clock, discoveryDelay: () => 0, nativeChanges: new NtfsChangePump(_ => (new Quiet(root), "fixture"), clock));
        await catalog.ReconcileAsync([root], null, maintenance, nativeJournal: journal);

        // What the window does every two seconds with Scout hidden.
        async Task Pass()
        {
            clock.Advance(TimeSpan.FromSeconds(2)); await journal.FlushAsync();
            if ((await catalog.ApplyChangesAsync([root], journal)).Refresh.Reconcile) await catalog.ReconcileAsync([root], null, maintenance, nativeJournal: journal);
        }
        async Task<int> Hour(Action<int> each)
        {
            int before = backend.Sweeps;
            for (int second = 0; second < 3600; second += 2) { if (second % 30 == 0) each(second / 30); await Pass(); }
            return backend.Sweeps - before;
        }

        // A program saves through a temporary file: Windows reports the files and also their folder.
        int saving = await Hour(turn =>
        {
            string draft = Path.Combine(work, "~draft.tmp");
            File.WriteAllText(draft, "report " + turn); journal.TryRecord(root, draft);
            File.Move(draft, report, true); journal.TryRecord(root, draft); journal.TryRecord(root, report, true);
            journal.TryRecord(root, work, true);
        });
        check(saving == 0, $"a document saved 120 times in an hour asks for no sweep of every folder ({saving})");
        check((await journal.SnapshotAsync()).Events.Count == 0, "and every one of its events ends confirmed");

        backend.Held = held;
        int busy = await Hour(_ => journal.TryRecord(root, held, true));
        check(busy is >= 1 and <= 5, $"a file nobody can confirm asks for a few sweeps an hour, not one every half minute ({busy})");
        backend.Held = null;
        for (int i = 0; i < 20; i++) await Pass();
        check((await journal.SnapshotAsync()) is { Events.Count: 0, Gaps.Count: 0 }, "and it is confirmed by itself once the file is let go");

        // Nothing is lost: what is new, gone or moved in whole ends in the catalog.
        string fresh = Path.Combine(root, "Fresh"); Directory.CreateDirectory(fresh); File.WriteAllText(Path.Combine(fresh, "arrival.txt"), "a");
        journal.TryRecord(root, fresh); await Pass(); await Pass();
        check(store.SearchNames("arrival").Count == 1, "a folder that arrives with files inside is swept at once, as before");
        File.Delete(Path.Combine(work, "old-00.txt")); journal.TryRecord(root, work, true);
        var trace = new System.Text.StringBuilder();
        int sweepsBefore = backend.Sweeps;
        for (int i = 0; i < 40; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(2)); await journal.FlushAsync();
            var step = await catalog.ApplyChangesAsync([root], journal);
            bool listed = Directory.EnumerateFiles(work).Any(f => f.EndsWith("old-00.txt"));
            if (step.Refresh.Reconcile) await catalog.ReconcileAsync([root], null, maintenance, nativeJournal: journal);
            var left = await journal.SnapshotAsync();
            var proof = (await backend.EvidenceAsync([root], default)).FirstOrDefault();
            trace.AppendLine($"{i} refresh={step.Refresh.Reason}/{step.Refresh.Reconcile} sweeps={backend.Sweeps - sweepsBefore} events=[{string.Join(';', left.Events.Select(e => Path.GetFileName(e.Path)))}] gaps=[{string.Join(';', left.Gaps.Select(g => g.Reason))}] listed={listed} exists={File.Exists(Path.Combine(work, "old-00.txt"))} found={store.SearchNames("old-00").Count} scan={proof?.State}/{proof?.Errors}/{proof?.FoldersReady} health={catalog.NativeReport}");
        }
        if (store.SearchNames("old-00").Count != 0) Console.WriteLine("TRACE\n" + trace);
        check(store.SearchNames("old-00").Count == 0, "a folder whose missing file sent no event of its own is still put right");
        File.WriteAllText(Path.Combine(work, "old-01.txt"), "longer text than before"); journal.TryRecord(root, work, true); await Pass();
        check((await journal.SnapshotAsync()).Events.Any(e => e.Path == work), "a folder holding a file the catalog knows by another size is not taken as known");
    }

    public static void Rules(Action<bool, string> check)
    {
        var clock = new Clock(); var waits = new UnverifiedChanges(clock);
        check(waits.Failed("moved", true) && !waits.Failed("moved", true), "what cannot be tried again asks for its sweep at once, and only once");
        check(!waits.Failed("one", false) && !waits.Due("one"), "an unconfirmed change is not tried on every pass");
        clock.Advance(UnverifiedChanges.FirstRetry); check(waits.Due("one"), "it is tried again two seconds later");
        clock.Advance(UnverifiedChanges.Patience); check(waits.Failed("one", false), "one that stays unconfirmed for a minute asks for the sweep");
        waits.Swept(); check(waits.Due("one") && !waits.Failed("one", false), "after the sweep the same path has to wait again");
        waits.Confirmed("one"); check(waits.Due("one"), "a confirmed path is looked at as soon as it changes");
        var many = new UnverifiedChanges(clock); int asked = 0;
        for (int i = 0; i <= UnverifiedChanges.WaitingLimit; i++) if (many.Failed("file-" + i, false)) asked++;
        check(asked == 1, "too many waiting changes are handed to one sweep instead of filling the journal's page");
    }
}
