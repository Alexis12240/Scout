using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>The semantic pass refreshes the job report after every unit. With 107k jobs on
/// a real profile, grouping from the (state, updated_ms) index read every table row
/// (202 ms per unit); a covering (state, checkpoint) index answers from the index alone.</summary>
static class JobReportPlanChecks
{
    internal static void Run(Action<bool, string> check)
    {
        string directory = Path.Combine(Path.GetTempPath(), "Scout-job-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "semantic-jobs.sqlite");
            using (var jobs = new SemanticJobStore(path)) jobs.Report();
            using var db = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False"); db.Open();
            using var c = db.CreateCommand();
            c.CommandText = "EXPLAIN QUERY PLAN SELECT state,COUNT(*),SUM(checkpoint) FROM semantic_job GROUP BY state ORDER BY state";
            var plan = new List<string>();
            using (var rows = c.ExecuteReader()) while (rows.Read()) plan.Add(rows.GetString(3));
            check(plan.Any(p => p.Contains("COVERING INDEX", StringComparison.Ordinal)),
                "the per-unit job report is answered from a covering index: " + string.Join(" | ", plan));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
    }
}
