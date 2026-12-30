using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>Transcribing loads a large model for every file: recordings are read one at a time,
/// and wait while the computer runs from its battery. Everything else goes on.</summary>
static class TranscriptionTurnChecks
{
    public static async Task Run()
    {
        var fixture = Path.Combine(Path.GetTempPath(), "ScoutTranscriptionTurn-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(fixture, "Documents"); Directory.CreateDirectory(root);
        int checks = 0; void Check(bool ok, string label) { if (!ok) throw new Exception(label); checks++; Console.WriteLine("PASS " + label); }
        int now = 0, most = 0, read = 0;
        try
        {
            ContentReader.ConfigureMedia((path, token) =>
            {
                if (!MediaFormats.IsAudioVideo(path)) return null;
                int together = Interlocked.Increment(ref now);
                lock (fixture) most = Math.Max(most, together);
                Thread.Sleep(40); Interlocked.Increment(ref read); Interlocked.Decrement(ref now);
                return new("spokenword " + Path.GetFileNameWithoutExtension(path), "fixture", 1, ExtractionCoverage.Complete, "", []);
            }, _ => 1);
            var store = new IndexStore(Path.Combine(fixture, "index.sqlite")); store.ConfigureAccess([root]);
            for (int i = 0; i < 6; i++) File.WriteAllText(Path.Combine(root, $"a-song{i}.mp3"), "sound " + i);
            for (int i = 0; i < 3; i++) File.WriteAllText(Path.Combine(root, $"note{i}.txt"), "writtenword " + i);
            await store.IndexMetadataAsync([root], null, default);

            bool battery = true; store.TranscriptionWaits = () => battery;
            while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 16) > 0) { }
            Check(read == 0 && store.SearchContent("writtenword").Count == 3, "from the battery no recording is transcribed and written files are still read");
            Check(store.SearchNames("song3").Count == 1, "a recording that waits is still found by its name");
            var waiting = store.PendingExtractionDetails();
            Check(waiting.Count == 6 && waiting.All(p => p.Reason == "transcription_waits"), "the pending list says why the recordings wait");

            battery = false;
            while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 16) > 0) { }
            Check(read == 6 && store.SearchContent("spokenword").Count == 6, "plugged in again, all of them are read");
            Check(most == 1, $"never two at a time ({most})");
            Console.WriteLine($"{checks} transcription turn checks passed.");
        }
        finally { ContentReader.ConfigureMedia(null, null); SqliteConnection.ClearAllPools(); try { Directory.Delete(fixture, true); } catch (IOException) { } }
    }
}
