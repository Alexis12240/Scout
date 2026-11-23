using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>The extraction turn first asks the change-journal queue for its newest pending
/// file. With planner statistics for a large catalog and an empty queue, SQLite chose to
/// scan every file and probe the queue per row (0.5 ms became 1.3 s per file on a real
/// catalog). The queue must stay the outer loop, read in queued order.</summary>
static class PriorityQueuePlanChecks
{
    public static async Task Run(string parent, Action<bool, string> check)
    {
        string root = Path.Combine(parent, "priority-plan-library"); Directory.CreateDirectory(root);
        for (int i = 0; i < 300; i++) File.WriteAllText(Path.Combine(root, $"n{i:D3}.txt"), "plan " + i);
        var store = new IndexStore(Path.Combine(parent, "priority-plan-index.sqlite")); store.ConfigureAccess([root]);
        await store.IndexMetadataAsync([root], null, default);
        while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 512) > 0) { }
        using var db = new SqliteConnection($"Data Source={Path.Combine(parent, "priority-plan-index.sqlite")};Pooling=False"); db.Open();
        db.CreateFunction<string, string, int>("scout_access", (_, _) => 1);
        db.CreateFunction<string, string, string, int, int>("scout_expected_version", (_, _, _, _) => 0);
        using var c = db.CreateCommand();
        c.CommandText = "ANALYZE"; c.ExecuteNonQuery();
        // The production query of IndexStore.ContinueExtractionAsync (priority branch).
        c.CommandText = """
            EXPLAIN QUERY PLAN SELECT f.path,f.body_stamp=f.stamp AND f.body_has_text=1 FROM extraction_priority p CROSS JOIN files f ON f.path=p.path LEFT JOIN catalog_extraction e ON e.path=f.path
            WHERE (f.body_stamp!=f.stamp OR f.body_version!=scout_expected_version(f.path,coalesce(e.profile,''),coalesce(e.coverage,''),f.body_has_text))
              AND NOT EXISTS(SELECT 1 FROM catalog_repair_attempt a WHERE a.path=f.path AND a.stamp=f.stamp AND a.bytes=f.bytes AND a.epoch=f.content_epoch AND a.version=scout_expected_version(f.path,coalesce(e.profile,''),coalesce(e.coverage,''),f.body_has_text))
              AND scout_access(f.path,f.root)=1
            ORDER BY p.queued DESC LIMIT 1
            """;
        var plan = new List<string>();
        using (var rows = c.ExecuteReader()) while (rows.Read()) plan.Add(rows.GetString(3));
        check(plan.Count > 0 && plan[0].Contains("extraction_priority_queued", StringComparison.Ordinal) && !plan.Any(p => p.StartsWith("SCAN f", StringComparison.Ordinal)),
            "with catalog statistics and an empty queue the priority read walks the queue by queued order instead of scanning the catalog: " + string.Join(" | ", plan));
    }
}
