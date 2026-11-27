using Scout.Core;

/// <summary>A deletion is confirmed by listing the nearest existing ancestor inside the
/// root. When a whole tree was deleted (a build output, a temporary folder) the deleted
/// path's own parent is gone too; listing it threw DirectoryNotFoundException and the
/// deletion was reported unconfirmed, so the stale rows stayed and the change event was
/// retried, each time through an exception (1,328 in 284 s on a live trace).</summary>
static class MissingTreeChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        using var fixture = new Fixture();
        string deep = fixture.Write(Path.Combine("proyecto", "salida", "datos", "informe.txt"), "informe");
        string sibling = fixture.Write(Path.Combine("proyecto", "salida", "datos", "notas.txt"), "notas");
        string kept = fixture.Write("kept.txt", "kept");
        var store = new IndexStore(fixture.Database);
        store.ConfigureAccess([fixture.Root]);
        await store.IndexMetadataAsync([fixture.Root], null, CancellationToken.None);
        long Rows(string path) => fixture.Scalar($"SELECT count(*) FROM files WHERE path='{path.Replace("'", "''")}'");
        check(Rows(deep) == 1 && Rows(sibling) == 1 && Rows(kept) == 1, "Missing tree: fixture files are cataloged");

        Directory.Delete(Path.Combine(fixture.Root, "proyecto"), recursive: true);
        var receipts = await store.UpdateVerifiedPathsAsync([deep], [fixture.Root]);
        check(receipts.Single().Confirmed && Rows(deep) == 0,
            "Missing tree: a file whose whole folder tree was deleted is confirmed missing and leaves the catalog");
        await store.UpdatePathsAsync([sibling], [fixture.Root]);
        check(Rows(sibling) == 0 && Rows(kept) == 1,
            "Missing tree: a watcher event for a file of a deleted tree removes only that file");
        check(fixture.Scalar($"SELECT count(*) FROM catalog_location WHERE path='{deep.Replace("'", "''")}' AND availability='missing'") == 1,
            "Missing tree: the confirmed file keeps its identity trail as a missing location for move detection");

        // A disconnected root proves nothing about its files.
        using var offline = new Fixture();
        string away = offline.Write(Path.Combine("folder", "away.txt"), "away");
        var offlineStore = new IndexStore(offline.Database);
        offlineStore.ConfigureAccess([offline.Root]);
        await offlineStore.IndexMetadataAsync([offline.Root], null, CancellationToken.None);
        Directory.Delete(offline.Root, recursive: true);
        var unconfirmed = await offlineStore.UpdateVerifiedPathsAsync([away], [offline.Root]);
        check(!unconfirmed.Single().Confirmed && offline.Scalar($"SELECT count(*) FROM files WHERE path='{away.Replace("'", "''")}'") == 1,
            "Missing tree: when the root itself is gone nothing is confirmed missing and its rows stay");
    }
}
