namespace Scout.Core;

/// <summary>A durable scan attempt identity. Only a new, complete attempt with no
/// metadata errors can confirm an older journal generation.</summary>
public sealed record CatalogScanEvidence(string Root, string RunId, string State, int Errors,DateTimeOffset? ObservedAt=null);

public sealed partial class IndexStore
{
    public Task<IReadOnlyList<CatalogScanEvidence>> ReconciliationEvidenceAsync(
        IReadOnlyList<string> roots, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(roots);
        var selected = roots.Select(System.IO.Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return Task.Run<IReadOnlyList<CatalogScanEvidence>>(() =>
        {
            token.ThrowIfCancellationRequested();
            using var db = Open();
            using var transaction = db.BeginTransaction();
            using var command = db.CreateCommand(); command.Transaction = transaction;
            command.CommandText = """
                SELECT coalesce(r.run_id,''),s.state,s.errors,s.observed_at FROM catalog_scan s
                LEFT JOIN catalog_scan_run r ON r.root=s.root WHERE s.root=$root;
                """;
            var rootParameter = command.Parameters.AddWithValue("$root", "");
            using var registration = token.Register(command.Cancel);
            var result = new List<CatalogScanEvidence>(selected.Length);
            foreach (var root in selected)
            {
                token.ThrowIfCancellationRequested(); rootParameter.Value = root;
                using var row = command.ExecuteReader();
                if (row.Read()) result.Add(new(root, row.GetString(0), row.GetString(1), row.GetInt32(2),new DateTimeOffset(row.GetInt64(3),TimeSpan.Zero)));
            }
            transaction.Commit();
            return result;
        }, token);
    }
}
