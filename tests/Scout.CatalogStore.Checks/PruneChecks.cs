using Scout.Core;

// Pruning after a sweep (seen set in SweepSeenSet). Each scenario runs with the
// in-memory set and with a spill threshold of one path, which forces the
// temporary-database representation for every root.
static class PruneChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        MembershipMatchesHashSet(check);
        int original = SweepSeenSet.DefaultSpillThreshold;
        try
        {
            foreach (int threshold in new[] { original, 1 })
            {
                SweepSeenSet.DefaultSpillThreshold = threshold;
                string mode = threshold == 1 ? "spilled" : "in memory";
                await CompleteSweepPrunesAsync(check, mode);
                await FailedDirectoryProtectsAsync(check, mode);
                await OfflineRootKeepsRowsAsync(check, mode);
            }
        }
        finally { SweepSeenSet.DefaultSpillThreshold = original; }
    }

    // Spilled membership must equal HashSet<string>(OrdinalIgnoreCase),
    // including non-ASCII case pairs and distinct strings that only differ in
    // characters the comparer does not fold.
    static void MembershipMatchesHashSet(Action<bool, string> check)
    {
        string[] alphabet = ["a", "A", "é", "É", "ß", "ẞ", "İ", "i", "I", "ı", "Σ", "σ", "ς", "😀", "\\", "_"];
        var random = new Random(1116);
        string Next() => string.Concat(Enumerable.Range(0, random.Next(1, 6)).Select(_ => alphabet[random.Next(alphabet.Length)]));
        var reference = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var spilled = new SweepSeenSet(spillThreshold: 1);
        for (int i = 0; i < 3000; i++)
        {
            string value = Next();
            reference.Add(value);
            spilled.Add(value);
        }
        int probes = 0;
        for (int i = 0; i < 5000; i++)
        {
            string value = Next();
            if (reference.Contains(value) != spilled.Contains(value)) throw new Exception("FAIL spilled membership differs for " + value);
            probes++;
        }
        check(spilled.Spilled && probes == 5000, "Prune: spilled seen set answers exactly like HashSet(OrdinalIgnoreCase)");
    }

    static async Task<(Fixture Fixture, IndexStore Store)> IndexedAsync()
    {
        var fixture = new Fixture();
        for (int i = 0; i < 60; i++) fixture.Write($"keep/file_{i:D3}.txt");
        fixture.Write("gone/old.txt");
        fixture.Write("doomed.txt");
        var store = new IndexStore(fixture.Database);
        store.ConfigureAccess([fixture.Root]);
        await store.IndexMetadataAsync([fixture.Root], null, default);
        return (fixture, store);
    }

    static async Task CompleteSweepPrunesAsync(Action<bool, string> check, string mode)
    {
        var (fixture, store) = await IndexedAsync();
        using var _ = fixture;
        File.Delete(Path.Combine(fixture.Root, "doomed.txt"));
        Directory.Delete(Path.Combine(fixture.Root, "gone"), true);
        await store.IndexMetadataAsync([fixture.Root], null, default);
        check(fixture.Scalar("SELECT count(*) FROM files") == 60
            && fixture.Scalar("SELECT count(*) FROM catalog_folders WHERE name='gone'") == 0
            && fixture.Scalar("SELECT count(*) FROM catalog_location WHERE availability='missing'") == 2
            && fixture.Scalar("SELECT count(*) FROM catalog_scan WHERE state='complete'") == 1,
            $"Prune ({mode}): a complete sweep prunes deleted files and folders only");
    }

    // A directory whose enumeration fails protects its descendants and makes the
    // sweep incomplete, so no row anywhere in the root is pruned.
    static async Task FailedDirectoryProtectsAsync(Action<bool, string> check, string mode)
    {
        using var fixture = new Fixture();
        fixture.Write("a_victim/inside.txt");
        for (int i = 0; i < 150; i++) fixture.Write($"z_bulk/file_{i:D3}.txt");
        fixture.Write("doomed.txt");
        var store = new IndexStore(fixture.Database);
        store.ConfigureAccess([fixture.Root]);
        await store.IndexMetadataAsync([fixture.Root], null, default);
        File.Delete(Path.Combine(fixture.Root, "doomed.txt"));
        string victim = Path.Combine(fixture.Root, "a_victim");
        bool removed = false;
        // z_bulk is enumerated before a_victim (stack order); remove the victim
        // after it was discovered but before its own enumeration.
        await store.IndexMetadataAsync([fixture.Root], new Inline(p =>
        {
            if (!removed && p.Current == "Comprobando cambios" && p.Scanned >= 100)
            {
                Directory.Delete(victim, true);
                removed = true;
            }
        }), default);
        check(removed && fixture.Scalar("SELECT count(*) FROM files WHERE name='inside.txt'") == 1,
            $"Prune ({mode}): a directory that fails enumeration protects its descendants");
        check(fixture.Scalar("SELECT count(*) FROM files WHERE name='doomed.txt'") == 1
            && fixture.Scalar("SELECT count(*) FROM catalog_scan WHERE state='incomplete'") == 1,
            $"Prune ({mode}): an incomplete sweep never proves deletion elsewhere");
        await store.IndexMetadataAsync([fixture.Root], null, default);
        check(fixture.Scalar("SELECT count(*) FROM files WHERE name IN ('inside.txt','doomed.txt')") == 0,
            $"Prune ({mode}): the next complete sweep prunes them");
    }

    static async Task OfflineRootKeepsRowsAsync(Action<bool, string> check, string mode)
    {
        var (fixture, store) = await IndexedAsync();
        using var _ = fixture;
        long rows = fixture.Scalar("SELECT count(*) FROM files");
        string away = fixture.Root + "-away";
        Directory.Move(fixture.Root, away);
        await store.IndexMetadataAsync([fixture.Root], null, default);
        check(fixture.Scalar("SELECT count(*) FROM files") == rows
            && fixture.Scalar("SELECT count(*) FROM catalog_location WHERE availability='offline'") == rows
            && fixture.Scalar("SELECT count(*) FROM catalog_scan WHERE state='offline'") == 1,
            $"Prune ({mode}): a lost root keeps every row and marks it offline");
        Directory.Move(away, fixture.Root);
        await store.IndexMetadataAsync([fixture.Root], null, default);
        check(fixture.Scalar("SELECT count(*) FROM catalog_location WHERE availability='available'") == rows,
            $"Prune ({mode}): the returning root restores availability without pruning");
    }
}
