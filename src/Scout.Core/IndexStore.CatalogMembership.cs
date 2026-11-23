using System.Text.Json;

namespace Scout.Core;

public sealed partial class IndexStore
{
    /// <summary>The subset of <paramref name="paths"/> the catalog still holds, compared
    /// exactly as derived plans record them (the catalog's own spelling).</summary>
    internal IReadOnlySet<string> CatalogedPaths(IReadOnlyCollection<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var present = new HashSet<string>(StringComparer.Ordinal);
        if (paths.Count == 0) return present;
        using var db = Open();
        using var c = db.CreateCommand();
        c.CommandText = "SELECT path FROM files WHERE path IN (SELECT value FROM json_each($paths))";
        c.Parameters.AddWithValue("$paths", JsonSerializer.Serialize(paths));
        using var rows = c.ExecuteReader();
        while (rows.Read()) present.Add(rows.GetString(0));
        return present;
    }
}
