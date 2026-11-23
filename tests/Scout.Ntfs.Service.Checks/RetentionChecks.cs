using Scout.Ntfs.Service;

/// <summary>Each Scout update publishes a new payload-&lt;id&gt; folder (~87 MB) next to the
/// previous ones and nothing ever removed them (15 folders, 1.38 GB on a real machine).
/// After a successful switch only the running payload and the one it replaced (the rollback
/// target) are kept; folders set aside as invalid, other users' folders and anything that is
/// not a payload folder are left alone.</summary>
static class RetentionChecks
{
    const string Owner = "S-1-5-21-1000-1000-1000-1001";

    public static void Run(string parent, Action<bool, string> check)
    {
        string root = Path.Combine(parent, "retention-root"); Directory.CreateDirectory(root);
        string Payload(string name, string owner, DateTime written)
        {
            string path = Path.Combine(root, name); Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, ServicePayload.ServiceExecutable), "exe");
            File.WriteAllText(Path.Combine(path, ServicePayload.OwnerFile), owner);
            File.WriteAllText(Path.Combine(path, ServicePayload.ManifestFile), "{}");
            Directory.SetLastWriteTimeUtc(path, written);
            return path;
        }
        var now = DateTime.UtcNow;
        string oldest = Payload("payload-0000000000000001", Owner, now.AddDays(-5));
        string older = Payload("payload-0000000000000002", Owner, now.AddDays(-4));
        string previous = Payload("payload-0000000000000003", Owner, now.AddDays(-3));
        string current = Payload("payload-0000000000000004", Owner, now);
        string foreign = Payload("payload-0000000000000005", "S-1-5-21-9-9-9-9", now.AddDays(-6));
        string invalid = Payload("payload-0000000000000006.invalid-abc", Owner, now.AddDays(-7));
        string unrelated = Path.Combine(root, "notes"); Directory.CreateDirectory(unrelated);

        var removed = ServicePayload.PruneSuperseded(root, current, Path.Combine(previous, ServicePayload.ServiceExecutable), Owner);
        bool Exists(string path) => Directory.Exists(path);
        check(!Exists(oldest) && !Exists(older) && removed.Count == 2,
            $"after a switch, superseded payload folders of this user are removed ({removed.Count} removed)");
        check(Exists(current) && Exists(previous), "the running payload and the rollback target are kept");
        check(Exists(foreign) && Exists(invalid) && Exists(unrelated),
            "another user's payload, a folder set aside as invalid and unrelated folders are left alone");

        // Without a previous image path in this root (first install, or a quoted path from
        // elsewhere), the newest other payload stands in as the rollback target.
        string again = Payload("payload-0000000000000007", Owner, now.AddMinutes(1));
        var second = ServicePayload.PruneSuperseded(root, again, previousImagePath: null, Owner);
        check(Exists(again) && Exists(current) && !Exists(previous) && second.Count == 1,
            "without a known previous binary the newest other payload is kept as the rollback target");
    }
}
