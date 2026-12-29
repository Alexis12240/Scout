using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>A file that another program rewrites every half minute is not read on every write,
/// and its last version is always read.</summary>
static class ChangingFilesChecks
{
    sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public static async Task Run()
    {
        var fixture = Path.Combine(Path.GetTempPath(), "ScoutChangingFiles-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(fixture, "Documents"); Directory.CreateDirectory(root);
        int checks = 0; void Check(bool ok, string label) { if (!ok) throw new Exception(label); checks++; Console.WriteLine("PASS " + label); }
        try
        {
            var clock = new Clock(DateTimeOffset.UtcNow.AddHours(-3));
            var store = new IndexStore(Path.Combine(fixture, "index.sqlite")) { Changing = new(clock) }; store.ConfigureAccess([root]);
            var busy = Path.Combine(root, "chat.txt"); var calm = Path.Combine(root, "notes.txt");
            async Task Write(string path, string text)
            {
                File.WriteAllText(path, text); File.SetLastWriteTimeUtc(path, clock.Now.UtcDateTime);
                await store.UpdateVerifiedPathsAsync([path], [root]);
            }

            int reads = 0;
            for (int second = 0; second < 3600; second += 30)
            {
                await Write(busy, "busyword version" + second);
                reads += await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 8);
                if (second == 60) Check(reads == 3 && store.SearchContent("version60").Count == 1, "the first changes of a file are read at once, as when a document is being edited");
                clock.Now += TimeSpan.FromSeconds(30);
            }
            Check(reads is >= 12 and <= 18, $"a file rewritten 120 times in an hour is read about fifteen times, not 120 (read {reads})");
            Check(store.SearchNames("chat").Any(h => h.Path == busy), "while it waits, the file is still found by its name");

            await Write(busy, "busyword waiting");
            await Write(calm, "calmword first");
            Check(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 8) == 1 && store.SearchContent("calmword").Count == 1,
                "another file is read at once while the busy one waits");
            Check(!store.HasUnblockedExtractionPriority(), "a file that waits does not wake the reader over and over");
            Check(store.PendingExtractionDetails().Single().Reason == "still_changing", "the pending list says why the file waits");

            clock.Now += ChangingFiles.MaximumWait / 2;
            Check(store.HasUnblockedExtractionPriority() && await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 8) == 1
                && store.SearchContent("waiting").Count == 1, "once the program stops writing, the last version is read");

            clock.Now += TimeSpan.FromHours(1);
            await Write(busy, "busyword rested");
            Check(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 8) == 1 && store.SearchContent("rested").Count == 1,
                "after a calm hour the file is prompt again");
            Console.WriteLine($"{checks} changing files checks passed.");
        }
        finally { SqliteConnection.ClearAllPools(); try { Directory.Delete(fixture, true); } catch (IOException) { } }
    }
}
