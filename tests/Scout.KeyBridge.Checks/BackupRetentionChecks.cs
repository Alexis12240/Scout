using System.IO;
using System.Text.Json;
using Scout.KeyBridge;

/// <summary>Each update moves the installed helper aside as &lt;scope&gt;.previous-&lt;guid&gt;
/// (~140 MB) and nothing removed them (19 folders, 2.66 GB on a real machine). After a
/// successful install only the backup this run made is kept, as the rollback copy; other
/// backups of this user are removed, anything else in the product folder is left alone.</summary>
static class BackupRetentionChecks
{
    const string Sid = "S-1-5-21-1000-1000-1000-1001";

    public static void Run(Action<bool, string> check)
    {
        string parent = Path.Combine(Path.GetTempPath(), "ScoutBridgeRetention-" + Guid.NewGuid().ToString("N"));
        string destination = Path.Combine(parent, "SCOPE");
        Directory.CreateDirectory(destination);
        try
        {
            string Backup(string suffix, string sid, DateTime written)
            {
                string path = destination + suffix; Directory.CreateDirectory(path);
                File.WriteAllText(Path.Combine(path, "owner.json"), JsonSerializer.Serialize(new { Sid = sid, Client = @"C:\Users\u\AppData\Local\Programs\Scout\Scout.exe" }));
                File.WriteAllText(Path.Combine(path, "Scout.KeyBridge.exe"), "exe");
                Directory.SetLastWriteTimeUtc(path, written);
                return path;
            }
            var now = DateTime.UtcNow;
            string old1 = Backup(".previous-a", Sid, now.AddDays(-3));
            string old2 = Backup(".previous-b", Sid, now.AddDays(-2));
            string failed = Backup(".failed-c", Sid, now.AddDays(-1));
            string kept = Backup(".previous-d", Sid, now);
            string foreign = Backup(".previous-e", "S-1-5-21-9-9-9-9", now.AddDays(-4));
            string unrelated = Path.Combine(parent, "OTHER.previous-f"); Directory.CreateDirectory(unrelated);

            var removed = Installer.PruneBackups(destination, kept, Sid);
            check(!Directory.Exists(old1) && !Directory.Exists(old2) && !Directory.Exists(failed) && removed.Count == 3,
                $"after a successful install, earlier helper backups of this user are removed ({removed.Count})");
            check(Directory.Exists(kept) && Directory.Exists(destination), "the installed helper and the backup made by this install are kept");
            check(Directory.Exists(foreign) && Directory.Exists(unrelated), "another user's backup and another scope's folders are left alone");

            // A first install makes no backup: the newest existing one stays as the rollback copy.
            string newer = Backup(".previous-g", Sid, now.AddMinutes(1));
            var second = Installer.PruneBackups(destination, keep: null, Sid);
            check(Directory.Exists(newer) && !Directory.Exists(kept) && second.Count == 1,
                "without a backup from this install the newest earlier backup is kept");
        }
        finally
        {
            try { Directory.Delete(parent, true); } catch (IOException) { }
        }
    }
}
