using Scout.Core;

/// <summary>The standard-user NTFS journal carries no names: the catalog supplies a
/// deleted or renamed file's last path from its NTFS id, and the folders directly inside
/// a parent so a deleted folder can be named.</summary>
static class CatalogNameChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        string file = fixture.Write(Path.Combine("proyecto", "informe.txt"), "informe");
        fixture.Write(Path.Combine("proyecto", "anidada", "dentro", "nota.txt"), "nota");
        var store = new IndexStore(fixture.Database);
        store.ConfigureAccess([fixture.Root]);
        await store.IndexMetadataAsync([fixture.Root], null, CancellationToken.None);
        using var db = fixture.Raw();
        using var c = db.CreateCommand();
        c.CommandText = "SELECT i.native_id,v.native_serial FROM catalog_location l JOIN catalog_instance i ON i.id=l.file_id JOIN catalog_volume v ON v.id=i.volume_id WHERE l.path=$p";
        c.Parameters.AddWithValue("$p", file);
        using var row = c.ExecuteReader(); row.Read();
        string native = row.GetString(0), serial = row.GetString(1);
        ulong id = Convert.ToUInt64(native[..16], 16);
        check(native[16..] == "0000000000000000" && store.CatalogPathOf(serial, id) == file,
            "a file's NTFS id leads back to its cataloged path");
        check(store.CatalogPathOf(serial, id + 1_000_003) is null && store.CatalogPathOf("0000000000000000", id) is null,
            "an unknown id or another volume names nothing");
        var folders = store.CatalogFoldersIn(Path.Combine(fixture.Root, "proyecto"), 64);
        check(folders.SequenceEqual([Path.Combine(fixture.Root, "proyecto", "anidada")], StringComparer.OrdinalIgnoreCase),
            "only the folders directly inside a parent are candidates for a deleted folder's name");
    }
}
