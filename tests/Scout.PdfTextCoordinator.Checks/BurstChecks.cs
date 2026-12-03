using Scout.Core;

static class BurstChecks
{
    public static async Task Run(string temporary, Action<bool, string> check)
    {
        string burstRoot = Path.Combine(temporary, "initial-burst");
        Directory.CreateDirectory(burstRoot);
        string[] files = Enumerable.Range(0, 3)
            .Select(i => Path.Combine(burstRoot, $"doc-{i}.pdf"))
            .ToArray();
        foreach (string f in files)
        {
            File.WriteAllBytes(f, new byte[16]);
        }

        var store = new IndexStore(Path.Combine(burstRoot, "index.sqlite"));
        store.ConfigureAccess([burstRoot]);
        await store.UpdatePathsAsync(files, [burstRoot]);
        var docs = store.PdfTextCandidates("");

        // Mark doc-0 as having 1 page already, doc-1 unseen (45 pages), doc-2 unseen (10 pages).
        var pages = new PdfPageTextStore(store.PdfTextPath);
        pages.Commit(docs[0], 0, new(12, [new(1, "already-extracted")]), () => true);

        var reader = new BurstReader(path =>
        {
            if (path.EndsWith("doc-1.pdf", StringComparison.OrdinalIgnoreCase)) return 45;
            if (path.EndsWith("doc-2.pdf", StringComparison.OrdinalIgnoreCase)) return 10;
            return 12;
        });

        await using var coordinator = new PdfTextCoordinator(store, reader);
        var explicitBurst = await coordinator.ExtractInitialTextBurstAsync(docs, PdfTextCoordinator.InitialPageBurst, CancellationToken.None);

        check(explicitBurst.Count == 3,
            "ExtractInitialTextBurstAsync(documents) processes all eligible PDFs in one burst");
        check(pages.Progress(docs[0]) == new PdfTextProgress(12, 12),
            "ExtractInitialTextBurstAsync finishes short partial PDFs into pdf-text.sqlite");
        check(pages.Progress(docs[1]) == new PdfTextProgress(PdfTextCoordinator.InitialPageBurst, 45),
            "ExtractInitialTextBurstAsync advances unseen long PDF to InitialPageBurst (30 pages) without visual render");
        check(pages.Progress(docs[2]) == new PdfTextProgress(10, 10),
            "ExtractInitialTextBurstAsync completes short unseen PDFs in one pass");
        check(pages.Search("already-extracted", null, _ => true, default).Count == 1
            && pages.Search("burst", null, _ => true, default).Count == 3,
            "Burst-extracted PDF pages are immediately searchable via FTS in pdf-text.sqlite");

        // Second explicit call skips all docs that already reached InitialPageBurst or completion.
        int callsBefore = reader.Calls;
        var secondExplicit = await coordinator.ExtractInitialTextBurstAsync(docs, PdfTextCoordinator.InitialPageBurst, CancellationToken.None);
        check(secondExplicit.Count == 0 && reader.Calls == callsBefore,
            "ExtractInitialTextBurstAsync(documents) skips documents already at or past initial burst");

        // Continuation-based burst across unseen documents.
        string contRoot = Path.Combine(temporary, "initial-burst-cont");
        Directory.CreateDirectory(contRoot);
        string[] contFiles = Enumerable.Range(0, 4)
            .Select(i => Path.Combine(contRoot, $"cont-{i}.pdf"))
            .ToArray();
        foreach (string f in contFiles)
        {
            File.WriteAllBytes(f, new byte[16]);
        }

        var contStore = new IndexStore(Path.Combine(contRoot, "index.sqlite"));
        contStore.ConfigureAccess([contRoot]);
        await contStore.UpdatePathsAsync(contFiles, [contRoot]);
        var contReader = new BurstReader(_ => 35);
        await using var contCoordinator = new PdfTextCoordinator(contStore, contReader);
        var contResults = await contCoordinator.ExtractInitialTextBurstAsync(maxDocuments: 4, pagesPerBurst: PdfTextCoordinator.InitialPageBurst, CancellationToken.None);
        var contDocs = contStore.PdfTextCandidates("");
        var contPages = new PdfPageTextStore(contStore.PdfTextPath);
        check(contResults.Count == 4
            && contDocs.All(d => contPages.Progress(d) == new PdfTextProgress(PdfTextCoordinator.InitialPageBurst, 35)),
            "ExtractInitialTextBurstAsync(maxDocuments) advances initial 30-page bursts across 4 PDFs without visual/OCR wait");
    }

    sealed class BurstReader(Func<string, int> totalForPath) : IPdfTextBatchReader
    {
        public int Calls { get; private set; }

        public Task<PdfTextBatch> ReadAsync(PdfPageTextWorker.Request request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Calls++;
            int total = totalForPath(request.Path);
            int take = Math.Min(request.Count, Math.Max(0, total - request.FirstPage + 1));
            var pages = Enumerable.Range(request.FirstPage, take)
                .Select(p => new PdfTextPage(p, $"burst page {p}"))
                .ToArray();
            return Task.FromResult(new PdfTextBatch(total, pages));
        }
    }
}
