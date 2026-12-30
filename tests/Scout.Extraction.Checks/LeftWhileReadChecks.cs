using Scout.Core;

/// <summary>Scout reads in the background: whoever uses the computer can still delete, move or replace the file being
/// read, and that is a change for the index, never a fault.</summary>
static class LeftWhileReadChecks
{
    public static async Task Run(string parent, Action<bool, string> check)
    {
        string root = Path.Combine(parent, "left-while-read");
        Directory.CreateDirectory(root);
        var index = new IndexStore(Path.Combine(root, "left-index.sqlite"));
        index.ConfigureAccess([root]);

        async Task<(ExtractionCommitResult? Result, Exception? Error, string Refused, ExtractionCoordinatorSnapshot End)> Read(string path, Action whileOpen)
        {
            await index.UpdatePathsAsync([path], [root]);
            var revision = index.CaptureExtractionRevision(path, 0, false)!;
            string refused = "";
            var reader = new ContentReaderSnapshot((file, token) =>
            {
                try { whileOpen(); }
                catch (Exception error) { refused = error.GetType().Name + ": " + error.Message; }
                return ContentReader.ReadDetailed(file, token);
            }, ContentReader.CurrentVersion);
            await using var coordinator = new ExtractionCoordinator(index, reader);
            ExtractionCommitResult? result = null;
            Exception? failure = null;
            try { result = await coordinator.ExtractAsync(revision).WaitAsync(TimeSpan.FromSeconds(30)); }
            catch (Exception error) { failure = error; }
            return (result, failure, refused, coordinator.Snapshot);
        }
        string New(string name, string text)
        {
            string path = Path.Combine(root, name);
            File.WriteAllText(path, text);
            return path;
        }

        string deleted = New("deleted.txt", "texto que se borra");
        var gone = await Read(deleted, () => File.Delete(deleted));
        check(gone.Refused == "" && !File.Exists(deleted), "a file can be deleted while Scout reads it " + gone.Refused);
        check(gone.Error is null && gone.Result?.State == ExtractionCommitState.RevisionChanged && gone.End.Failed == 0,
            $"and that is a change, not a fault ({gone.Result?.State}, {gone.Error?.Message})");

        string moved = New("moved.txt", "texto que se mueve"), elsewhere = Path.Combine(root, "elsewhere.txt");
        var left = await Read(moved, () => File.Move(moved, elsewhere));
        check(left.Refused == "" && File.Exists(elsewhere), "a file can be moved while Scout reads it " + left.Refused);
        check(left.Error is null && left.Result?.State == ExtractionCommitState.RevisionChanged && left.End.Failed == 0,
            $"and its old place publishes nothing ({left.Result?.State}, {left.Error?.Message})");
        var found = await Read(elsewhere, () => { });
        check(found.Result?.State == ExtractionCommitState.Published && index.DocumentBody(elsewhere).Contains("se mueve"),
            $"the moved file is read in its new place ({found.Result?.State}, {found.Error?.Message})");

        // The Windows call to put a new version in the place of the old one. A plain move over the old file is refused
        // by Windows while anyone has it open, however it was opened.
        string saved = New("saved.txt", "texto de antes"), draft = New("saved.tmp", "texto recien guardado");
        var replaced = await Read(saved, () => File.Replace(draft, saved, null));
        check(replaced.Refused == "" && File.ReadAllText(saved) == "texto recien guardado", "another program can save over the file Scout reads " + replaced.Refused);
        check(replaced.Error is null && replaced.Result?.State == ExtractionCommitState.RevisionChanged,
            $"what was read is not published as the new file ({replaced.Result?.State}, {replaced.Error?.Message})");
        var fresh = await Read(saved, () => { });
        check(fresh.Result?.State == ExtractionCommitState.Published && index.DocumentBody(saved).Contains("recien guardado"),
            $"and the new one is read next ({fresh.Result?.State}, {fresh.Error?.Message})");

        // A real fault of the disk with the file in its place is still told as one.
        string faulty = New("faulty.txt", "texto que no se puede leer");
        await index.UpdatePathsAsync([faulty], [root]);
        await using (var coordinator = new ExtractionCoordinator(index, new ContentReaderSnapshot((_, _) => throw new IOException("disk"), ContentReader.CurrentVersion)))
        {
            string told = "";
            try { await coordinator.ExtractAsync(index.CaptureExtractionRevision(faulty, 0, false)!).WaitAsync(TimeSpan.FromSeconds(30)); }
            catch (IOException error) { told = error.Message; }
            check(told == "disk" && coordinator.Snapshot.Failed == 1, "a read that fails with the file in its place is still a fault");
        }
    }
}
