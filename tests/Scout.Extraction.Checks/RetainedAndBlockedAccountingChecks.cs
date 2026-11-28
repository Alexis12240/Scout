using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>Regression checks for the 99% extraction accounting stall:
/// retained repairs and terminal skips must drain actionable Pending to 0,
/// surface exact paths and reasons in PendingExtractionDetails, and emit
/// privacy-safe structured diagnostic events without leaking paths.</summary>
static class RetainedAndBlockedAccountingChecks
{
    public static async Task Run(string parent, Action<bool, string> check)
    {
        await CheckRetainedRepairsDrainToZeroPending(parent, check);
        await CheckBlockedFilesDoNotStallPending(parent, check);
    }

    static async Task CheckRetainedRepairsDrainToZeroPending(string parent, Action<bool, string> check)
    {
        string workspace = Path.Combine(parent, "retained-accounting");
        string root = Path.Combine(workspace, "library");
        Directory.CreateDirectory(root);
        string dbPath = Path.Combine(workspace, "index.sqlite");

        var normalPaths = new List<string>();
        for (int i = 0; i < 10; i++)
        {
            string p = Path.Combine(root, $"normal-{i:D2}.txt");
            File.WriteAllText(p, $"normal extractable content {i}");
            normalPaths.Add(p);
        }

        string retainedA = Path.Combine(root, "retained-a.html");
        string retainedB = Path.Combine(root, "retained-b.html");
        File.WriteAllText(retainedA, "<html><script>const x = 1;</script></html>");
        File.WriteAllText(retainedB, "<html><script>const y = 2;</script></html>");

        var store = new IndexStore(dbPath);
        store.ConfigureAccess([root]);
        await store.IndexMetadataAsync([root], null, default);

        // Seed retained repairs through the real coordinator path, then verify that even
        // when body_stamp != stamp alongside a matching catalog_repair_attempt row,
        // actionable Pending drains to 0 rather than sticking at 2 (99%).
        using (var db = new SqliteConnection("Data Source=" + dbPath + ";Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "UPDATE files SET body='legacy text', body_stamp=stamp, body_version=0 WHERE path IN ($a, $b)";
            cmd.Parameters.AddWithValue("$a", retainedA);
            cmd.Parameters.AddWithValue("$b", retainedB);
            cmd.ExecuteNonQuery();
        }

        while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256) > 0) { }

        check(store.RetainedRepairCount() == 2,
            "retained accounting: both empty HTML repairs are recorded in catalog_repair_attempt");

        // Reproduce the exact body_stamp != stamp + catalog_repair_attempt condition.
        using (var db = new SqliteConnection("Data Source=" + dbPath + ";Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "UPDATE files SET body='', body_stamp=-1, body_version=0 WHERE path IN ($a, $b)";
            cmd.Parameters.AddWithValue("$a", retainedA);
            cmd.Parameters.AddWithValue("$b", retainedB);
            cmd.ExecuteNonQuery();
        }

        int extraPass = await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256);
        var state = store.State();
        var details = store.StateDetails();
        check(extraPass == 0 && state == (12, 10, 0),
            $"retained accounting: State() reports actionable Pending=0 instead of sticking at 2 (got {state})");
        check(details == new ExtractionProgressState(12, 10, 0, 2, 0),
            $"retained accounting: StateDetails() reports Names=12, Ready=10, Pending=0, Retained=2, Blocked=0 (got {details})");

        var pendingItems = store.PendingExtractionDetails();
        check(pendingItems.Count == 2
            && pendingItems.Any(i => i.Path == retainedA && i.Classification == "RetainedRepair" && i.Reason == "no_text")
            && pendingItems.Any(i => i.Path == retainedB && i.Classification == "RetainedRepair" && i.Reason == "no_text"),
            "retained accounting: PendingExtractionDetails surfaces exact retained paths and reasons");

        // Changing one retained file makes only that file actionable again.
        File.WriteAllText(retainedA, "<html><p>searchable restored body</p></html>");
        await store.UpdateVerifiedPathsAsync([retainedA], [root]);
        var afterChange = store.StateDetails();
        check(afterChange.Pending == 1 && afterChange.Retained == 1,
            $"retained accounting: modifying one retained file restores Pending=1 and Retained=1 (got {afterChange})");

        while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256) > 0) { }
        var afterDrain = store.StateDetails();
        check(afterDrain == new ExtractionProgressState(12, 11, 0, 1, 0)
            && store.DocumentBody(retainedA).Contains("searchable restored body"),
            $"retained accounting: updated retained file extracts cleanly leaving Pending=0 (got {afterDrain})");

        // Ensure diagnostic events were captured in the isolated workspace without leaking paths.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        IReadOnlyList<DiagnosticEventEntry> events = [];
        while (DateTime.UtcNow < deadline)
        {
            events = DiagnosticEventLog.Recent(workspace, 32);
            if (events.Any(e => e.Transition == "retained_repair")) break;
            await Task.Delay(25);
        }
        string rawLogPath = Path.Combine(workspace, DiagnosticEventLog.FileName);
        string rawLog = File.Exists(rawLogPath) ? File.ReadAllText(rawLogPath) : "";
        check(events.Any(e => e.Transition == "retained_repair" && e.ReasonCode == "no_text")
            && !rawLog.Contains("retained-a.html", StringComparison.OrdinalIgnoreCase)
            && !rawLog.Contains(workspace, StringComparison.OrdinalIgnoreCase),
            "retained accounting: diagnostic events record retained_repair cleanly with zero path leakage");
    }

    static async Task CheckBlockedFilesDoNotStallPending(string parent, Action<bool, string> check)
    {
        string workspace = Path.Combine(parent, "blocked-accounting");
        string root = Path.Combine(workspace, "library");
        Directory.CreateDirectory(root);
        string dbPath = Path.Combine(workspace, "index.sqlite");

        for (int i = 0; i < 4; i++)
        {
            File.WriteAllText(Path.Combine(root, $"ok-{i}.txt"), $"healthy body {i}");
        }
        string offlineFile = Path.Combine(root, "offline-doc.txt");
        string missingFile = Path.Combine(root, "vanished-doc.txt");
        File.WriteAllText(offlineFile, "offline body");
        File.WriteAllText(missingFile, "vanished body");

        var store = new IndexStore(dbPath);
        store.ConfigureAccess([root]);
        await store.IndexMetadataAsync([root], null, default);

        // Simulate 1 offline location and 1 inaccessible/deleted-before-extraction file.
        using (var db = new SqliteConnection("Data Source=" + dbPath + ";Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "UPDATE catalog_location SET availability='offline' WHERE path=$p";
            cmd.Parameters.AddWithValue("$p", offlineFile);
            cmd.ExecuteNonQuery();
        }
        File.Delete(missingFile);

        while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256) > 0) { }

        var details = store.StateDetails();
        check(details == new ExtractionProgressState(6, 4, 0, 0, 2),
            $"blocked accounting: StateDetails() classifies offline + inaccessible files as Blocked=2 with Pending=0 (got {details})");

        var items = store.PendingExtractionDetails();
        check(items.Count == 2
            && items.Any(i => i.Path == offlineFile && i.Classification == "Unavailable" && i.Reason == "offline")
            && items.Any(i => i.Path == missingFile && i.Classification == "AccessDenied"),
            "blocked accounting: PendingExtractionDetails exposes exact blocked paths and reasons");

        SqliteConnection.ClearAllPools();
    }
}
