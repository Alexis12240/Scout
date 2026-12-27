using Scout.Core;

static class TemporaryLeftoversChecks
{
    public static void Run(Action<bool, string> check)
    {
        string temporary = Path.Combine(Path.GetTempPath(), "leftovers-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            DateTime now = DateTime.UtcNow, old = now.AddDays(-2), started = now.AddHours(-1);
            string Id() => Guid.NewGuid().ToString("N");
            string Folder(string name, DateTime when, DateTime? inside = null)
            {
                string path = Path.Combine(temporary, name); Directory.CreateDirectory(path);
                string file = Path.Combine(path, "page.png"); File.WriteAllText(file, "a page of a document");
                File.SetLastWriteTimeUtc(file, inside ?? when); Directory.SetCreationTimeUtc(path, when); Directory.SetLastWriteTimeUtc(path, when);
                return path;
            }
            string[] gone = [.. new[] { "Scout-asr-", "Scout-pdf-text-", "Scout-pdf-preview-", "Scout-native-media-", "Scout-Update-" }.Select(p => Folder(p + Id(), old))];
            string picture = Path.Combine(temporary, "Scout-ocr-heif-" + Id() + ".png");
            File.WriteAllText(picture, "x"); File.SetCreationTimeUtc(picture, old); File.SetLastWriteTimeUtc(picture, old);
            string[] kept =
            [
                Folder("Scout-asr-" + Id(), now), Folder("Scout-asr-" + Id(), old, inside: now), Folder("Scout-Uninstall-" + Id(), old),
                Folder("Scout-asr-notes", old), Folder("Scout-asr-" + Id() + "-mine", old), Folder("Scout-" + Id(), old), Folder("Documents", old)
            ];
            string outside = Path.Combine(temporary, "outside"); Directory.CreateDirectory(outside); File.WriteAllText(Path.Combine(outside, "keep.txt"), "x");
            string link = Path.Combine(temporary, "Scout-asr-" + Id());
            bool linked = true;
            // Windows asks for a privilege to create one; the rest of the check stands without it.
            try { Directory.CreateSymbolicLink(link, outside); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { linked = false; }

            check(TemporaryLeftovers.Sweep(temporary, old.AddDays(-1), now) == 0, "nothing newer than this Scout is swept, however old");
            int removed = TemporaryLeftovers.Sweep(temporary, started, now);
            check(removed == gone.Length + 1 && !gone.Any(Directory.Exists) && !File.Exists(picture), "pieces of files and update packages left by an abrupt end are deleted");
            check(kept.All(Directory.Exists), "recent work, the uninstaller's folder and anything Scout did not name stay");
            check(File.Exists(Path.Combine(outside, "keep.txt")) && (!linked || Path.Exists(link)), "a link is never followed or deleted");
            check(TemporaryLeftovers.Sweep(Path.Combine(temporary, "missing"), started, now) == 0, "a missing temporary folder is not a failure");
        }
        finally { Directory.Delete(temporary, true); }
    }
}
