using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>Malformed sources (0-byte or corrupt PDF, broken DOCX) must not abort an
/// extraction turn nor spin forever in the durable graph; a real reader failure
/// keeps its attempt so the graph can dead-letter it.</summary>
static class MalformedSourceChecks
{
    public static async Task Run(string parent, Action<bool, string> check)
    {
        string root = Path.Combine(parent, "malformed-library"); Directory.CreateDirectory(root);
        // Alphabetically first so a thrown failure would strand the valid file behind them.
        string emptyPdf = Path.Combine(root, "a-empty.pdf"); File.WriteAllBytes(emptyPdf, []);
        string brokenPdf = Path.Combine(root, "b-broken.pdf"); File.WriteAllText(brokenPdf, "%PDF-1.7\nnot really a pdf body");
        string brokenDocx = Path.Combine(root, "c-broken.docx"); File.WriteAllText(brokenDocx, "PK this is not a zip archive");
        string valid = Path.Combine(root, "d-valid.txt"); File.WriteAllText(valid, "malformed_neighbour_survives");

        bool pdfContract = false;
        try { ContentReader.ReadDetailed(emptyPdf); } catch (InvalidDataException) { pdfContract = true; }
        check(pdfContract, "0-byte PDF surfaces as InvalidDataException, not a raw parser exception");

        var store = new IndexStore(Path.Combine(parent, "malformed-index.sqlite")); store.ConfigureAccess([root]);
        await store.IndexMetadataAsync([root], null, default);
        int attempted = await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 8);
        check(attempted == 4 && store.SearchContent("malformed_neighbour_survives").Single().Path == valid,
            "malformed PDF/DOCX do not abort the turn; the valid file after them is extracted");
        check(store.State().Pending == 0 && await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 8) == 0,
            "malformed sources are recorded as skipped and not re-read until they change");
        check(store.Documents().Where(d => d.Path != valid).All(d => d.ContentVersion == ContentReader.CurrentVersion(d.Path)),
            "skipped malformed sources settle at the requested extractor version");
        using (var db = new SqliteConnection($"Data Source={store.WorkGraphPath};Mode=ReadOnly;Pooling=False"))
        {
            db.Open(); using var c = db.CreateCommand();
            c.CommandText = "SELECT count(*) FROM work_node WHERE id LIKE '%/extract' AND state NOT IN ('completed','obsolete')";
            check(Convert.ToInt64(c.ExecuteScalar()) == 0, "no malformed extraction node is left cycling in the work graph");
        }

        // A non-format failure (here an I/O error from the media reader) keeps its attempt.
        string failingRoot = Path.Combine(parent, "failing-library"); Directory.CreateDirectory(failingRoot);
        string image = Path.Combine(failingRoot, "photo.png"); File.WriteAllBytes(image, [0x89, 0x50, 0x4E, 0x47]);
        ContentReader.ConfigureMedia((_, _) => throw new IOException("simulated reader failure"), _ => 7);
        try
        {
            var failing = new IndexStore(Path.Combine(parent, "failing-index.sqlite")); failing.ConfigureAccess([failingRoot]);
            await failing.IndexMetadataAsync([failingRoot], null, default);
            bool surfaced = false;
            try { await failing.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 8); } catch (IOException) { surfaced = true; }
            using var db = new SqliteConnection($"Data Source={failing.WorkGraphPath};Mode=ReadOnly;Pooling=False");
            db.Open(); using var c = db.CreateCommand();
            c.CommandText = "SELECT state,attempts,error FROM work_node WHERE id LIKE '%/extract'";
            using var row = c.ExecuteReader();
            check(surfaced && row.Read() && row.GetString(0) == "retry" && row.GetInt64(1) >= 1 && row.GetString(2).StartsWith("extraction-failed:", StringComparison.Ordinal),
                "a failed extraction keeps its attempt and backs off instead of a zero-delay yield");
        }
        finally { ContentReader.ConfigureMedia(null, null); }

        // Files waiting out a retry backoff are visited but not admitted. They must
        // still count against the turn budget, or one turn walks the whole backlog.
        string backoffRoot = Path.Combine(parent, "backoff-library"); Directory.CreateDirectory(backoffRoot);
        string[] waiting = Enumerable.Range(0, 6).Select(i => Path.Combine(backoffRoot, $"wait-{i}.png")).ToArray();
        foreach (var path in waiting) File.WriteAllBytes(path, [0x89, 0x50, 0x4E, 0x47]);
        ContentReader.ConfigureMedia((_, _) => throw new IOException("simulated reader failure"), _ => 7);
        try
        {
            var backlog = new IndexStore(Path.Combine(parent, "backoff-index.sqlite")); backlog.ConfigureAccess([backoffRoot]);
            await backlog.IndexMetadataAsync([backoffRoot], null, default);
            // Each failing turn surfaces its error and leaves the files it read in backoff.
            for (int i = 0; i < waiting.Length; i++)
                try { await backlog.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 8); } catch (IOException) { }
            using (var graph = new SqliteConnection($"Data Source={backlog.WorkGraphPath};Mode=ReadOnly;Pooling=False"))
            {
                graph.Open(); using var states = graph.CreateCommand();
                states.CommandText = "SELECT count(*) FROM work_node WHERE id LIKE '%/extract' AND state='retry'";
                check(Convert.ToInt32(states.ExecuteScalar()) == waiting.Length, "every file that failed waits for its own retry, also the ones read at the same time");
            }
            // The store that saw the failures skips them from memory. A fresh one, as after
            // restarting Scout, only knows about them by visiting each one.
            backlog = new IndexStore(backlog.DatabasePath); backlog.ConfigureAccess([backoffRoot]);
            int deferred = await backlog.ContinueExtractionAsync(TimeSpan.Zero, 64);
            using var db = new SqliteConnection($"Data Source={backlog.DatabasePath};Mode=ReadOnly;Pooling=False");
            db.Open(); using var c = db.CreateCommand();
            c.CommandText = "SELECT path FROM incremental_extraction_cursor WHERE id=1";
            check(deferred == 0 && string.Equals(c.ExecuteScalar() as string, waiting[0], StringComparison.OrdinalIgnoreCase),
                "a turn over files in retry backoff stops at its time budget instead of walking the whole backlog");
        }
        finally { ContentReader.ConfigureMedia(null, null); }

        // Cancelling a turn while it reads what the change journal queued loses none of it.
        string freshRoot = Path.Combine(parent, "fresh-library"); Directory.CreateDirectory(freshRoot);
        string[] fresh = Enumerable.Range(0, 3).Select(i => Path.Combine(freshRoot, $"fresh-{i}.png")).ToArray();
        foreach (var path in fresh) File.WriteAllBytes(path, [0x89, 0x50, 0x4E, 0x47]);
        // Several files at once on any machine, also one on battery or with few processors.
        var policy = typeof(ResourceGovernor).GetField("policyProvider", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var samePolicy = policy.GetValue(ResourceGovernor.Process);
        policy.SetValue(ResourceGovernor.Process, (Func<ResourcePolicy>)(() => new ResourcePolicy(4, 1, long.MaxValue, long.MaxValue, 0, "check")));
        using var stop = new CancellationTokenSource();
        ContentReader.ConfigureMedia((_, token) =>
        {
            stop.CancelAfter(TimeSpan.FromMilliseconds(300));
            token.WaitHandle.WaitOne(TimeSpan.FromSeconds(20));
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("the turn was never cancelled");
        }, _ => 7);
        try
        {
            var queue = new IndexStore(Path.Combine(parent, "fresh-index.sqlite")); queue.ConfigureAccess([freshRoot]);
            await queue.IndexMetadataAsync([freshRoot], null, default);
            queue.QueueExtractionPriority(fresh);
            bool cancelled = false;
            try { await queue.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 8, stop.Token); } catch (OperationCanceledException) { cancelled = true; }
            using var db = new SqliteConnection($"Data Source={queue.DatabasePath};Mode=ReadOnly;Pooling=False");
            db.Open(); using var c = db.CreateCommand();
            c.CommandText = "SELECT count(*) FROM extraction_priority";
            check(cancelled && Convert.ToInt32(c.ExecuteScalar()) == fresh.Length, "a cancelled turn returns every fresh file it was reading to the front of the queue");
        }
        finally { ContentReader.ConfigureMedia(null, null); policy.SetValue(ResourceGovernor.Process, samePolicy); }
        SqliteConnection.ClearAllPools();
    }
}
