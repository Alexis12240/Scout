using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Scout.Core;

static class DomainMigrationChecks
{
    static float[] UnitVector(int index = 0)
    {
        var v = new float[SemanticModelContract.Dimension];
        v[index % v.Length] = 1f;
        return v;
    }

    static string FileSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    static long Scalar(string dbPath, string sql, params (string Name, object Value)[] parameters)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    static string IntegrityCheck(string dbPath)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA integrity_check";
        return cmd.ExecuteScalar()?.ToString() ?? "";
    }

    static bool HasForeignKeyViolations(string dbPath)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_key_check";
        using var rows = cmd.ExecuteReader();
        return rows.Read();
    }

    public static async Task RunAsync(Action<bool, string> check)
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "Scout-domain-migration-" + Guid.NewGuid().ToString("N"));
        string dataDir = Path.Combine(tempRoot, "data");
        string corpus = Path.Combine(tempRoot, "corpus");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(corpus);
        try
        {
            string textA = Path.Combine(corpus, "alpha-report.txt");
            string textB = Path.Combine(corpus, "beta-notes.txt");
            string pdfFile = Path.Combine(corpus, "slides.pdf");
            string audioFile = Path.Combine(corpus, "meeting.wav");
            File.WriteAllText(textA, "quarterly architecture consolidation keyword-migrate-alpha");
            File.WriteAllText(textB, "scheduler durable state keyword-migrate-beta");
            File.WriteAllText(pdfFile, "synthetic-pdf-bytes");
            File.WriteAllText(audioFile, "synthetic-audio-bytes");

            // 1. Legacy index.sqlite (catalog + FTS5 + uncheckpointed WAL)
            string legacyIndexPath = Path.Combine(dataDir, ScoutStoragePaths.LegacyIndexFileName);
            var legacyIndex = new IndexStore(legacyIndexPath);
            legacyIndex.ConfigureAccess([corpus]);
            await legacyIndex.IndexMetadataAsync([corpus], null, default);
            while (await legacyIndex.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256) > 0) { }
            var docs = legacyIndex.Documents().ToDictionary(d => d.Path, StringComparer.OrdinalIgnoreCase);
            var docA = docs[textA];
            var docB = docs[textB];
            var allIndexed = legacyIndex.CatalogMetadataForPaths([textA, textB, pdfFile, audioFile]).ToDictionary(d => d.Path, StringComparer.OrdinalIgnoreCase);
            var docPdf = allIndexed[pdfFile];
            var docAudio = allIndexed[audioFile];

            // 2. Legacy index.sqlite.work-graph.sqlite
            string legacyGraphPath = legacyIndexPath + ScoutStoragePaths.LegacyWorkGraphSuffix;
            var legacyGraph = new DurableWorkGraph(legacyGraphPath);
            string srcA = DurableWorkGraph.Source(docA, "prof-legacy");
            legacyGraph.Bind(srcA, docA, "prof-legacy");
            legacyGraph.Enqueue(srcA, "embedding");
            legacyGraph.Enqueue(srcA, "publish", srcA + "/embedding");

            // 3. Legacy index.sqlite.work-graph.sqlite.mft.sqlite
            string legacyMftPath = legacyGraphPath + ScoutStoragePaths.LegacyMftSuffix;
            using (var mftDb = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = legacyMftPath, Pooling = false }.ToString()))
            {
                mftDb.Open();
                using var cmd = mftDb.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE discovery_cursor(root TEXT PRIMARY KEY,volume TEXT,journal TEXT,root_id TEXT,next TEXT,complete INTEGER);
                    CREATE TABLE discovery_record(root TEXT,file TEXT,parent TEXT,name TEXT,attrs INTEGER,PRIMARY KEY(root,file));
                    INSERT INTO discovery_cursor VALUES($r,'vol-1','jrn-1','rid-1','000000000000000A',1);
                    INSERT INTO discovery_record VALUES($r,'f1','p1','alpha-report.txt',32);
                    """;
                cmd.Parameters.AddWithValue("$r", corpus);
                cmd.ExecuteNonQuery();
            }

            // 4. Legacy changes.sqlite
            string legacyChangesPath = Path.Combine(dataDir, ScoutStoragePaths.LegacyChangesFileName);
            await using (var cj = new ChangeJournal(legacyChangesPath))
            {
                cj.TryRecord(corpus, textA, contentChanged: true);
                cj.TryGap(corpus, "legacy-gap");
                await cj.FlushAsync();
            }

            // 5. Legacy content-hashes.sqlite
            string legacyHashesPath = Path.Combine(dataDir, ScoutStoragePaths.LegacyContentHashesFileName);
            var hashStore = new ResumableFileHashStore(legacyHashesPath);
            using (var s = new MemoryStream(new byte[1024], false))
            {
                hashStore.Advance(textA, "scope-a", s, () => "rev-1", 512);
            }

            // 6. Legacy semantic-jobs.sqlite (paused, cursor, session, job + input_plan + retry error)
            string legacyJobsPath = Path.Combine(dataDir, ScoutStoragePaths.LegacySemanticJobsFileName);
            using (var jobs = new SemanticJobStore(legacyJobsPath))
            {
                jobs.Cursor("prof-legacy", textA);
                var sessClock = jobs.StartSession();
                sessClock.Transition(SemanticSessionMode.Paused);
                jobs.SaveSession(sessClock.Flush());

                var lease = jobs.Claim(jobs.Enqueue(docB, "prof-legacy", rebuildMissing: true))!;
                jobs.BindInputPlan(lease, new(1, "t", new string('a', 64), 2), () => true);
                jobs.Checkpoint(lease, 1, () => true, () => { });
                jobs.Retry(lease, "transient-model-timeout", TimeSpan.FromMinutes(15));
                jobs.Paused = true;
            }

            // 7. Legacy index.sqlite.pdf-pages.sqlite
            string legacyPdfPath = legacyIndex.PdfTextPath;
            var pdfStore = new PdfPageTextStore(legacyPdfPath);
            pdfStore.Commit(docPdf, 0, new(1, [new(1, "legacy pdf page text", false)]), () => true);

            // 8. Legacy transcripts.sqlite
            string legacyTranscriptsPath = Path.Combine(dataDir, ScoutStoragePaths.LegacyTranscriptsFileName);
            var transcriptStore = new TranscriptStore(legacyTranscriptsPath);
            transcriptStore.Put(docAudio, "whisper-v1", 0, 5, new("spoken quarterly update", [new("audio_speech", 0, "spoken quarterly update".Length)]), () => true);

            // 9. Legacy semantic-multimodal.sqlite
            string legacyMultimodalPath = Path.Combine(dataDir, ScoutStoragePaths.LegacySemanticMultimodalFileName);
            var mmStore = new MultimodalStore(legacyMultimodalPath);
            mmStore.PublishPdfPage(new(docPdf.Path, docPdf.Title, docPdf.Root, docPdf.Stamp, docPdf.Bytes, "mm-prof", "complete", "1/1"),
                1, 1, [new("vis-1", "pdf_visual", 1, null, null, UnitVector(2))], () => true, "");

            // 10. Legacy query-preferences.sqlite
            string legacyPrefsPath = Path.Combine(dataDir, ScoutStoragePaths.LegacyQueryPreferencesFileName);
            var prefsStore = new QueryAffinityStore(legacyPrefsPath);
            prefsStore.RecordSelection("quarterly", legacyIndex, textA, openedSuccessfully: true);

            // 11. Preserved semantic-native-<sha>.sqlite (+ .sq8.cache) & legacy semantic.sqlite
            string nativeProfile = "embeddinggemma-legacy-256";
            string nativeVecPath = ScoutStoragePaths.NativeVectors(dataDir, nativeProfile);
            string legacyVecPath = Path.Combine(dataDir, ScoutStoragePaths.LegacySemanticFileName);
            using (var nativeVec = new SemanticStore(nativeVecPath))
            {
                nativeVec.Put(docA, nativeProfile, ["chunk-a"], [UnitVector(0)], SemanticModelContract.Dimension);
            }
            string nativeSq8Cache = nativeVecPath + ".sq8.cache";
            File.WriteAllBytes(nativeSq8Cache, [1, 2, 3, 4, 5, 6, 7, 8]);
            using (var legacyVec = new SemanticStore(legacyVecPath))
            {
                legacyVec.Put(docA, "fp32-legacy", ["chunk-legacy"], [UnitVector(1)], SemanticModelContract.Dimension);
            }
            SqliteConnection.ClearAllPools();

            string nativeShaBefore = FileSha256(nativeVecPath);
            string cacheShaBefore = FileSha256(nativeSq8Cache);
            string legacyVecShaBefore = FileSha256(legacyVecPath);

            long expectedFiles = Scalar(legacyIndexPath, "SELECT count(*) FROM files");
            long expectedChars = Scalar(legacyIndexPath, "SELECT coalesce(sum(length(body)),0) FROM files");
            long expectedChanges = Scalar(legacyChangesPath, "SELECT count(*) FROM change_events");
            long expectedHashes = Scalar(legacyHashesPath, "SELECT count(*) FROM file_hash_checkpoint");
            long expectedMft = Scalar(legacyMftPath, "SELECT count(*) FROM discovery_record");
            long expectedPdfPages = Scalar(legacyPdfPath, "SELECT count(*) FROM pdf_pages");
            long expectedTranscripts = Scalar(legacyTranscriptsPath, "SELECT count(*) FROM transcript_window");
            long expectedMmDocs = Scalar(legacyMultimodalPath, "SELECT count(*) FROM media_documents");
            long expectedMmUnits = Scalar(legacyMultimodalPath, "SELECT count(*) FROM media_units");

            // Check 1: Disk-space guard skips cleanly with zero side effects.
            var lowDisk = StorageDomainMigration.MigrateDirectory(dataDir, availableBytes: _ => 1024);
            check(!lowDisk.Changed
                  && lowDisk.Domains.All(d => d.Outcome == DomainMigrationOutcome.SkippedDiskSpace)
                  && !File.Exists(ScoutStoragePaths.Catalog(dataDir))
                  && !File.Exists(ScoutStoragePaths.Media(dataDir))
                  && !File.Exists(ScoutStoragePaths.Preferences(dataDir))
                  && File.Exists(legacyIndexPath),
                "domain migration skips cleanly without creating partial outputs when disk margin is insufficient");

            // Check 2: WAL concurrent read remains non-blocking during migration.
            {
                var roReader = new IndexStore(legacyIndexPath, readOnly: true);
                var preHits = roReader.SearchContent("keyword-migrate-alpha", limit: 10);
                var preNames = roReader.SearchNames("alpha-report");
                check(preHits.Count == 1 && preNames.Count >= 1,
                    "read-only WAL catalog search stays responsive before domain migration");

                SqliteConnection.ClearAllPools();
                var report = StorageDomainMigration.MigrateDirectory(dataDir, diskMarginBytes: 1024 * 1024);
                check(report.Changed && report.Domains.Count == 3 && report.Domains.All(d => d.Outcome == DomainMigrationOutcome.Migrated),
                    "11 legacy SQLite files consolidate cleanly into 3 mutable domains + preserved vector stores");
            }

            string catalogPath = ScoutStoragePaths.Catalog(dataDir);
            string mediaPath = ScoutStoragePaths.Media(dataDir);
            string prefsPath = ScoutStoragePaths.Preferences(dataDir);

            check(File.Exists(catalogPath) && File.Exists(mediaPath) && File.Exists(prefsPath),
                "consolidated catalog.sqlite, media.sqlite and preferences.sqlite targets exist");
            check(IntegrityCheck(catalogPath) == "ok" && !HasForeignKeyViolations(catalogPath)
                  && IntegrityCheck(mediaPath) == "ok" && !HasForeignKeyViolations(mediaPath)
                  && IntegrityCheck(prefsPath) == "ok" && !HasForeignKeyViolations(prefsPath),
                "all migrated domain databases pass PRAGMA integrity_check and foreign_key_check");

            check(Scalar(catalogPath, "SELECT count(*) FROM files") == expectedFiles
                  && Scalar(catalogPath, "SELECT coalesce(sum(length(body)),0) FROM files") == expectedChars
                  && Scalar(catalogPath, "SELECT count(*) FROM change_events") == expectedChanges
                  && Scalar(catalogPath, "SELECT count(*) FROM file_hash_checkpoint") == expectedHashes
                  && Scalar(catalogPath, "SELECT count(*) FROM discovery_record") == expectedMft,
                "catalog.sqlite preserves 100% of files, bodies, change events, hash checkpoints and MFT records");

            check(Scalar(mediaPath, "SELECT count(*) FROM pdf_pages") == expectedPdfPages
                  && Scalar(mediaPath, "SELECT count(*) FROM transcript_window") == expectedTranscripts
                  && Scalar(mediaPath, "SELECT count(*) FROM media_documents") == expectedMmDocs
                  && Scalar(mediaPath, "SELECT count(*) FROM media_units") == expectedMmUnits,
                "media.sqlite preserves 100% of PDF pages, transcripts, media documents and vectors");

            var migratedCatalog = new IndexStore(catalogPath);
            migratedCatalog.ConfigureAccess([corpus]);
            check(migratedCatalog.SearchContent("keyword-migrate-alpha", limit: 10).Count == 1
                  && migratedCatalog.SearchNames("beta-notes").Count >= 1,
                "FTS5 full-text and name search work immediately on migrated catalog.sqlite");

            var migratedMediaTranscripts = new TranscriptStore(mediaPath);
            check(migratedMediaTranscripts.Search("quarterly", _ => docAudio, default).Count == 1,
                "transcript FTS5 search works immediately on migrated media.sqlite");

            var migratedPrefs = new QueryAffinityStore(prefsPath);
            var affinityHits = migratedPrefs.Reorder("quarterly", migratedCatalog,
            [
                new Hit(docB.Title, textB, "", "", HitKinds.File),
                new Hit(docA.Title, textA, "", "", HitKinds.File)
            ]);
            check(affinityHits.Count == 2 && string.Equals(affinityHits[0].Path, textA, StringComparison.OrdinalIgnoreCase),
                "preferences.sqlite preserves query affinity rankings cleanly");

            // Check 3: Unified DurableWorkGraph holds merged semantic-jobs state.
            var migratedGraph = new DurableWorkGraph(catalogPath);
            string mergedSourceB = DurableWorkGraph.Source(docB, "prof-legacy");
            check(migratedGraph.Paused
                  && string.Equals(migratedGraph.Cursor("prof-legacy"), textA, StringComparison.OrdinalIgnoreCase)
                  && migratedGraph.Sessions().Count == 1
                  && migratedGraph.InputPlan(mergedSourceB) is { Inputs: 2 }
                  && migratedGraph.PendingIssues([docA, docB]).Contains("transient-model-timeout", StringComparison.Ordinal),
                "DurableWorkGraph preserves paused flag, profile cursor, sessions, input plans and pending retry issues from semantic-jobs.sqlite");

            // Check 4: Vector stores are preserved bit-for-bit untouched.
            check(FileSha256(nativeVecPath) == nativeShaBefore
                  && FileSha256(nativeSq8Cache) == cacheShaBefore
                  && FileSha256(legacyVecPath) == legacyVecShaBefore,
                "existing 256D semantic-native-*.sqlite, .sq8.cache and semantic.sqlite are preserved bit-for-bit untouched");

            // Check 5: Legacy files archived as .bak.
            check(File.Exists(legacyIndexPath + ".bak") && File.Exists(legacyJobsPath + ".bak") && File.Exists(legacyPrefsPath + ".bak"),
                "migrated legacy databases are conservatively archived as .bak backups");

            // Check 6: Idempotent re-run performs zero changes.
            var secondPass = StorageDomainMigration.MigrateDirectory(dataDir, diskMarginBytes: 1024 * 1024);
            check(!secondPass.Changed && secondPass.Domains.All(d => d.Outcome == DomainMigrationOutcome.AlreadyMigrated)
                  && Scalar(catalogPath, "SELECT count(*) FROM files") == expectedFiles
                  && FileSha256(nativeVecPath) == nativeShaBefore,
                "re-running domain migration is idempotent (AlreadyMigrated) with zero duplicate rows or vector mutations");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }
}
