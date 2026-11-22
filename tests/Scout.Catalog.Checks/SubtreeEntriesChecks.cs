using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>The catalog subtree behind folder-change receipts: every cataloged descendant
/// of a folder, never a sibling that merely shares its name prefix.</summary>
static class SubtreeEntriesChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        string folder = Path.GetFullPath("catalog-subtree-" + Guid.NewGuid().ToString("N"));
        string root = Path.Combine(folder, "root"), build = Path.Combine(root, "Informes"), nested = Path.Combine(build, "sub");
        Directory.CreateDirectory(nested); Directory.CreateDirectory(Path.Combine(root, "informes2"));
        File.WriteAllText(Path.Combine(build, "a.txt"), "a");
        File.WriteAllText(Path.Combine(nested, "b.txt"), "b");
        File.WriteAllText(Path.Combine(root, "informes2", "c.txt"), "c");
        File.WriteAllText(Path.Combine(root, "informeslog.txt"), "d");
        try
        {
            var store = new IndexStore(Path.Combine(folder, "index.sqlite")); store.ConfigureAccess([root]);
            await store.IndexMetadataAsync([root], null, default);
            var entries = store.CatalogEntriesUnder(Path.Combine(root, "informes"), 16);
            var expected = new[] { Path.Combine(build, "a.txt"), Path.Combine(nested, "b.txt") };
            check(entries is not null && expected.All(p => entries.Contains(p, StringComparer.OrdinalIgnoreCase))
                && !entries.Any(p => p.Contains("informes2", StringComparison.OrdinalIgnoreCase) || p.EndsWith("informeslog.txt", StringComparison.OrdinalIgnoreCase))
                && !entries.Contains(build, StringComparer.OrdinalIgnoreCase),
                "catalog subtree lists every descendant case-insensitively and excludes the folder itself and name-prefix siblings");
            check(store.CatalogEntriesUnder(build, 1) is null, "catalog subtree above its limit returns null so the root is reconciled");
            check(store.CatalogEntriesUnder(Path.Combine(root, "missing"), 16) is { Count: 0 }, "a folder with nothing cataloged under it has an empty subtree");
            check(store.IsExcludedPath(Path.Combine(root, "obj", "x.dll"), root) && store.IsExcludedPath(Path.Combine(root, ".git", "index"), root)
                && !store.IsExcludedPath(Path.Combine(build, "a.txt"), root),
                "the journal shares the scan exclusions: build outputs and VCS metadata are excluded, ordinary folders are not");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }
}
