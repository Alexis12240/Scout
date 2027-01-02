using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Scout.Core;

internal static class SearchPerformanceChecks
{
    internal static void Run(string directory, Action<bool, string> check)
    {
        CheckTranscriptReadOnlyAndSearch(directory, check);
        CheckPdfReadOnlyDeduplicationAndOrdering(directory, check);
        CheckIndexStoreReadOnlySidecarCaching(directory, check);
        CheckRankingAndDocumentNameEquivalence(check);
        CheckMultimodalSearchParity(directory, check);
        CheckParallelMultiBlockVectorSearchParity(directory, check);
        CheckSemanticTopKHeapParityAndAllocation(directory, check);
        CheckSearchNamesAndFoldersParity(directory, check);
        CheckRustSimdScoringAndParallelEquivalence(directory, check);
        CheckResourceGovernorDynamicIdleScaling(check);
        CheckRustInt8SimdAndManagedParity(check);
        CheckQuantizedSq8MmapSearchAndRescoreParity(directory, check);
        CheckNameIndexCacheParitySpeedAndInvalidation(directory, check);
        CheckSnippetsReadTogether(check);
        CheckSnapshotWithForeignVectors(directory, check);
    }

    // The snapshot reserves memory for every chunk of the profile; a vector of another dimension is still left out.
    static void CheckSnapshotWithForeignVectors(string directory, Action<bool, string> check)
    {
        string path = Path.Combine(directory, "perf-foreign-vectors.sqlite");
        static float[] Vector(int axis) { var vector = new float[256]; vector[axis] = 1; return vector; }
        var writer = new SemanticStore(path);
        for (int i = 0; i < 6; i++)
            writer.Put(new IndexedDocument(Path.Combine(directory, $"doc{i}.md"), "doc" + i, directory, 1, 1), "p", ["uno", "dos"], [Vector(i), Vector(i + 10)], 256);
        using (var db = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "UPDATE semantic_chunks SET vector=zeroblob(512) WHERE path LIKE '%doc0.md'";
            check(command.ExecuteNonQuery() == 2, "Fixture leaves two vectors of another dimension");
        }
        foreach (long budget in new[] { 256L * 1024 * 1024, 20_000L, 0L })
        {
            var store = new SemanticStore(path, budget);
            store.TryWarmSearchSnapshot("p", 256);
            for (int i = 0; i < 6; i++)
            {
                var hits = store.Search(Vector(i), "p", 256, null, CancellationToken.None);
                check(hits.All(hit => Path.GetFileName(hit.Hit.Path) != "doc0.md") && (i == 0 || Path.GetFileName(hits[0].Hit.Path) == $"doc{i}.md"),
                    $"Vectors of another dimension never answer, budget {budget}, query {i}");
            }
        }
    }

    // The previews of a page of results are read in one walk of the index. They must be the ones SQLite gives row by row,
    // and a short prefix must not be expanded again for each row.
    static void CheckSnippetsReadTogether(Action<bool, string> check)
    {
        using var db = new SqliteConnection("Data Source=:memory:");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "CREATE VIRTUAL TABLE t USING fts5(name,body,tokenize='unicode61 remove_diacritics 2')";
        command.ExecuteNonQuery();
        var random = new Random(7);
        string[] fixedWords = ["renta", "canción", "contrato.", "de", "según"];
        using (var tx = db.BeginTransaction())
        {
            command.Transaction = tx;
            command.CommandText = "INSERT INTO t(name,body) VALUES($n,$b)";
            command.Parameters.Add("$n", SqliteType.Text);
            command.Parameters.Add("$b", SqliteType.Text);
            for (int i = 0; i < 1500; i++)
            {
                var words = Enumerable.Range(0, 20 + random.Next(300)).Select(_ => random.Next(3) == 0
                    ? "co" + random.Next(9000).ToString("x", CultureInfo.InvariantCulture)
                    : fixedWords[random.Next(fixedWords.Length)]);
                command.Parameters["$n"].Value = "co nombre " + i;
                command.Parameters["$b"].Value = string.Join(' ', words);
                command.ExecuteNonQuery();
            }
            tx.Commit();
        }

        double together = 0, separate = 0;
        foreach (string expression in new[] { "body : (\"co\"*)", "body : (\"cancion\"* AND \"co\"*)", "body : \"canción contrato\"", "body : (\"renta\"* OR \"nada\"*)" })
        {
            using var ranked = db.CreateCommand();
            ranked.CommandText = "SELECT rowid FROM t WHERE t MATCH $q ORDER BY bm25(t),rowid LIMIT 100";
            ranked.Parameters.AddWithValue("$q", expression);
            var rows = new List<long>();
            using (var reader = ranked.ExecuteReader())
                while (reader.Read()) rows.Add(reader.GetInt64(0));

            var watch = Stopwatch.StartNew();
            var actual = FtsSnippets.Read(db, "t", 1, expression, rows, CancellationToken.None);
            together += watch.Elapsed.TotalMilliseconds;
            using var single = db.CreateCommand();
            single.CommandText = "SELECT snippet(t,1,'[',']',' … ',40) FROM t WHERE rowid=$id AND t MATCH $q";
            single.Parameters.AddWithValue("$q", expression);
            single.Parameters.AddWithValue("$id", 0L);
            watch.Restart();
            var expected = new Dictionary<long, string>();
            foreach (long row in rows)
            {
                single.Parameters["$id"].Value = row;
                expected[row] = (string)single.ExecuteScalar()!;
            }
            separate += watch.Elapsed.TotalMilliseconds;
            check(rows.Count == 100 && actual.Count == 100 && rows.All(row => actual[row] == expected[row]),
                "Previews read together match the ones SQLite gives row by row: " + expression);
        }
        Console.WriteLine($"Snippets together {together:F0} ms, row by row {separate:F0} ms");
        check(together * 3 < separate, "A page of previews does not expand a short prefix once per row");
        check(FtsSnippets.Read(db, "t", 1, "body : (\"co\"*)", [], CancellationToken.None).Count == 0, "No admitted rows need no preview query");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        bool stopped = false;
        try { FtsSnippets.Read(db, "t", 1, "body : (\"co\"*)", [1], cancelled.Token); }
        catch (OperationCanceledException) { stopped = true; }
        check(stopped, "A cancelled query does not read previews");
    }

    static byte[] HashFile(string path) => SHA256.HashData(File.ReadAllBytes(path));

