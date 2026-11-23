using Scout.Core;

/// <summary>A PDF above the size limit is recorded as Skipped at the PDF reader's
/// version (1). The optional OCR fallback, which carries the media version, never
/// runs for it. The backlog cursor must accept that record as current: otherwise
/// every turn re-reads the same oversized PDFs and reports progress, so the
/// extraction loop never idles (observed on a real profile: three PDFs over 25 MB
/// kept one core busy and every sample of the process inside the access check).</summary>
static class OversizedPdfChecks
{
    public static async Task Run(string parent, Action<bool, string> check)
    {
        string root = Path.Combine(parent, "oversized-library"); Directory.CreateDirectory(root);
        string big = Path.Combine(root, "big.pdf");
        using (var stream = new FileStream(big, FileMode.CreateNew)) stream.SetLength(ContentReader.MaxFileBytes + 1);
        string text = Path.Combine(root, "note.txt"); File.WriteAllText(text, "oversized_neighbour");
        // Native media installed: images, audio/video and the PDF OCR fallback have a media version.
        ContentReader.ConfigureMedia((_, _) => null, _ => 7);
        try
        {
            var store = new IndexStore(Path.Combine(parent, "oversized-index.sqlite")); store.ConfigureAccess([root]);
            await store.IndexMetadataAsync([root], null, default);
            int first = await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 8);
            check(first == 2, "the first turn reads the text file and records the oversized PDF as skipped");
            int second = await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 8);
            int third = await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 8);
            check(second == 0 && third == 0 && store.State().Pending == 0,
                "an oversized PDF skipped by the size limit is current: later turns find nothing to read");
        }
        finally { ContentReader.ConfigureMedia(null, null); }
    }
}