    static void SetJournalDelete(string database)
    {
        using var db = new SqliteConnection($"Data Source={database};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=DELETE";
        command.ExecuteScalar();
    }

    static void CheckTranscriptReadOnlyAndSearch(string directory, Action<bool, string> check)
    {
        string dbPath = Path.Combine(directory, "perf-transcripts.sqlite");
        var writer = new TranscriptStore(dbPath);
        var doc1 = new IndexedDocument(Path.Combine(directory, "reunion.wav"), "reunion.wav", directory, 10, 500);
        var doc2 = new IndexedDocument(Path.Combine(directory, "clase.wav"), "clase.wav", directory, 20, 600);

        // Segment 0 matches 1 term ("información"); segment 1 matches both terms ("información", "técnica");
        // segment 2 also matches both terms to verify tie-breaking chooses the first max-scoring segment.
        const string text1 = "intro información general luego información técnica avanzada y otra información técnica final";
        int seg0Start = text1.IndexOf("intro", StringComparison.Ordinal);
        int seg0Len = "intro información general".Length;
        int seg1Start = text1.IndexOf("luego", StringComparison.Ordinal);
        int seg1Len = "luego información técnica avanzada".Length;
        int seg2Start = text1.IndexOf("y otra", StringComparison.Ordinal);
        int seg2Len = "y otra información técnica final".Length;

        writer.Put(doc1, "speech", 0, 12, new(text1,
        [
            new("transcript", seg0Start, seg0Len, StartSeconds: 0, EndSeconds: 4),
            new("transcript", seg1Start, seg1Len, StartSeconds: 4, EndSeconds: 8),
            new("transcript", seg2Start, seg2Len, StartSeconds: 8, EndSeconds: 12),
            new("transcript", -1, 5, StartSeconds: 99, EndSeconds: 100)
        ]), () => true);

        const string text2 = "resumen de canción sobre física cuántica";
        writer.Put(doc2, "speech", 0, 6, new(text2,
        [
            new("transcript", 0, text2.Length, StartSeconds: 0, EndSeconds: 6)
        ]), () => true);

        var writerHits = writer.Search("informacion tecnica", p => p == doc1.Path ? doc1 : null, CancellationToken.None);

        SetJournalDelete(dbPath);
        byte[] hashBefore = HashFile(dbPath);

        var readOnlyStore = new TranscriptStore(dbPath, readOnly: true);
        var accentlessHits = readOnlyStore.Search("informacion tecnica", p => p == doc1.Path ? doc1 : null, CancellationToken.None);

        check(
            accentlessHits.Count == 1
            && accentlessHits.SequenceEqual(writerHits)
            && accentlessHits[0].Media is { StartSeconds: 4, EndSeconds: 8 }
            && accentlessHits[0].Preview == "luego información técnica avanzada",
            "TranscriptStore readOnly searches diacritic-insensitively and selects first max-scoring segment");

        var songHits = readOnlyStore.Search("cancion cuantica", p => p == doc2.Path ? doc2 : null, CancellationToken.None);
        check(
            songHits.Count == 1 && songHits[0].Path == doc2.Path,
            "TranscriptStore new FTS tokenizer normalizes diacritics for speech queries");

        byte[] hashAfter = HashFile(dbPath);
        check(
            hashBefore.SequenceEqual(hashAfter) && !File.Exists(dbPath + "-wal"),
            "TranscriptStore(readOnly: true) performs zero writes or WAL creation during Search");

        bool readOnlyRejected = false;
        try
        {
            readOnlyStore.Put(doc1, "speech", 20, 25, new("nuevo", []), () => true);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 8)
        {
            readOnlyRejected = true;
        }
        check(readOnlyRejected, "TranscriptStore(readOnly: true) rejects write operations at SQLite boundary");
    }

    static void CheckPdfReadOnlyDeduplicationAndOrdering(string directory, Action<bool, string> check)
    {
        string dbPath = Path.Combine(directory, "perf-pdf.sqlite");
        var writer = new PdfPageTextStore(dbPath);

        IndexedDocument MakeDoc(string name, long stamp = 1)
            => new(Path.Combine(directory, name), name, directory, stamp, 1024);

        var deniedHigh = MakeDoc("denied-high.pdf");
        var deniedPages = Enumerable.Range(1, 10)
            .Select(p => new PdfTextPage(p, "alpha beta gamma alpha beta gamma exacto"))
            .ToArray();
        writer.Commit(deniedHigh, 0, new(10, deniedPages), () => true);

        var multiPage = MakeDoc("multi-page.pdf");
        var multiPages = new List<PdfTextPage>
        {
            new(1, "alpha context"),
            new(2, "alpha sep beta sep alpha sep beta"),
            new(3, "beta context")
        };
        for (int p = 4; p <= 12; p++)
        {
            multiPages.Add(new(p, "alpha token filler"));
        }
        writer.Commit(multiPage, 0, new(12, multiPages), () => true);

        var exactDoc = MakeDoc("exact-phrase.pdf");
        writer.Commit(exactDoc, 0, new(1, [new(1, "esto contiene alpha beta en frase exacta")]), () => true);

        var tokenHigh = MakeDoc("token-high.pdf");
        writer.Commit(tokenHigh, 0, new(1, [new(1, "alpha sep beta alpha sep beta alpha sep beta alpha sep beta")]), () => true);

        var tokenLow = MakeDoc("token-low.pdf");
        writer.Commit(tokenLow, 0, new(1, [new(1, "alpha filler one two three four five six seven eight beta")]), () => true);

        var ocrOnly = MakeDoc("ocr-only.pdf");
        writer.Commit(ocrOnly, 0, new(1, [new(1, "sin coincidencia nativa", NeedsOcr: true)]), () => true);
        writer.SaveOcr(ocrOnly, 1, new PdfPageOcr("texto ocr con alpha beta detectado", [new("pdf_ocr", 14, 10, 1, Region: new MediaRegion(10, 20, 100, 20, 800, 600))], "ocr-v1"), () => true);

        var writerHits = writer.Search("alpha beta", directory, d => !d.Path.Equals(deniedHigh.Path, StringComparison.OrdinalIgnoreCase), CancellationToken.None, limit: 4);

        SetJournalDelete(dbPath);
        byte[] hashBefore = HashFile(dbPath);

        var readOnlyStore = new PdfPageTextStore(dbPath, readOnly: true);
        var validationCalls = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        bool Filter(IndexedDocument doc)
        {
            validationCalls[doc.Path] = validationCalls.GetValueOrDefault(doc.Path) + 1;
            return !doc.Path.Equals(deniedHigh.Path, StringComparison.OrdinalIgnoreCase);
        }

        var readOnlyHits = readOnlyStore.Search("alpha beta", directory, Filter, CancellationToken.None, limit: 4);

        check(
            readOnlyHits.Count == 4
            && readOnlyHits.Select(h => (h.Path, h.Preview, h.PhraseMatch, h.Media)).SequenceEqual(
                writerHits.Select(h => (h.Path, h.Preview, h.PhraseMatch, h.Media))),
            "PdfPageTextStore(readOnly: true) produces identical snippets, phrase flags, and ordering as writable store");

        check(
            readOnlyHits[0].Path == exactDoc.Path
            && readOnlyHits[0].PhraseMatch
            && readOnlyHits.Select(h => h.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 4
            && !readOnlyHits.Any(h => h.Path == deniedHigh.Path),
            "PdfPageTextStore.Search ranks phrase first, deduplicates multi-page hits, and skips denied docs without starving limit");

        check(
            validationCalls[deniedHigh.Path] == 1,
            "PdfPageTextStore.Search caches rejected paths so multi-page stale/denied PDFs are checked once");

        var withOcr = readOnlyStore.Search("alpha beta", directory, Filter, CancellationToken.None, limit: 10);
        check(
            withOcr.Any(h => h.Path == ocrOnly.Path && h.Media is { Channel: "pdf_ocr", Page: 1 })
            && withOcr.Select(h => h.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() == withOcr.Count,
            "PdfPageTextStore.Search includes OCR hits within budget without duplicating native text paths");

        byte[] hashAfter = HashFile(dbPath);
        check(
            hashBefore.SequenceEqual(hashAfter) && !File.Exists(dbPath + "-wal"),
            "PdfPageTextStore(readOnly: true) performs zero writes or WAL creation during Search");
    }

    static void CheckIndexStoreReadOnlySidecarCaching(string directory, Action<bool, string> check)
    {
        string folder = Path.Combine(directory, "index-sidecars");
        Directory.CreateDirectory(folder);
        string indexPath = Path.Combine(folder, "index.sqlite");
        string pdfFile = Path.Combine(folder, "manual.pdf");
        string audioFile = Path.Combine(folder, "audio.wav");
        File.WriteAllText(pdfFile, "pdf placeholder");
        File.WriteAllText(audioFile, "wav placeholder");

        var index = new IndexStore(indexPath);
        index.ConfigureAccess([folder]);
        index.UpdatePathsAsync([pdfFile, audioFile], [folder]).GetAwaiter().GetResult();

        var docs = index.MediaDocuments().ToDictionary(d => d.Title, StringComparer.OrdinalIgnoreCase);
        var pdfDoc = docs["manual.pdf"];
        var audioDoc = docs["audio.wav"];

        var pdfStore = new PdfPageTextStore(index.PdfTextPath);
        pdfStore.Commit(pdfDoc, 0, new(1, [new(1, "protocolo estelar verificado")]), () => index.IsMediaCurrent(pdfDoc));

        string transcriptPath = Path.Combine(Path.GetDirectoryName(index.WorkGraphPath)!, "transcripts.sqlite");
        var transcriptStore = new TranscriptStore(transcriptPath);
        const string speechText = "grabación del protocolo estelar confirmada";
        transcriptStore.Put(audioDoc, "speech", 0, 5, new(speechText, [new("transcript", 0, speechText.Length, 0, 5)]), () => index.IsMediaCurrent(audioDoc));

        SetJournalDelete(index.PdfTextPath);
        SetJournalDelete(transcriptPath);
        byte[] pdfHash = HashFile(index.PdfTextPath);
        byte[] transcriptHash = HashFile(transcriptPath);

        for (int i = 0; i < 5; i++)
        {
            var hits = index.SearchContent("protocolo estelar");
            check(
                hits.Any(h => h.Path == pdfFile) && hits.Any(h => h.Path == audioFile),
                $"IndexStore.SearchContent pass {i + 1} finds current PDF and transcript sidecar results");
        }

        check(
            pdfHash.SequenceEqual(HashFile(index.PdfTextPath))
            && transcriptHash.SequenceEqual(HashFile(transcriptPath))
            && !File.Exists(index.PdfTextPath + "-wal")
            && !File.Exists(transcriptPath + "-wal"),
            "Repeated IndexStore.SearchContent queries use read-only sidecars with zero DDL or journal writes");
    }

    static void CheckRankingAndDocumentNameEquivalence(Action<bool, string> check)
    {
        var titles = new[]
        {
            "", "a", "MATLAB", "MATLAB R2025b", "Activate MATLAB R2025b", "Deactivate MATLAB R2025b",
            "Configuración de pantalla", "Gestión de favoritos", "Bloquear equipo", "VisualizeQueue",
            "Copiar ruta", "Efectos de transparencia y animaciones", "sample_v01.002.pdf",
            "sample_REV00.pdf", "sample_revision02.md", "nebula_documentation.txt", "doc_v1_rev2.txt",
            "foo - v1 _ bar.txt", "_v1_a.md", "sensor_32.c", ".gitignore", "___",
            "informe_técnico_año_2026_versión_03.04.docx",
            new string('x', 320) + "_v12.pdf"
        };
        var queries = new[]
        {
            "", "   ", "a", "matlab", "matl", "que", "alize", "que significa scout",
            "configuracion", "pantalla config", "ruta copiar", "ru cop", "tras", "trans",
            "sample", "sample_v01.002.pdf", "nebula", "foo bar", "tecnico ano",
            "one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen seventeen eighteen",
            "!!!", "32", "v1"
        };
        var aliasesList = new[] { "", "restart reboot", "settings configuracion", "documentation release notes", "ver más opciones" };

        int comparisons = 0;
        foreach (var title in titles)
        {
            foreach (var query in queries)
            {
                foreach (var aliases in aliasesList)
                {
                    foreach (int uses in new[] { 0, 5, 25 })
                    {
                        int actual = Ranking.Score(title, query, uses, aliases);
                        int expected = LegacyRankingOracle.Score(title, query, uses, aliases);
                        if (actual != expected)
                        {
                            throw new Exception($"Ranking.Score mismatch for title='{title}', query='{query}', uses={uses}, aliases='{aliases}': actual={actual}, expected={expected}");
                        }
                        comparisons++;
                    }
                }

                int docActual = DocumentNameRanking.Score(title, query);
                int docExpected = LegacyRankingOracle.DocumentScore(title, query);
                if (docActual != docExpected)
                {
                    throw new Exception($"DocumentNameRanking.Score mismatch for title='{title}', query='{query}': actual={docActual}, expected={docExpected}");
                }

                bool exactActual = DocumentNameRanking.Exact(title, query);
                bool exactExpected = LegacyRankingOracle.DocumentExact(title, query);
                if (exactActual != exactExpected)
                {
                    throw new Exception($"DocumentNameRanking.Exact mismatch for title='{title}', query='{query}'");
                }
            }

            string famActual = DocumentNameRanking.Family(title);
            string famExpected = LegacyRankingOracle.DocumentFamily(title);
            if (famActual != famExpected)
            {
                throw new Exception($"DocumentNameRanking.Family mismatch for title='{title}': actual='{famActual}', expected='{famExpected}'");
            }

            string? verActual = DocumentNameRanking.Version(title);
            string? verExpected = LegacyRankingOracle.DocumentVersion(title);
            if (verActual != verExpected)
            {
                throw new Exception($"DocumentNameRanking.Version mismatch for title='{title}': actual='{verActual}', expected='{verExpected}'");
            }
        }
        check(true, $"Ranking and DocumentNameRanking match legacy regex oracle across {comparisons} combinations");

        // Verify hot-path Scoring + Family eliminates regex/token-array heap bloat vs legacy regex oracle.
        _ = Ranking.Score("Efectos de transparencia y animaciones", "tras");
        _ = DocumentNameRanking.Family("nebula_protocol_v02.h");
        _ = LegacyRankingOracle.Score("Efectos de transparencia y animaciones", "tras");
        _ = LegacyRankingOracle.DocumentFamily("nebula_protocol_v02.h");

        long beforeLegacy = GC.GetAllocatedBytesForCurrentThread();
        long legacySum = 0;
        for (int i = 0; i < 1000; i++)
        {
            legacySum += LegacyRankingOracle.Score("Efectos de transparencia y animaciones", "tras");
            legacySum += LegacyRankingOracle.DocumentFamily("nebula_protocol_v02.h").Length;
        }
        long legacyAllocated = GC.GetAllocatedBytesForCurrentThread() - beforeLegacy;

        long beforeBytes = GC.GetAllocatedBytesForCurrentThread();
        long sum = 0;
        for (int i = 0; i < 1000; i++)
        {
            sum += Ranking.Score("Efectos de transparencia y animaciones", "tras");
            sum += DocumentNameRanking.Family("nebula_protocol_v02.h").Length;
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - beforeBytes;
        check(sum == legacySum && allocated * 4 <= legacyAllocated, $"Hot-path Ranking.Score + Family reduces allocations vs regex ({allocated} B vs {legacyAllocated} B for 2000 calls)");
    }

    static void CheckMultimodalSearchParity(string directory, Action<bool, string> check)
    {
        string dbPath = Path.Combine(directory, "perf-multimodal.sqlite");
        var store = new MultimodalStore(dbPath);
        const string profile = "mm-parity";

        float[] Vec(float x, float y)
        {
            var v = new float[256];
            v[0] = x;
            v[1] = y;
            return v;
        }

        var docPdf = new MediaDocumentState(Path.Combine(directory, "a.pdf"), "a.pdf", directory, 1, 100, profile, "complete", "ok", 2);
        var docImg = new MediaDocumentState(Path.Combine(directory, "b.jpg"), "b.jpg", directory, 2, 200, profile, "complete", "ok", 3);
        var docAudio = new MediaDocumentState(Path.Combine(directory, "c.wav"), "c.wav", directory, 3, 300, profile, "complete", "ok", 4);

        store.Publish(docPdf, [new("p1", "pdf_text", 1, null, null, Vec(0.6f, 0.8f))], () => true);
        store.Publish(docImg, [new("img", "image_visual", null, null, null, Vec(0.9f, 0.43589f))], () => true);
        store.Publish(docAudio, [new("aud", "audio_native", null, 1.5, 4.5, Vec(0.8f, 0.6f))], () => true);

        var all = store.Search(Vec(1, 0), profile, directory, _ => true, CancellationToken.None, limit: 10);
        var textPref = store.Search(Vec(1, 0), profile, directory, _ => true, CancellationToken.None, textQuery: Vec(0, 1), limit: 10);
        var audio = store.Search(Vec(1, 0), profile, directory, _ => true, CancellationToken.None, audioOnly: true, limit: 10);

        check(
            all.Count == 3
            && all[0].Hit.Path == docImg.Path
            && textPref.Count == 3
            && textPref.Single(h => h.Hit.Path == docPdf.Path).Score > 0.79f
            && audio.Single().Hit.Path == docAudio.Path
            && audio.Single().Hit.Media is { Channel: "audio_native", StartSeconds: 1.5, EndSeconds: 4.5 },
            "MultimodalStore.Search deferred metadata fetch preserves exact scoring, textQuery routing, and audioOnly filter");

        // Exercise batched details lookup with admission denials and multi-batch replenishment.
        for (int i = 0; i < 20; i++)
        {
            var mediaDoc = new MediaDocumentState(Path.Combine(directory, $"batch-{i:D2}.jpg"), $"batch-{i:D2}.jpg", directory, 10 + i, 500 + i, profile, "complete", "ok", 1);
            float x = 0.5f + i * 0.02f;
            float y = MathF.Sqrt(MathF.Max(0.0001f, 1f - x * x));
            store.Publish(mediaDoc, [new($"k-{i}", "image_visual", null, null, null, Vec(x, y))], () => true);
        }
        int admitChecks = 0;
        var deniedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(directory, "batch-19.jpg"),
            Path.Combine(directory, "batch-18.jpg"),
            docImg.Path
        };
        var batchedMedia = store.Search(Vec(1, 0), profile, directory, d => { admitChecks++; return !deniedSet.Contains(d.Path); }, CancellationToken.None, limit: 5);
        check(
            batchedMedia.Count == 5
            && batchedMedia.All(h => !deniedSet.Contains(h.Hit.Path))
            && admitChecks <= 8
            && batchedMedia.Zip(batchedMedia.Skip(1)).All(pair => pair.First.Score >= pair.Second.Score),
            "MultimodalStore.Search batched details lookup replenishes after denials without over-checking canAdmit");
    }

    static void CheckParallelMultiBlockVectorSearchParity(string directory, Action<bool, string> check)
    {
        // >8,192 chunks span >=3 VectorBlocks (BlockRows = 4096) so Parallel.ForEach runs,
        // and >250 documents exercise multi-batch details lookup (DetailsBatchSize = 250).
        string dbPath = Path.Combine(directory, "perf-parallel-blocks.sqlite");
        const string profile = "parallel-parity";
        const int dim = 16;
        const int docCount = 280;
        const int chunksPerDoc = 32; // 8,960 chunks -> 3 blocks

        var random = new Random(20261121);
        float[] MakeVector() => SemanticMath.Normalize(Enumerable.Range(0, dim).Select(_ => (float)(random.NextDouble() * 2 - 1)).ToArray(), dim);
        var query = MakeVector();

        // Populate directly in one transaction so fixture setup takes <50 ms.
        var cached = new SemanticStore(dbPath, searchCacheBytes: 64L * 1024 * 1024);
        using (var db = new SqliteConnection($"Data Source={dbPath}"))
        {
            db.Open();
            using var tx = db.BeginTransaction();
            using var docCmd = db.CreateCommand();
            docCmd.Transaction = tx;
            docCmd.CommandText = "INSERT INTO semantic_documents VALUES($p,$t,$r,$s,$prof)";
            docCmd.Parameters.Add("$p", SqliteType.Text);
            docCmd.Parameters.Add("$t", SqliteType.Text);
            docCmd.Parameters.Add("$r", SqliteType.Text);
            docCmd.Parameters.Add("$s", SqliteType.Text);
            docCmd.Parameters.AddWithValue("$prof", profile);
            docCmd.Prepare();

            using var chunkCmd = db.CreateCommand();
            chunkCmd.Transaction = tx;
            chunkCmd.CommandText = "INSERT INTO semantic_chunks VALUES($p,$o,$text,$v)";
            chunkCmd.Parameters.Add("$p", SqliteType.Text);
            chunkCmd.Parameters.Add("$o", SqliteType.Integer);
            chunkCmd.Parameters.Add("$text", SqliteType.Text);
            chunkCmd.Parameters.Add("$v", SqliteType.Blob);
            chunkCmd.Prepare();

            var tiedVector = (float[])query.Clone();
            var raw = new byte[dim * sizeof(float)];
            for (int d = 0; d < docCount; d++)
            {
                string title = $"doc-{d:D3}.txt";
                string path = Path.Combine(directory, title);
                docCmd.Parameters["$p"].Value = path;
                docCmd.Parameters["$t"].Value = title;
                docCmd.Parameters["$r"].Value = directory;
                docCmd.Parameters["$s"].Value = "1:10:" + title + ":" + directory;
                docCmd.ExecuteNonQuery();

                for (int o = 0; o < chunksPerDoc; o++)
                {
                    // Place tied scores across ordinals on several documents to test deterministic tie-breaking.
                    var vec = (d is 5 or 140 or 275 && o is 3 or 29) ? tiedVector : MakeVector();
                    Buffer.BlockCopy(vec, 0, raw, 0, raw.Length);
                    chunkCmd.Parameters["$p"].Value = path;
                    chunkCmd.Parameters["$o"].Value = o;
                    chunkCmd.Parameters["$text"].Value = $"doc-{d:D3}-chunk-{o:D2}";
                    chunkCmd.Parameters["$v"].Value = raw;
                    chunkCmd.ExecuteNonQuery();
                }
            }
            tx.Commit();
        }

        var streaming = new SemanticStore(dbPath, searchCacheBytes: 0);
        var parallelAll = cached.Search(query, profile, dim, directory, CancellationToken.None, limit: 280);
        var streamAll = streaming.Search(query, profile, dim, directory, CancellationToken.None, limit: 280);
        var parallelRepeat = cached.Search(query, profile, dim, directory, CancellationToken.None, limit: 280);

        check(
            parallelAll.Count == docCount
            && parallelAll.SequenceEqual(streamAll)
            && parallelAll.SequenceEqual(parallelRepeat)
            && parallelAll[0].Hit.Preview == "doc-005-chunk-03"
            && parallelAll[1].Hit.Preview == "doc-140-chunk-03"
            && parallelAll[2].Hit.Preview == "doc-275-chunk-03",
            "Parallel multi-block SemanticStore.Search matches streaming SQLite bit-for-bit including ties and >250 batched details");

        var deniedTop = parallelAll.Take(35).Select(h => h.Hit.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int parallelAdmits = 0, streamAdmits = 0;
        var parallelFiltered = cached.Search(query, profile, dim, directory, CancellationToken.None, limit: 25,
            canAdmit: p => { parallelAdmits++; return !deniedTop.Contains(p); });
        var streamFiltered = streaming.Search(query, profile, dim, directory, CancellationToken.None, limit: 25,
            canAdmit: p => { streamAdmits++; return !deniedTop.Contains(p); });

        check(
            parallelFiltered.Count == 25
            && parallelFiltered.SequenceEqual(streamFiltered)
            && parallelAdmits == streamAdmits
            && parallelAdmits == 60,
            "Parallel SemanticStore.Search with canAdmit denials matches streaming admission count and batched details");
    }

    static void CheckSemanticTopKHeapParityAndAllocation(string directory, Action<bool, string> check)
    {
        string dbPath = Path.Combine(directory, "perf-topk-heap.sqlite");
        const string profile = "topk-heap";
        const int dim = 32;
        const int docCount = 1000;
        const int chunksPerDoc = 5; // 5,000 chunks -> 2 blocks

        var random = new Random(20261128);
        float[] MakeVector() => SemanticMath.Normalize(Enumerable.Range(0, dim).Select(_ => (float)(random.NextDouble() * 2 - 1)).ToArray(), dim);
        var query = MakeVector();

        var cached = new SemanticStore(dbPath, searchCacheBytes: 64L * 1024 * 1024);
        using (var db = new SqliteConnection($"Data Source={dbPath}"))
        {
            db.Open();
            using var tx = db.BeginTransaction();
            using var docCmd = db.CreateCommand();
            docCmd.Transaction = tx;
            docCmd.CommandText = "INSERT INTO semantic_documents VALUES($p,$t,$r,$s,$prof)";
            docCmd.Parameters.Add("$p", SqliteType.Text);
            docCmd.Parameters.Add("$t", SqliteType.Text);
            docCmd.Parameters.Add("$r", SqliteType.Text);
            docCmd.Parameters.Add("$s", SqliteType.Text);
            docCmd.Parameters.AddWithValue("$prof", profile);
            docCmd.Prepare();

            using var chunkCmd = db.CreateCommand();
            chunkCmd.Transaction = tx;
            chunkCmd.CommandText = "INSERT INTO semantic_chunks VALUES($p,$o,$text,$v)";
            chunkCmd.Parameters.Add("$p", SqliteType.Text);
            chunkCmd.Parameters.Add("$o", SqliteType.Integer);
            chunkCmd.Parameters.Add("$text", SqliteType.Text);
            chunkCmd.Parameters.Add("$v", SqliteType.Blob);
            chunkCmd.Prepare();

            var raw = new byte[dim * sizeof(float)];
            var tied = (float[])query.Clone();
            for (int d = 0; d < docCount; d++)
            {
                string title = $"item-{d:D4}.txt";
                string path = Path.Combine(directory, title);
                docCmd.Parameters["$p"].Value = path;
                docCmd.Parameters["$t"].Value = title;
                docCmd.Parameters["$r"].Value = directory;
                docCmd.Parameters["$s"].Value = "1:10:" + title + ":" + directory;
                docCmd.ExecuteNonQuery();

                for (int o = 0; o < chunksPerDoc; o++)
                {
                    var vec = (d is 10 or 500 or 990 && o == 2) ? tied : MakeVector();
                    Buffer.BlockCopy(vec, 0, raw, 0, raw.Length);
                    chunkCmd.Parameters["$p"].Value = path;
                    chunkCmd.Parameters["$o"].Value = o;
                    chunkCmd.Parameters["$text"].Value = $"item-{d:D4}-c{o}";
                    chunkCmd.Parameters["$v"].Value = raw;
                    chunkCmd.ExecuteNonQuery();
                }
            }
            tx.Commit();
        }

        var streaming = new SemanticStore(dbPath, searchCacheBytes: 0);
        var top20 = cached.Search(query, profile, dim, directory, CancellationToken.None, limit: 20);
        var stream20 = streaming.Search(query, profile, dim, directory, CancellationToken.None, limit: 20);
        var top100 = cached.Search(query, profile, dim, directory, CancellationToken.None, limit: 100);
        var stream100 = streaming.Search(query, profile, dim, directory, CancellationToken.None, limit: 100);

        check(
            top20.Count == 20
            && top20.SequenceEqual(stream20)
            && top100.Count == 100
            && top100.SequenceEqual(stream100)
            && cached.LastSearchTiming is { DocumentsScored: docCount, SnapshotReused: true }
            && top20[0].Hit.Preview == "item-0010-c2"
            && top20[1].Hit.Preview == "item-0500-c2"
            && top20[2].Hit.Preview == "item-0990-c2",
            "Bounded Floyd heap top-K matches streaming SQLite bit-for-bit across 1000 docs / 5000 chunks");

        // Measure allocations on warm resident Search(limit: 20) — must stay well below full-corpus Dictionary allocation.
        long before = GC.GetAllocatedBytesForCurrentThread();
        var warm20 = cached.Search(query, profile, dim, directory, CancellationToken.None, limit: 20);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        check(
            warm20.SequenceEqual(top20) && allocated < 200_000,
            $"Warm resident top-20 search over 1000 docs avoids full-corpus dictionary allocation ({allocated} B)");
    }

    static class LegacyRankingOracle
    {
        static readonly Regex VersionRegex = new(
            @"[._ -]+(?:v(?:ersion|ersi[oó]n)?|rev(?:ision|isi[oó]n)?)[._ -]?(?<number>\d+(?:[._ -]\d+)*)(?=$|[._ -])",
            RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
        static readonly Regex SeparatorRegex = new(@"[._ -]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        static readonly Regex DigitsRegex = new(@"\d+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        static readonly string[] AuxiliaryNames = ["activate ", "deactivate ", "uninstall", "desinstalar", "activation", "documentation", "release notes"];

        static string Normalize(string text)
        {
            if (Ascii.IsValid(text))
            {
                return text.ToLowerInvariant();
            }
            var output = new StringBuilder();
            foreach (var c in text.Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                {
                    output.Append(char.ToLowerInvariant(c));
                }
            }
            return output.ToString().Normalize(NormalizationForm.FormC);
        }

        static bool FuzzyPrefix(string word, string query)
        {
            if (word.Length < query.Length || word[0] != query[0])
            {
                return false;
            }
            int at = 1, gaps = 0;
            for (int i = 1; i < query.Length; i++)
            {
                int next = word.IndexOf(query[i], at);
                if (next < 0)
                {
                    return false;
                }
                gaps += next - at;
                if (gaps > 3)
                {
                    return false;
                }
                at = next + 1;
            }
            return true;
        }

        public static int Score(string title, string query, int uses = 0, string aliases = "")
        {
            var name = Normalize(title);
            var q = Normalize(query.Trim());
            var words = Regex.Matches(name + " " + Normalize(aliases), @"[\p{L}\p{N}]+").Select(m => m.Value).ToArray();
            var tokens = Regex.Matches(q, @"[\p{L}\p{N}]+").Select(m => m.Value).ToArray();
            int score;
            if (q.Length == 0) score = 100;
            else if (name == q) score = 2000;
            else if (name.StartsWith(q)) score = 1400;
            else if (words.Any(w => w.StartsWith(q, StringComparison.Ordinal))) score = 1100;
            else if (tokens.Length == 1 && q.Length >= 4 && name.Contains(q)) score = 800;
            else if (tokens.Length > 0 && tokens.All(t => words.Any(w => w.StartsWith(t, StringComparison.Ordinal)))) score = 500;
            else if (q.Length >= 4 && tokens.Length == 1 && words.Any(word => FuzzyPrefix(word, q))) score = 300;
            else return int.MinValue;
            score -= AuxiliaryNames.Any(name.Contains) ? 650 : 0;
            return score + Math.Min(uses, 20) * 8 - Math.Min(title.Length, 100);
        }

        public static int DocumentScore(string title, string query)
        {
            int Literal(string t)
            {
                var score = Score(t, query);
                return score == int.MinValue ? score : score + (AuxiliaryNames.Any(Normalize(t).Contains) ? 650 : 0);
            }
            return Math.Max(Literal(title), Literal(Path.GetFileNameWithoutExtension(title)));
        }

        public static string DocumentFamily(string title)
        {
            var stem = Path.GetFileNameWithoutExtension(title);
            stem = VersionRegex.Replace(stem, "");
            stem = SeparatorRegex.Replace(stem, "_").Trim('_');
            return (stem.Length > 0 ? stem : title).ToUpperInvariant();
        }

        public static string? DocumentVersion(string title)
        {
            var match = VersionRegex.Match(Path.GetFileNameWithoutExtension(title));
            if (!match.Success) return null;
            var parts = new List<string>();
            foreach (Match digitMatch in DigitsRegex.Matches(match.Groups["number"].Value))
            {
                var number = digitMatch.Value.TrimStart('0');
                parts.Add(number.Length == 0 ? "0" : number);
            }
            return string.Join(".", parts);
        }

        public static bool DocumentExact(string title, string query)
        {
            var normalizedQuery = Normalize(query.Trim());
            return Normalize(title) == normalizedQuery
                || Normalize(Path.GetFileNameWithoutExtension(title)) == normalizedQuery;
        }
    }

    static void CheckSearchNamesAndFoldersParity(string directory, Action<bool, string> check)
    {
        string workspace = Path.Combine(directory, "names-folders-parity");
        string rootA = Path.Combine(workspace, "rootA");
        string rootB = Path.Combine(workspace, "rootB");
        string folderInforme = Path.Combine(rootA, "informe");
        string folderPrefix = Path.Combine(rootA, "informe_archivo");
        string folderExcluded = Path.Combine(rootA, "informe_oculto");
        string folderRootB = Path.Combine(rootB, "informe_b");
        Directory.CreateDirectory(folderInforme);
        Directory.CreateDirectory(folderPrefix);
        Directory.CreateDirectory(folderExcluded);
        Directory.CreateDirectory(folderRootB);

        string exactPdf = Path.Combine(rootA, "informe.pdf");
        string version1 = Path.Combine(folderInforme, "informe_v1.txt");
        string version2 = Path.Combine(folderInforme, "informe_v2.txt");
        string pathOnly = Path.Combine(folderInforme, "resumen.txt");
        string excludedFile = Path.Combine(folderExcluded, "informe_secreto.txt");
        string accentedFile = Path.Combine(rootB, "nota_técnica.md");

        File.WriteAllText(exactPdf, "pdf");
        File.WriteAllText(version1, "v1");
        File.WriteAllText(version2, "v2");
        File.WriteAllText(pathOnly, "resumen");
        File.WriteAllText(excludedFile, "secreto");
        File.WriteAllText(accentedFile, "nota");

        var store = new IndexStore(Path.Combine(workspace, "index.sqlite"));
        store.ConfigureAccess([rootA, rootB], [folderExcluded]);
        store.IndexMetadataAsync([rootA, rootB], null, CancellationToken.None).GetAwaiter().GetResult();
        while (store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256, CancellationToken.None).GetAwaiter().GetResult() > 0) { }

        var combined = store.SearchNames("informe");
        check(
            combined.Count >= 6
            && combined[0].Kind == HitKinds.Folder
            && combined[0].Path == folderInforme
            && combined[1].Kind == HitKinds.File
            && combined[1].Path == exactPdf
            && combined.Any(h => h.Kind == HitKinds.Folder && h.Path == folderPrefix)
            && combined.Any(h => h.Kind == HitKinds.Folder && h.Path == folderRootB)
            && combined.Any(h => h.Path == version1)
            && combined.Any(h => h.Path == version2)
            && combined.Any(h => h.Path == pathOnly)
            && combined.All(h => h.Path != folderExcluded && h.Path != excludedFile),
            "SearchNames merges files and folders on one connection while preserving exact-title precedence, family recovery, and exclusions");

        var rootScoped = store.SearchNames("informe", root: rootB);
        check(
            rootScoped.Count == 1
            && rootScoped[0].Kind == HitKinds.Folder
            && rootScoped[0].Path == folderRootB,
            "SearchNames root filter applies consistently to both file and folder results");

        var extFiltered = store.SearchNames("informe", filter: SearchQuery.Parse("ext:pdf"));
        check(
            extFiltered.Count == 1 && extFiltered[0].Path == exactPdf,
            "SearchNames file-only extension filter suppresses folder hits without breaking file matches");

        var pathFilter = SearchQuery.Parse("in:rootA");
        var inRootAOnlyFiles = store.SearchNames(pathFilter.Text, filter: pathFilter);
        var inRootA = store.SearchNames("informe", filter: pathFilter);
        var inInforme = store.SearchNames("informe", filter: SearchQuery.Parse("in:informe"));
        check(
            inRootAOnlyFiles.Count == 4
            && inRootAOnlyFiles.All(h => h.Path.StartsWith(rootA, StringComparison.OrdinalIgnoreCase))
            && inRootA.Any(h => h.Kind == HitKinds.Folder && h.Path == folderInforme)
            && inRootA.All(h => h.Path.StartsWith(rootA, StringComparison.OrdinalIgnoreCase))
            && inInforme.Count == 3
            && inInforme.All(h => h.Path.StartsWith(folderInforme, StringComparison.OrdinalIgnoreCase) && !h.Path.Equals(folderInforme, StringComparison.OrdinalIgnoreCase)),
            "SearchNames structured filters preserve scout_filter behavior across reused connection");

        var limited = store.SearchNames("informe", limit: 2);
        check(
            limited.Count == 2 && limited.SequenceEqual(combined.Take(2)),
            "SearchNames limit slices merged file and folder ranking identically");

        var accented = store.SearchNames("tecnica");
        var accentedExact = store.SearchNames("técnica");
        var plainRootA = store.SearchNames("informe", root: rootA);
        check(
            accented.Count == 1
            && accented[0].Path == accentedFile
            && accented.SequenceEqual(accentedExact)
            && plainRootA.All(h => !h.Path.StartsWith(rootB, StringComparison.OrdinalIgnoreCase)),
            "SearchNames diacritic-normalized query produces identical results for accented and unaccented terms");
    }

    static void CheckRustSimdScoringAndParallelEquivalence(string directory, Action<bool, string> check)
    {
        if (OperatingSystem.IsWindows())
        {
            check(
                NativeIdentity.IsScoringAvailable && NativeIdentity.ScoringBackendName.StartsWith("Rust", StringComparison.Ordinal),
                $"NativeIdentity Rust SIMD scoring active ({NativeIdentity.ScoringBackendName}, tier={NativeIdentity.ScoringSimdLevel})");
        }

        // 1. Direct kernel accuracy & masking equivalence across SIMD widths and tails.
        var rng = new Random(20261128);
        float maxDiff = 0f;
        foreach (int dim in new[] { 1, 3, 4, 7, 8, 15, 16, 31, 32, 33, 63, 64, 255, 256, 257, 768 })
        {
            const int count = 35;
            const int docCount = 10;
            float[] MakeVec() => SemanticMath.Normalize(Enumerable.Range(0, dim).Select(_ => (float)(rng.NextDouble() * 2 - 1)).ToArray(), dim);
            var query = MakeVec();
            var block = new float[count * dim];
            var docs = new int[count];
            var allowed = new byte[docCount];
            for (int d = 0; d < docCount; d++)
            {
                allowed[d] = (byte)(d % 3 == 0 ? 0 : 1);
            }
            for (int i = 0; i < count; i++)
            {
                Array.Copy(MakeVec(), 0, block, i * dim, dim);
                docs[i] = i switch { 1 => -1, 7 => docCount, 17 => 500, _ => i % docCount };
            }

            var nativeUnmasked = new float[count];
            var nativeMasked = new float[count];
            var managedMasked = new float[count];
            NativeIdentity.ScoreBlockManaged(block, query, count, dim, docs, allowed, docCount, managedMasked);

            if (NativeIdentity.IsScoringAvailable)
            {
                bool ok1 = NativeIdentity.TryScoreBlock(block, query, count, dim, nativeUnmasked);
                bool ok2 = NativeIdentity.TryScoreBlock(block, query, count, dim, docs, allowed, docCount, nativeMasked);
                if (!ok1 || !ok2)
                {
                    throw new Exception($"NativeIdentity.TryScoreBlock failed at dim={dim}");
                }
                for (int i = 0; i < count; i++)
                {
                    float scalar = SemanticMath.DotScalar(query, block.AsSpan(i * dim, dim).ToArray());
                    float diff = MathF.Abs(nativeUnmasked[i] - scalar);
                    if (diff > maxDiff) maxDiff = diff;
                    if (diff > 1e-5f)
                    {
                        throw new Exception($"Rust SIMD unmasked mismatch at dim={dim} row={i}: actual={nativeUnmasked[i]} scalar={scalar}");
                    }

                    int doc = docs[i];
                    bool isAllowed = (uint)doc < (uint)docCount && allowed[doc] != 0;
                    if (isAllowed)
                    {
                        if (BitConverter.SingleToInt32Bits(nativeMasked[i]) != BitConverter.SingleToInt32Bits(nativeUnmasked[i]))
                        {
                            throw new Exception($"Rust SIMD masked vs unmasked bit mismatch at dim={dim} row={i}");
                        }
                        if (MathF.Abs(nativeMasked[i] - managedMasked[i]) > 1e-5f)
                        {
                            throw new Exception($"Rust SIMD vs managed mismatch at dim={dim} row={i}");
                        }
                    }
                    else if (!float.IsNegativeInfinity(nativeMasked[i]) || !float.IsNegativeInfinity(managedMasked[i]))
                    {
                        throw new Exception($"Masked row did not produce -Infinity at dim={dim} row={i}");
                    }
                }
            }
        }
        check(maxDiff <= 1e-5f, $"NativeIdentity.TryScoreBlock matches scalar & managed SIMD across 16 dimensions (maxDiff={maxDiff:E2})");

        // Verify unmasked managed fallback and zero-count / zero-docCount edge cases.
        var unmaskedManaged = new float[4];
        var edgeQuery = new float[] { 1f, 0f, 0f, 0f };
        var edgeVecs = new float[] { 0.5f, 0f, 0f, 0f, -0.25f, 0f, 0f, 0f };
        NativeIdentity.ScoreBlockManaged(edgeVecs, edgeQuery, 2, 4, unmaskedManaged);
        var zeroOut = new float[2];
        bool zeroCountOk = NativeIdentity.TryScoreBlock(ReadOnlySpan<float>.Empty, ReadOnlySpan<float>.Empty, 0, 4, zeroOut);
        var zeroDocOut = new float[2];
        bool zeroDocOk = !NativeIdentity.IsScoringAvailable || NativeIdentity.TryScoreBlock(edgeVecs, edgeQuery, 2, 4, [0, 1], ReadOnlySpan<byte>.Empty, 0, zeroDocOut);
        check(
            MathF.Abs(unmaskedManaged[0] - 0.5f) < 1e-6f
            && MathF.Abs(unmaskedManaged[1] + 0.25f) < 1e-6f
            && (!NativeIdentity.IsScoringAvailable || (zeroCountOk && zeroDocOk && float.IsNegativeInfinity(zeroDocOut[0]) && float.IsNegativeInfinity(zeroDocOut[1]))),
            "NativeIdentity handles unmasked managed fallback, zero-count, and empty docAllowed safely");

        // 2. Large 256D multi-block (>8,192 vectors) parallel + Rust SIMD SemanticStore search equivalence.
        string dbPath = Path.Combine(directory, "perf-rust-simd-256d.sqlite");
        const string profile = "rust-simd-256d";
        const int vecDim = 256;
        const int docsTotal = 512;
        const int chunksEach = 48; // 24,576 vectors across 6 blocks (>8,192 parallel threshold)

        float[] Make256() => SemanticMath.Normalize(Enumerable.Range(0, vecDim).Select(_ => (float)(rng.NextDouble() * 2 - 1)).ToArray(), vecDim);
        var query256 = Make256();
        var oracleBest = new (string Path, float Score, int Ordinal)[docsTotal];

        var cached = new SemanticStore(dbPath, searchCacheBytes: 128L * 1024 * 1024);
        using (var db = new SqliteConnection($"Data Source={dbPath}"))
        {
            db.Open();
            using var tx = db.BeginTransaction();
            using var docCmd = db.CreateCommand();
            docCmd.Transaction = tx;
            docCmd.CommandText = "INSERT INTO semantic_documents VALUES($p,$t,$r,$s,$prof)";
            docCmd.Parameters.Add("$p", SqliteType.Text);
            docCmd.Parameters.Add("$t", SqliteType.Text);
            docCmd.Parameters.Add("$r", SqliteType.Text);
            docCmd.Parameters.Add("$s", SqliteType.Text);
            docCmd.Parameters.AddWithValue("$prof", profile);
            docCmd.Prepare();

            using var chunkCmd = db.CreateCommand();
            chunkCmd.Transaction = tx;
            chunkCmd.CommandText = "INSERT INTO semantic_chunks VALUES($p,$o,$text,$v)";
            chunkCmd.Parameters.Add("$p", SqliteType.Text);
            chunkCmd.Parameters.Add("$o", SqliteType.Integer);
            chunkCmd.Parameters.Add("$text", SqliteType.Text);
            chunkCmd.Parameters.Add("$v", SqliteType.Blob);
            chunkCmd.Prepare();

            var raw = new byte[vecDim * sizeof(float)];
            var exactMatch = (float[])query256.Clone();
            for (int d = 0; d < docsTotal; d++)
            {
                string title = $"simd-{d:D4}.txt";
                string path = Path.Combine(directory, title);
                docCmd.Parameters["$p"].Value = path;
                docCmd.Parameters["$t"].Value = title;
                docCmd.Parameters["$r"].Value = directory;
                docCmd.Parameters["$s"].Value = "1:10:" + title + ":" + directory;
                docCmd.ExecuteNonQuery();

                float bestScore = float.NegativeInfinity;
                int bestOrd = int.MaxValue;
                for (int o = 0; o < chunksEach; o++)
                {
                    var v = (d is 7 or 255 or 500 && o is 5 or 41) ? exactMatch : Make256();
                    float s = SemanticMath.DotScalar(query256, v);
                    if (s > bestScore || (s == bestScore && o < bestOrd))
                    {
                        bestScore = s;
                        bestOrd = o;
                    }
                    Buffer.BlockCopy(v, 0, raw, 0, raw.Length);
                    chunkCmd.Parameters["$p"].Value = path;
                    chunkCmd.Parameters["$o"].Value = o;
                    chunkCmd.Parameters["$text"].Value = $"simd-{d:D4}-c{o:D2}";
                    chunkCmd.Parameters["$v"].Value = raw;
                    chunkCmd.ExecuteNonQuery();
                }
                oracleBest[d] = (path, bestScore, bestOrd);
            }
            tx.Commit();
        }

        // Prime snapshot, then measure warm parallel Rust SIMD scoring.
        _ = cached.Search(query256, profile, vecDim, directory, CancellationToken.None, limit: 50);
        long nativeBefore = NativeIdentity.NativeScoredVectors;
        var warmParallel = cached.Search(query256, profile, vecDim, directory, CancellationToken.None, limit: 50);
        long nativeDelta = NativeIdentity.NativeScoredVectors - nativeBefore;
        var warmTiming = cached.LastSearchTiming;
        var warmRepeat = cached.Search(query256, profile, vecDim, directory, CancellationToken.None, limit: 50);

        var streaming = new SemanticStore(dbPath, searchCacheBytes: 0);
        var streamTop50 = streaming.Search(query256, profile, vecDim, directory, CancellationToken.None, limit: 50);

        var oracleTop50 = oracleBest
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Path, StringComparer.Ordinal)
            .ThenBy(x => x.Ordinal)
            .Take(50)
            .ToArray();

        float maxSearchDiff = 0f;
        bool oraclePathOrderMatches = warmParallel.Count == 50;
        for (int i = 0; i < warmParallel.Count && oraclePathOrderMatches; i++)
        {
            if (!StringComparer.Ordinal.Equals(warmParallel[i].Hit.Path, oracleTop50[i].Path))
            {
                oraclePathOrderMatches = false;
            }
            maxSearchDiff = MathF.Max(maxSearchDiff, MathF.Abs(warmParallel[i].Score - oracleTop50[i].Score));
        }

        check(
            warmParallel.SequenceEqual(streamTop50)
            && warmParallel.SequenceEqual(warmRepeat)
            && oraclePathOrderMatches
            && maxSearchDiff <= 1e-5f
            && warmParallel[0].Hit.Preview == "simd-0007-c05"
            && warmParallel[1].Hit.Preview == "simd-0255-c05"
            && warmParallel[2].Hit.Preview == "simd-0500-c05"
            && (!NativeIdentity.IsScoringAvailable || nativeDelta >= docsTotal * chunksEach),
            $"Parallel 256D ({docsTotal * chunksEach} vecs) SemanticStore matches streaming bit-for-bit & scalar oracle within {maxSearchDiff:E2} (scoring={warmTiming?.ScoringMs:F2} ms, backend={NativeIdentity.ScoringBackendName})");

        // Masked subset parity: keep only odd-indexed documents.
        var oddEligible = new HashSet<string>(
            Enumerable.Range(0, docsTotal).Where(d => (d & 1) == 1).Select(d => Path.Combine(directory, $"simd-{d:D4}.txt")),
            StringComparer.OrdinalIgnoreCase);
        var maskedParallel = cached.Search(query256, profile, vecDim, directory, CancellationToken.None, oddEligible, limit: 30);
        var maskedStream = streaming.Search(query256, profile, vecDim, directory, CancellationToken.None, oddEligible, limit: 30);
        check(
            maskedParallel.Count == 30
            && maskedParallel.SequenceEqual(maskedStream)
            && maskedParallel.All(h => oddEligible.Contains(h.Hit.Path)),
            "Parallel Rust SIMD masked search matches streaming SQLite bit-for-bit and excludes disallowed documents");

        // Cancellation stops cleanly without corrupting subsequent searches.
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            bool cancelled = false;
            try
            {
                _ = cached.Search(query256, profile, vecDim, directory, cts.Token, limit: 50);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            check(cancelled && cached.Search(query256, profile, vecDim, directory, CancellationToken.None, limit: 50).SequenceEqual(warmParallel),
                "Parallel Rust SIMD search respects cancellation cleanly and remains exact afterwards");
        }
    }

    static void CheckResourceGovernorDynamicIdleScaling(Action<bool, string> check)
    {
        var (justIdleWork, justIdleInf) = ResourceGovernor.Decide(pressure: false, active: false, battery: false, gpuStressed: false, TimeSpan.FromSeconds(2), cpuLoad: 0.10);
        var (midIdleWork, _) = ResourceGovernor.Decide(pressure: false, active: false, battery: false, gpuStressed: false, TimeSpan.FromSeconds(17), cpuLoad: 0.10);
        var (sustainedWork, sustainedInf) = ResourceGovernor.Decide(pressure: false, active: false, battery: false, gpuStressed: false, TimeSpan.FromSeconds(35), cpuLoad: 0.10);
        var (busyCpuWork, _) = ResourceGovernor.Decide(pressure: false, active: false, battery: false, gpuStressed: false, TimeSpan.FromSeconds(35), cpuLoad: 0.70);
        var (activeWork, activeInf) = ResourceGovernor.Decide(pressure: false, active: true, battery: false, gpuStressed: false, TimeSpan.FromMilliseconds(200), cpuLoad: 0.10);

        check(
            justIdleWork.DelayMilliseconds == 0
            && justIdleWork.BackgroundParallelism >= ResourceGovernor.MinIdleParallelism
            && justIdleWork.BatchSize >= ResourceGovernor.IdleInferenceBatchSize
            && justIdleWork.ReadBytesPerSecond >= ResourceGovernor.IdleReadBytesPerSecond
            && justIdleWork.WriteBytesPerSecond >= ResourceGovernor.IdleWriteBytesPerSecond
            && justIdleWork == justIdleInf,
            "ResourceGovernor exits yielding immediately once idle (never throttled to 1 file / 8 MiB/s)");

        check(
            midIdleWork.ReadBytesPerSecond > justIdleWork.ReadBytesPerSecond
            && sustainedWork.ReadBytesPerSecond > midIdleWork.ReadBytesPerSecond
            && sustainedWork.ReadBytesPerSecond == ResourceGovernor.SustainedIdleReadBytesPerSecond
            && sustainedWork.WriteBytesPerSecond > justIdleWork.WriteBytesPerSecond
            && sustainedWork.BatchSize > justIdleWork.BatchSize
            && sustainedWork.BackgroundParallelism >= justIdleWork.BackgroundParallelism
            && sustainedWork.BackgroundParallelism == ResourceGovernor.IdleParallelism
            && sustainedWork == sustainedInf,
            $"ResourceGovernor scales idle throughput smoothly ({justIdleWork.ReadBytesPerSecond / (1024 * 1024)} -> {midIdleWork.ReadBytesPerSecond / (1024 * 1024)} -> {sustainedWork.ReadBytesPerSecond / (1024 * 1024)} MiB/s, batch {justIdleWork.BatchSize} -> {sustainedWork.BatchSize})");

        check(
            busyCpuWork.DelayMilliseconds == 0
            && busyCpuWork.ReadBytesPerSecond < sustainedWork.ReadBytesPerSecond
            && busyCpuWork.ReadBytesPerSecond > ResourceGovernor.YieldingReadBytesPerSecond,
            "ResourceGovernor scales idle throughput down smoothly under moderate CPU load before stress cutoff");

        check(
            activeWork.BackgroundParallelism == 1
            && activeWork.BatchSize == 1
            && activeWork.ReadBytesPerSecond == ResourceGovernor.YieldingReadBytesPerSecond
            && activeWork.DelayMilliseconds == ResourceGovernor.YieldingDelayMilliseconds
            && activeInf.DelayMilliseconds == 0
            && SemanticResourceBudget.TextBatchSize(activeInf) == SemanticResourceBudget.MaxBatchInputs,
            "ResourceGovernor drops CPU/disk work immediately on active input while keeping free GPU inference active");

        var live = new ResourceGovernor();
        _ = live.Policy;
        live.NotifyInput();
        var afterInput = live.Policy;
        check(
            afterInput.BackgroundParallelism == 1
            && afterInput.BatchSize == 1
            && afterInput.ReadBytesPerSecond <= ResourceGovernor.YieldingReadBytesPerSecond
            && afterInput.DelayMilliseconds >= ResourceGovernor.YieldingDelayMilliseconds,
            "ResourceGovernor.NotifyInput drops live Policy immediately on foreground input");
    }

    static void CheckRustInt8SimdAndManagedParity(Action<bool, string> check)
    {
        if (OperatingSystem.IsWindows())
        {
            check(
                NativeIdentity.IsInt8ScoringAvailable,
                $"NativeIdentity Rust int8 SIMD scoring active ({NativeIdentity.ScoringBackendName})");
        }

        var rng = new Random(20261202);
        foreach (int dim in new[] { 1, 3, 4, 7, 8, 15, 16, 17, 31, 32, 33, 63, 64, 255, 256, 257, 768 })
        {
            const int count = 37;
            const int docCount = 12;
            var query = new sbyte[dim];
            for (int j = 0; j < dim; j++)
            {
                query[j] = j == 0 ? (sbyte)-128 : j == 1 ? (sbyte)127 : (sbyte)rng.Next(-128, 128);
            }
            const float queryScale = 0.0125f;

            var vectors = new sbyte[count * dim];
            var vectorScales = new float[count];
            var docs = new int[count];
            var allowed = new byte[docCount];
            for (int d = 0; d < docCount; d++)
            {
                allowed[d] = (byte)(d % 3 == 0 ? 0 : 1);
            }
            for (int r = 0; r < count; r++)
            {
                for (int j = 0; j < dim; j++)
                {
                    vectors[r * dim + j] = (r == 0 && j < 2) ? (sbyte)-128 : (sbyte)rng.Next(-128, 128);
                }
                vectorScales[r] = 0.005f + r * 0.001f;
                docs[r] = r switch { 2 => -1, 5 => docCount, 19 => 500, _ => r % docCount };
            }

            var managedUnmasked = new float[count];
            var managedMasked = new float[count];
            NativeIdentity.ScoreBlockInt8Managed(vectors, vectorScales, query, queryScale, count, dim, managedUnmasked);
            NativeIdentity.ScoreBlockInt8Managed(vectors, vectorScales, query, queryScale, count, dim, docs, allowed, docCount, managedMasked);

            var nativeUnmasked = new float[count];
            var nativeMasked = new float[count];
            bool hasNative = NativeIdentity.IsInt8ScoringAvailable;
            if (hasNative)
            {
                if (!NativeIdentity.TryScoreBlockInt8(vectors, vectorScales, query, queryScale, count, dim, nativeUnmasked)
                    || !NativeIdentity.TryScoreBlockInt8(vectors, vectorScales, query, queryScale, count, dim, docs, allowed, docCount, nativeMasked))
                {
                    throw new Exception($"NativeIdentity.TryScoreBlockInt8 failed at dim={dim}");
                }
            }

            for (int r = 0; r < count; r++)
            {
                int dot = 0;
                for (int j = 0; j < dim; j++)
                {
                    dot += query[j] * vectors[r * dim + j];
                }
                float expected = dot * queryScale * vectorScales[r];
                if (BitConverter.SingleToInt32Bits(managedUnmasked[r]) != BitConverter.SingleToInt32Bits(expected))
                {
                    throw new Exception($"Managed int8 mismatch at dim={dim} row={r}: actual={managedUnmasked[r]} expected={expected}");
                }
                if (hasNative && BitConverter.SingleToInt32Bits(nativeUnmasked[r]) != BitConverter.SingleToInt32Bits(expected))
                {
                    throw new Exception($"Rust int8 mismatch at dim={dim} row={r}: actual={nativeUnmasked[r]} expected={expected}");
                }

                int doc = docs[r];
                bool isAllowed = (uint)doc < (uint)docCount && allowed[doc] != 0;
                if (isAllowed)
                {
                    if (BitConverter.SingleToInt32Bits(managedMasked[r]) != BitConverter.SingleToInt32Bits(expected)
                        || (hasNative && BitConverter.SingleToInt32Bits(nativeMasked[r]) != BitConverter.SingleToInt32Bits(expected)))
                    {
                        throw new Exception($"Masked allowed int8 mismatch at dim={dim} row={r}");
                    }
                }
                else if (!float.IsNegativeInfinity(managedMasked[r]) || (hasNative && !float.IsNegativeInfinity(nativeMasked[r])))
                {
                    throw new Exception($"Masked disallowed int8 row did not return -Infinity at dim={dim} row={r}");
                }
            }
        }
        check(true, "NativeIdentity.TryScoreBlockInt8 & ScoreBlockInt8Managed match scalar int8 oracle bit-for-bit across 17 dimensions and masks");

        var edgeOut = new float[3];
        NativeIdentity.ScoreBlockInt8Managed(ReadOnlySpan<sbyte>.Empty, ReadOnlySpan<float>.Empty, ReadOnlySpan<sbyte>.Empty, 1f, 3, 0, [0, 1, -1], [1, 0], 2, edgeOut);
        bool nativeEdgeOk = !NativeIdentity.IsInt8ScoringAvailable
            || (NativeIdentity.TryScoreBlockInt8(ReadOnlySpan<sbyte>.Empty, ReadOnlySpan<float>.Empty, ReadOnlySpan<sbyte>.Empty, 1f, 0, 256, edgeOut)
                && NativeIdentity.TryScoreBlockInt8(ReadOnlySpan<sbyte>.Empty, ReadOnlySpan<float>.Empty, ReadOnlySpan<sbyte>.Empty, 1f, 3, 0, [0, 1, -1], [1, 0], 2, edgeOut)
                && edgeOut[0] == 0f && float.IsNegativeInfinity(edgeOut[1]) && float.IsNegativeInfinity(edgeOut[2]));
        check(
            edgeOut[0] == 0f && float.IsNegativeInfinity(edgeOut[1]) && float.IsNegativeInfinity(edgeOut[2]) && nativeEdgeOk,
            "NativeIdentity int8 handles zero-count and zero-dimension masking cleanly");
    }

    static void CheckQuantizedSq8MmapSearchAndRescoreParity(string directory, Action<bool, string> check)
    {
        string dbPath = Path.Combine(directory, "perf-sq8-mmap.sqlite");
        const string profile = "sq8-parity";
        const int dim = 256;
        const int docCount = 400;
        const int chunksPerDoc = 25; // 10,000 vectors (>8,192 parallel threshold, ~10.24 MiB f32)

        var rng = new Random(20261203);
        float[] Make256() => SemanticMath.Normalize(Enumerable.Range(0, dim).Select(_ => (float)(rng.NextDouble() * 2 - 1)).ToArray(), dim);
        var query = Make256();

        using var exactStore = new SemanticStore(dbPath, searchCacheBytes: 64L * 1024 * 1024);
        using (var db = new SqliteConnection($"Data Source={dbPath}"))
        {
            db.Open();
            using var tx = db.BeginTransaction();
            using var docCmd = db.CreateCommand();
            docCmd.Transaction = tx;
            docCmd.CommandText = "INSERT INTO semantic_documents VALUES($p,$t,$r,$s,$prof)";
            docCmd.Parameters.Add("$p", SqliteType.Text);
            docCmd.Parameters.Add("$t", SqliteType.Text);
            docCmd.Parameters.Add("$r", SqliteType.Text);
            docCmd.Parameters.Add("$s", SqliteType.Text);
            docCmd.Parameters.AddWithValue("$prof", profile);
            docCmd.Prepare();

            using var chunkCmd = db.CreateCommand();
            chunkCmd.Transaction = tx;
            chunkCmd.CommandText = "INSERT INTO semantic_chunks VALUES($p,$o,$text,$v)";
            chunkCmd.Parameters.Add("$p", SqliteType.Text);
            chunkCmd.Parameters.Add("$o", SqliteType.Integer);
            chunkCmd.Parameters.Add("$text", SqliteType.Text);
            chunkCmd.Parameters.Add("$v", SqliteType.Blob);
            chunkCmd.Prepare();

            var raw = new byte[dim * sizeof(float)];
            var exactVec = (float[])query.Clone();
            for (int d = 0; d < docCount; d++)
            {
                string title = $"sq8-{d:D4}.txt";
                string path = Path.Combine(directory, title);
                docCmd.Parameters["$p"].Value = path;
                docCmd.Parameters["$t"].Value = title;
                docCmd.Parameters["$r"].Value = directory;
                docCmd.Parameters["$s"].Value = "1:10:" + title + ":" + directory;
                docCmd.ExecuteNonQuery();

                for (int o = 0; o < chunksPerDoc; o++)
                {
                    var v = (d is 3 or 199 or 395 && o is 4 or 18) ? exactVec : Make256();
                    Buffer.BlockCopy(v, 0, raw, 0, raw.Length);
                    chunkCmd.Parameters["$p"].Value = path;
                    chunkCmd.Parameters["$o"].Value = o;
                    chunkCmd.Parameters["$text"].Value = $"sq8-{d:D4}-c{o:D2}";
                    chunkCmd.Parameters["$v"].Value = raw;
                    chunkCmd.ExecuteNonQuery();
                }
            }
            tx.Commit();
        }

        // Budget smaller than ~10.24 MiB float32 snapshot forces SQ8 mmap sidecar cache.
        using var sq8Store = new SemanticStore(dbPath, searchCacheBytes: 128L * 1024);
        var exactTop25 = exactStore.Search(query, profile, dim, directory, CancellationToken.None, limit: 25);
        var sq8First = sq8Store.Search(query, profile, dim, directory, CancellationToken.None, limit: 25);
        var sq8Second = sq8Store.Search(query, profile, dim, directory, CancellationToken.None, limit: 25);
        string cacheFile = dbPath + ".sq8.cache";

        check(
            File.Exists(cacheFile)
            && sq8Store.SearchCacheState.SnapshotBytes == 0
            && sq8Store.QuantizedCacheState.QuantizedBuilds == 1
            && sq8Store.QuantizedCacheState.QuantizedHits >= 1
            && sq8Store.LastSearchTiming is { SnapshotReused: true, DocumentsScored: docCount }
            && sq8First.Count == 25
            && sq8First.SequenceEqual(exactTop25)
            && sq8Second.SequenceEqual(exactTop25)
            && sq8First[0].Hit.Preview == "sq8-0003-c04"
            && sq8First[1].Hit.Preview == "sq8-0199-c04"
            && sq8First[2].Hit.Preview == "sq8-0395-c04",
            "SQ8 MemoryMappedFile cache + exact float32 rescore matches exact float32 top-25 bit-for-bit with 0 B heap snapshot");

        // Verify subset eligibility and heavy canAdmit denial replenishment (>256 denied).
        var deniedSet = new HashSet<string>(
            Enumerable.Range(0, 300).Select(d => Path.Combine(directory, $"sq8-{d:D4}.txt")),
            StringComparer.OrdinalIgnoreCase);
        var sq8Denied = sq8Store.Search(query, profile, dim, directory, CancellationToken.None, limit: 20, canAdmit: p => !deniedSet.Contains(p));
        var exactDenied = exactStore.Search(query, profile, dim, directory, CancellationToken.None, limit: 20, canAdmit: p => !deniedSet.Contains(p));
        check(
            sq8Denied.Count == 20
            && sq8Denied.All(h => !deniedSet.Contains(h.Hit.Path))
            && sq8Denied.SequenceEqual(exactDenied),
            "SQ8 mmap search replenishes across multiple candidate batches when >256 top candidates are denied");

        // Verify bounded incremental delta reuses .sq8.cache without rebuilding on Put/update/delete.
        long hitsBeforeDelta = sq8Store.QuantizedCacheState.QuantizedHits;
        var newDoc = new IndexedDocument(Path.Combine(directory, "sq8-new.txt"), "sq8-new.txt", directory, 99, 100);
        sq8Store.Put(newDoc, profile, ["sq8-new-exact"], [(float[])query.Clone()], dim);
        var updatedDoc = new IndexedDocument(Path.Combine(directory, "sq8-0003.txt"), "sq8-0003.txt", directory, 100, 100);
        var oppositeVec = query.Select(v => -v).ToArray();
        sq8Store.Put(updatedDoc, profile, ["sq8-0003-demoted"], [oppositeVec], dim);
        string deletedPath = Path.Combine(directory, "sq8-0199.txt");
        using (var delDb = new SqliteConnection($"Data Source={dbPath}"))
        {
            delDb.Open();
            using var delCmd = delDb.CreateCommand();
            delCmd.CommandText = "DELETE FROM semantic_documents WHERE path=$p";
            delCmd.Parameters.AddWithValue("$p", deletedPath);
            delCmd.ExecuteNonQuery();
        }
        var afterDelta = sq8Store.Search(query, profile, dim, directory, CancellationToken.None, limit: 25);
        var exactAfterDelta = exactStore.Search(query, profile, dim, directory, CancellationToken.None, limit: 25);
        check(
            sq8Store.QuantizedCacheState.QuantizedBuilds == 1
            && sq8Store.QuantizedCacheState.QuantizedHits == hitsBeforeDelta + 1
            && sq8Store.LastSearchTiming is { SnapshotReused: true }
            && afterDelta.SequenceEqual(exactAfterDelta)
            && afterDelta.Any(h => h.Hit.Path == newDoc.Path && h.Hit.Preview == "sq8-new-exact")
            && !afterDelta.Any(h => h.Hit.Path == deletedPath)
            && !afterDelta.Any(h => h.Hit.Path == updatedDoc.Path),
            "SQ8 mmap cache reuses sidecar across bounded Put/update/delete delta and matches exact float32 bit-for-bit");

        // Verify ClearSearchCache + cold reopen still reuses on-disk .sq8.cache with bounded delta.
        sq8Store.ClearSearchCache();
        check(!sq8Store.QuantizedCacheState.HasQuantizedHeader && sq8Store.SearchCacheState.SnapshotBytes == 0,
            "SemanticStore.ClearSearchCache releases SQ8 header state cleanly");
        var reopenedDelta = sq8Store.Search(query, profile, dim, directory, CancellationToken.None, limit: 25);
        check(
            sq8Store.QuantizedCacheState.QuantizedBuilds == 1
            && reopenedDelta.SequenceEqual(exactAfterDelta),
            "SQ8 mmap cache reopens older-revision sidecar on disk with bounded delta without rebuilding");

        // Verify wrapped durable change log forces atomic .sq8.cache rebuild.
        using (var wrapDb = new SqliteConnection($"Data Source={dbPath}"))
        {
            wrapDb.Open();
            using var tx = wrapDb.BeginTransaction();
            using var cmd = wrapDb.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE semantic_chunks SET text=text WHERE path=$p";
            cmd.Parameters.AddWithValue("$p", newDoc.Path);
            for (int i = 0; i < 8200; i++)
            {
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
        var afterWrap = sq8Store.Search(query, profile, dim, directory, CancellationToken.None, limit: 10);
        var exactAfterWrap = exactStore.Search(query, profile, dim, directory, CancellationToken.None, limit: 10);
        check(
            sq8Store.QuantizedCacheState.QuantizedBuilds == 2
            && afterWrap.SequenceEqual(exactAfterWrap)
            && afterWrap.Any(h => h.Hit.Path == newDoc.Path && h.Hit.Preview == "sq8-new-exact"),
            "SQ8 mmap cache detects wrapped change log and rebuilds sidecar atomically");

        // Each letter cancels the search before: what it began to prepare is finished for the next one.
        sq8Store.ClearSearchCache();
        File.Delete(cacheFile);
        using (var letter = new CancellationTokenSource())
        {
            var typed = Task.Run(() => sq8Store.Search(query, profile, dim, directory, letter.Token, limit: 10));
            letter.Cancel();
            bool stopped = false;
            try { typed.GetAwaiter().GetResult(); } catch (OperationCanceledException) { stopped = true; }
            check(stopped, "a search stopped by the next letter ends as stopped");
        }
        check(sq8Store.PrepareLargeIndex(profile, dim) || File.Exists(cacheFile) || sq8Store.QuantizedCacheState.QuantizedBuilds == 3, "a large index is prepared ahead");
        using (var late = new CancellationTokenSource())
        {
            late.Cancel();
            try { sq8Store.Search(query, profile, dim, directory, late.Token, limit: 10); } catch (OperationCanceledException) { }
        }
        for (int i = 0; i < 400 && sq8Store.QuantizedCacheState.QuantizedBuilds < 3; i++) Thread.Sleep(25);
        check(sq8Store.QuantizedCacheState.QuantizedBuilds == 3 && File.Exists(cacheFile), "and nobody waiting for it does not stop it");
        check(sq8Store.Search(query, profile, dim, directory, CancellationToken.None, limit: 10).SequenceEqual(exactAfterWrap)
            && sq8Store.QuantizedCacheState.QuantizedBuilds == 3 && sq8Store.LastSearchTiming is { SnapshotReused: true },
            "the next search takes it ready, with the same results");
        check(!sq8Store.PrepareLargeIndex(profile, dim), "a copy that still serves is not written again");
        check(Directory.GetFiles(directory, "*.sq8.cache.*.tmp").Length == 0, "nothing half written is left behind");

        // Verify searchCacheBytes == 0 stays strictly streaming with no .sq8.cache created.
        string streamOnlyPath = Path.Combine(directory, "perf-stream-only.sqlite");
        using var streamOnly = new SemanticStore(streamOnlyPath, searchCacheBytes: 0);
        streamOnly.Put(newDoc, profile, ["stream-only"], [(float[])query.Clone()], dim);
        var streamHits = streamOnly.Search(query, profile, dim, directory, CancellationToken.None, limit: 5);
        check(
            streamHits.Count == 1
            && !File.Exists(streamOnlyPath + ".sq8.cache")
            && streamOnly.SearchCacheState.SnapshotBytes == 0,
            "SemanticStore(searchCacheBytes: 0) streams strictly without creating .sq8.cache");
    }

    static void CheckNameIndexCacheParitySpeedAndInvalidation(string directory, Action<bool, string> check)
    {
        string workspace = Path.Combine(directory, "name-index-20k");
        string root = Path.Combine(workspace, "root");
        string excludedDir = Path.Combine(root, "excluded_dir");
        string subDir = Path.Combine(root, "projects", "nebula_archive");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(excludedDir);
        Directory.CreateDirectory(subDir);

        string dbPath = Path.Combine(workspace, "index.sqlite");
        var store = new IndexStore(dbPath);
        store.ConfigureAccess([root], [excludedDir]);

        // Populate 22,000 files (create real files on disk for representative matched/sample rows
        // so CanAccessPath verifies live handles without throwing thousands of FileNotFoundExceptions).
        const int totalFiles = 22_000;
        long baseStamp = new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc).Ticks;
        using (var db = new SqliteConnection($"Data Source={dbPath}"))
        {
            db.Open();
            using var tx = db.BeginTransaction();
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO files(path,name,root,stamp,bytes,body,body_stamp,extension) VALUES($p,$n,$r,$s,$b,'',-1,$e)";
            var pPath = cmd.Parameters.Add("$p", SqliteType.Text);
            var pName = cmd.Parameters.Add("$n", SqliteType.Text);
            var pRoot = cmd.Parameters.AddWithValue("$r", root);
            var pStamp = cmd.Parameters.Add("$s", SqliteType.Integer);
            var pBytes = cmd.Parameters.Add("$b", SqliteType.Integer);
            var pExt = cmd.Parameters.Add("$e", SqliteType.Text);
            cmd.Prepare();

            string[] exts = [".txt", ".pdf", ".cs", ".md", ".log"];
            int realPdf = 0, realMd = 0, realSub = 0;
            for (int i = 0; i < totalFiles; i++)
            {
                string ext = exts[i % exts.Length];
                bool inSub = i % 50 == 0;
                string folder = inSub ? subDir : root;
                bool isInforme = i % 500 == 0;
                bool isNebula = !isInforme && i % 700 == 0;
                string name = isInforme
                    ? $"informe_técnico_{i:D5}{ext}"
                    : isNebula
                        ? $"nebula_protocol_{i:D5}{ext}"
                        : $"synthetic_document_{i:D5}{ext}";
                string fullPath = Path.Combine(folder, name);
                bool materialize = isInforme || isNebula
                    || (inSub && realSub < 120)
                    || (ext == ".pdf" && realPdf < 120)
                    || (ext == ".md" && (100 + (i % 1000)) > 500 && realMd < 120);
                if (materialize)
                {
                    File.WriteAllText(fullPath, "ok");
                    if (inSub) realSub++;
                    if (ext == ".pdf") realPdf++;
                    if (ext == ".md" && (100 + (i % 1000)) > 500) realMd++;
                }

                pPath.Value = fullPath;
                pName.Value = name;
                pStamp.Value = baseStamp + i;
                pBytes.Value = 100 + (i % 1000);
                pExt.Value = ext;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        // Prime NameIndexCache and JIT, then measure warm search latency across query types.
        _ = store.SearchNames("informe", limit: 25);
        _ = store.SearchNames("nebula_archive", limit: 25);
        _ = store.SearchNames(".pdf", limit: 25);
        var sw = Stopwatch.StartNew();
        var r1 = store.SearchNames("informe", limit: 25);
        var r2 = store.SearchNames("tecnico", limit: 25);
        var r3 = store.SearchNames("nebula_protocol", limit: 25);
        var r4 = store.SearchNames("nebula_archive", limit: 25);
        var r5 = store.SearchNames(".pdf", limit: 25);
        var r6 = store.SearchNames("", filter: SearchQuery.Parse("ext:md size:>500"), limit: 25);
        sw.Stop();
        double avgMs = sw.Elapsed.TotalMilliseconds / 6.0;

        check(
            r1.Count > 0
            && r2.Count > 0
            && r3.Count > 0
            && r4.Count > 0 && r4.All(h => h.Path.StartsWith(subDir, StringComparison.OrdinalIgnoreCase))
            && r5.Count == 25 && r5.All(h => h.Title.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            && r6.Count == 25 && r6.All(h => h.Title.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            && avgMs < 20.0,
            $"NameIndexCache searches 22,000 files across name/path/diacritics/ext/filter in {avgMs:F2} ms avg (<20 ms)");

        // Verify parity against direct SQLite FTS5 oracle on the same DB.
        List<Hit> SqliteFtsOracle(string text, SearchQuery? filter = null, int limit = 25)
        {
            var q = Queries.ToFts(text)!;
            var nq = Ranking.Normalize(text.Trim());
            using var db = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly");
            db.Open();
            IndexStore.RegisterStructuredFilter(db, filter);
            db.CreateFunction<string, int>("scout_name_score", title => DocumentNameRanking.Score(title, nq));
            var hits = new List<Hit>();
            var repeated = new List<Hit>();
            var families = new HashSet<string>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var c = db.CreateCommand();
            c.CommandText = "SELECT f.name,f.path,f.root,f.stamp FROM search JOIN files f ON f.id=search.rowid WHERE search MATCH $q AND scout_filter(f.path,f.stamp,f.bytes)=1 ORDER BY scout_name_score(f.name) DESC,f.name COLLATE NOCASE,f.path";
            c.Parameters.AddWithValue("$q", "");
            void Read(string expr)
            {
                c.Parameters["$q"].Value = expr;
                using var rows = c.ExecuteReader();
                while (hits.Count < limit && rows.Read())
                {
                    string path = rows.GetString(1);
                    if (!seen.Add(path) || filter?.Matches(path) == false || !File.Exists(path)) continue;
                    var hit = new Hit(rows.GetString(0), path, Path.GetFileName(rows.GetString(2)), "", HitKinds.File) { StampUtcTicks = rows.GetInt64(3) };
                    if (DocumentNameRanking.Exact(hit.Title, nq) || families.Add(DocumentNameRanking.Family(hit.Title))) hits.Add(hit);
                    else if (repeated.Count < limit) repeated.Add(hit);
                }
            }
            Read("name : (" + q + ")");
            if (hits.Count < limit) Read("{name path} : (" + q + ")");
            hits.AddRange(repeated.Take(limit - hits.Count));
            return hits;
        }

        var r2Accented = store.SearchNames("técnico", limit: 25);
        var oracleR1 = SqliteFtsOracle("informe");
        var oracleR2 = SqliteFtsOracle("tecnico");
        var oracleR3 = SqliteFtsOracle("nebula_protocol");
        var oracleR4 = SqliteFtsOracle("nebula_archive");
        check(
            r2.SequenceEqual(r2Accented)
            && r1.SequenceEqual(oracleR1)
            && r2.SequenceEqual(oracleR2)
            && r3.SequenceEqual(oracleR3)
            && r4.SequenceEqual(oracleR4),
            "NameIndexCache matches SQLite FTS5 oracle bit-for-bit across regular, accented, underscore, and path-only queries");

        // Verify invalidation on real file add / update / delete + ClearMemoryCaches().
        long buildsBeforeDelta = store.NameIndexFullRebuildCount;
        long patchesBeforeDelta = store.NameIndexIncrementalPatchCount;

        string liveFile = Path.Combine(root, "live_probe_zeta.txt");
        File.WriteAllText(liveFile, "probe");
        store.UpdatePathsAsync([liveFile], [root]).GetAwaiter().GetResult();
        var afterAdd = store.SearchNames("live_probe_zeta");

        File.Delete(liveFile);
        store.UpdatePathsAsync([liveFile], [root]).GetAwaiter().GetResult();
        var afterDelete = store.SearchNames("live_probe_zeta");

        bool incrementalUsed =
            store.NameIndexFullRebuildCount == buildsBeforeDelta
            && store.NameIndexIncrementalPatchCount >= patchesBeforeDelta + 2;

        store.ClearMemoryCaches();
        var afterClear = store.SearchNames("nebula_protocol", limit: 25);

        check(
            afterAdd.Count == 1 && afterAdd[0].Path == liveFile
            && afterDelete.Count == 0
            && incrementalUsed
            && store.NameIndexFullRebuildCount == buildsBeforeDelta + 1
            && afterClear.SequenceEqual(r3),
            "NameIndexCache incrementally patches file add/delete without full rebuild and rebuilds cleanly after ClearMemoryCaches()");
    }
}
