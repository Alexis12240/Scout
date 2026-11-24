using System.Collections;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Scout.Core;

static class IntegrityAndMoveChecks
{
    sealed class SpyObserver : IContentRevisionObserver
    {
        public int Calls;
        public string? Observe(FileStream source)
        {
            Calls++;
            return "observed-token";
        }
    }

    public static async Task RunAsync(string folder, Action<bool, string> check)
    {
        string root = Path.Combine(folder, "integrity-and-moves");
        Directory.CreateDirectory(root);

        // 0. Production revision tokens (no test observer) are observed from attributes only:
        //    no data open, which antivirus scans on every cold file. A file another program
        //    holds exclusively is still recognized as unchanged; a changed one still is not.
        if (OperatingSystem.IsWindows())
        {
            string dbPath = Path.Combine(folder, "gap-production-token.sqlite");
            string tokenRoot = Path.Combine(folder, "production-token");
            Directory.CreateDirectory(tokenRoot);
            string file = Path.Combine(tokenRoot, "kept.txt");
            File.WriteAllText(file, "production token body");
            var store = new IndexStore(dbPath);
            store.ConfigureAccess([tokenRoot]);
            await store.IndexMetadataAsync([tokenRoot], null, CancellationToken.None);
            while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256, CancellationToken.None) > 0) { }
            var extracted = store.Documents().Single(d => d.Path == file);
            using (var locked = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                await store.PrepareGapRecoveryAsync(new ChangeSnapshot(5, [], [new(tokenRoot, "usn-unresolved", 5) { IntegrityGeneration = 5 }]) { JournalIdentity = "token-j1" }, [tokenRoot]);
            }
            check(store.IsCurrent(extracted) && store.DocumentBody(file) == "production token body",
                "gap recovery reads the production revision token without opening data: an exclusively locked unchanged file keeps its body");
            // Same size and write time, new content: only the token (change time, USN) differs.
            var stamp = File.GetLastWriteTimeUtc(file);
            File.WriteAllText(file, "production token BODY");
            File.SetLastWriteTimeUtc(file, stamp);
            await store.PrepareGapRecoveryAsync(new ChangeSnapshot(6, [], [new(tokenRoot, "usn-unresolved", 6) { IntegrityGeneration = 6 }]) { JournalIdentity = "token-j2" }, [tokenRoot]);
            long epoch;
            using (var db = new SqliteConnection($"Data Source={dbPath}"))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = "SELECT content_epoch FROM files WHERE path=$p";
                cmd.Parameters.AddWithValue("$p", file);
                epoch = Convert.ToInt64(cmd.ExecuteScalar());
            }
            check(epoch == extracted.RevisionEpoch + 1, "gap recovery still invalidates a same-size same-stamp rewrite by its production token");
        }

        // 1. PrepareGapRecoveryAsync with null revision token preserves unchanged extracted body
        //    via (stamp, bytes, created, native_id) and prunes catalog_integrity_history boundedly.
        {
            string dbPath = Path.Combine(folder, "gap-legacy.sqlite");
            string file = Path.Combine(root, "legacy.txt");
            File.WriteAllText(file, "legacy extracted body v1");

            var observer = new SpyObserver();
            var store = new IndexStore(dbPath, false, null, observer);
            store.ConfigureAccess([root]);
            await store.IndexMetadataAsync([root], null, CancellationToken.None);
            while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256, CancellationToken.None) > 0) { }
            var initial = store.Documents().Single(d => d.Path == file);

            // Simulate legacy catalog or missing catalog_source_revision token.
            using (var db = new SqliteConnection($"Data Source={dbPath}"))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = "DELETE FROM catalog_source_revision WHERE path=$p";
                cmd.Parameters.AddWithValue("$p", file);
                cmd.ExecuteNonQuery();
            }

            int callsBefore = observer.Calls;
            var gap1 = new ChangeSnapshot(10, [], [new(root, "watcher-overflow", 10) { IntegrityGeneration = 10 }]) { JournalIdentity = "j1" };
            await store.PrepareGapRecoveryAsync(gap1, [root]);
            check(observer.Calls == callsBefore && store.IsCurrent(initial) && store.DocumentBody(file) == "legacy extracted body v1",
                "gap recovery preserves extracted body when token is null and live identity/metadata match without calling observer");

            // Now change file on disk so metadata no longer matches, then re-extract and invalidate again.
            File.WriteAllText(file, "changed body v2 with more bytes");
            var gap2 = new ChangeSnapshot(20, [], [new(root, "watcher-overflow", 20) { IntegrityGeneration = 20 }]) { JournalIdentity = "j2" };
            await store.PrepareGapRecoveryAsync(gap2, [root]);
            long epochAfterGap2;
            using (var db = new SqliteConnection($"Data Source={dbPath}"))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = "SELECT content_epoch FROM files WHERE path=$p";
                cmd.Parameters.AddWithValue("$p", file);
                epochAfterGap2 = Convert.ToInt64(cmd.ExecuteScalar());
            }
            check(!store.IsCurrent(initial) && epochAfterGap2 == initial.RevisionEpoch + 1,
                "gap recovery invalidates modified file when live metadata mismatches");

            // Re-index to extract body v2, then trigger a third gap with forced domain change to verify bounded history pruning.
            await store.IndexMetadataAsync([root], null, CancellationToken.None);
            while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256, CancellationToken.None) > 0) { }
            var gap3 = new ChangeSnapshot(30, [], [new(root, "usn-baseline-or-gap", 30) { IntegrityGeneration = 30, RevisionDomainChanged = true }]) { JournalIdentity = "j3" };
            await store.PrepareGapRecoveryAsync(gap3, [root]);

            using (var db = new SqliteConnection($"Data Source={dbPath}"))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = "SELECT count(*), max(epoch) FROM catalog_integrity_history WHERE path=$p";
                cmd.Parameters.AddWithValue("$p", file);
                using var reader = cmd.ExecuteReader();
                reader.Read();
                long count = reader.GetInt64(0);
                long maxEpoch = reader.GetInt64(1);
                check(count == 1 && maxEpoch == initial.RevisionEpoch + 1,
                    "catalog_integrity_history prunes older epochs and retains only the latest archived body per path");
            }
        }

        // 2. SemanticMoves / MediaMovesForCandidates / MediaRelocationPage symmetry.
        {
            string moveRoot = Path.Combine(folder, "move-symmetry");
            Directory.CreateDirectory(moveRoot);
            string file = Path.Combine(moveRoot, "photo.png");
            File.WriteAllText(file, "png-fixture");

            string dbPath = Path.Combine(folder, "moves.sqlite");
            var store = new IndexStore(dbPath);
            store.ConfigureAccess([moveRoot]);
            await store.IndexMetadataAsync([moveRoot], null, CancellationToken.None);
            while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256, CancellationToken.None) > 0) { }
            var doc = store.MediaDocuments().Single();

            using var db = new SqliteConnection($"Data Source={dbPath}");
            db.Open();
            void Exec(string sql, params (string Key, object Value)[] args)
            {
                using var c = db.CreateCommand();
                c.CommandText = sql;
                foreach (var (k, v) in args)
                {
                    c.Parameters.AddWithValue(k, v);
                }
                c.ExecuteNonQuery();
            }

            Exec("UPDATE catalog_instance SET provider='win32_file_id' WHERE id=(SELECT file_id FROM catalog_location WHERE path=$p)", ("$p", doc.Path));
            string old1 = Path.Combine(moveRoot, "old1.png");
            string old2 = Path.Combine(moveRoot, "old2.png");
            string alias = Path.Combine(moveRoot, "alias.png");
            Exec("INSERT INTO catalog_location SELECT $old,root,file_id,revision_id,'missing',observed_at FROM catalog_location WHERE path=$p", ("$old", old1), ("$p", doc.Path));

            var semanticMovesMethod = typeof(IndexStore).GetMethod("SemanticMoves", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var mediaMovesMethod = typeof(IndexStore).GetMethod("MediaMovesForCandidates", BindingFlags.Instance | BindingFlags.NonPublic)!;

            int SemanticCount() => ((ICollection)semanticMovesMethod.Invoke(store, [CancellationToken.None])!).Count;
            int MediaMovesCount() => ((ICollection)mediaMovesMethod.Invoke(store, [new[] { doc }, CancellationToken.None])!).Count;

            check(SemanticCount() == 1 && MediaMovesCount() == 1 && store.MediaRelocationPage("", 128).Count == 1,
                "unambiguous move is accepted symmetrically by SemanticMoves, MediaMovesForCandidates, and MediaRelocationPage");

            Exec("INSERT INTO catalog_location SELECT $old,root,file_id,revision_id,'missing',observed_at FROM catalog_location WHERE path=$p", ("$old", old2), ("$p", doc.Path));
            check(SemanticCount() == 0 && MediaMovesCount() == 0 && store.MediaRelocationPage("", 128).Count == 0,
                "competing missing origins are rejected symmetrically across SemanticMoves, MediaMovesForCandidates, and MediaRelocationPage");

            Exec("DELETE FROM catalog_location WHERE path=$old", ("$old", old2));
            Exec("INSERT INTO catalog_location SELECT $alias,root,file_id,revision_id,'available',observed_at FROM catalog_location WHERE path=$p", ("$alias", alias), ("$p", doc.Path));
            check(SemanticCount() == 0 && MediaMovesCount() == 0 && store.MediaRelocationPage("", 128).Count == 0,
                "alternate available hard links are rejected symmetrically across SemanticMoves, MediaMovesForCandidates, and MediaRelocationPage");
        }

        // 3. Bounded catalog_integrity_history retention preserves active recovery window
        //    while pruning deleted files, superseded epochs, and oversized re-extracted snapshots.
        {
            string histRoot = Path.Combine(folder, "integrity-history-prune");
            Directory.CreateDirectory(histRoot);
            string activeRecovery = Path.Combine(histRoot, "awaiting-recovery.txt");
            string reextracted = Path.Combine(histRoot, "reextracted.txt");
            string deletedFile = Path.Combine(histRoot, "deleted.txt");
            File.WriteAllText(activeRecovery, "active-body");
            File.WriteAllText(reextracted, new string('R', 4096));
            File.WriteAllText(deletedFile, "deleted-body");

            string dbPath = Path.Combine(folder, "history-prune.sqlite");
            var store = new IndexStore(dbPath);
            store.ConfigureAccess([histRoot]);
            await store.IndexMetadataAsync([histRoot], null, CancellationToken.None);
            while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256, CancellationToken.None) > 0) { }

            // Invalidate all 3 via forced gap so they archive epoch 0 and advance content_epoch to 1.
            var gap = new ChangeSnapshot(10, [], [new(histRoot, "usn-gap", 10) { IntegrityGeneration = 10, RevisionDomainChanged = true }]) { JournalIdentity = "hist-j1" };
            await store.PrepareGapRecoveryAsync(gap, [histRoot]);

            // Re-extract reextracted.txt via IndexMetadataAsync + ContinueExtractionAsync, and delete deleted.txt from disk + re-index.
            File.Delete(deletedFile);
            await store.UpdatePathsAsync([reextracted], [histRoot]);
            await store.IndexMetadataAsync([histRoot], null, CancellationToken.None);
            while (await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256, CancellationToken.None) > 0) { }

            // Re-invalidate awaiting-recovery.txt? Keep awaiting-recovery.txt un-extracted (body_stamp = -1)
            // by inserting a stale superseded epoch on reextracted.txt and marking deletedFile missing.
            using (var db = new SqliteConnection($"Data Source={dbPath}"))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = """
                    UPDATE files SET content_epoch=2,body='',body_stamp=-1,body_version=0 WHERE path=$active;
                    DELETE FROM catalog_integrity_history WHERE path=$active;
                    INSERT INTO catalog_integrity_history VALUES($active,0,1,11,'old-epoch',1);
                    INSERT INTO catalog_integrity_history VALUES($active,1,1,1024,$activeBig,1);
                    INSERT OR REPLACE INTO catalog_integrity_history VALUES($reex,0,1,4096,$big,1);
                    DELETE FROM files WHERE path=$del;
                    UPDATE catalog_location SET availability='missing' WHERE path=$del;
                    """;
                cmd.Parameters.AddWithValue("$active", activeRecovery);
                cmd.Parameters.AddWithValue("$reex", reextracted);
                cmd.Parameters.AddWithValue("$del", deletedFile);
                cmd.Parameters.AddWithValue("$activeBig", new string('A', 1024));
                cmd.Parameters.AddWithValue("$big", new string('B', 4096));
                cmd.ExecuteNonQuery();
            }

            int pruned = (await store.CompactCatalogAsync(missingRevisionMaxAge: TimeSpan.FromDays(36500), maxBatch: 64, integrityHistoryMaxRows: 10, integrityHistoryMaxBytes: 512, truncateWal: false)).PrunedRows;
            using (var db = new SqliteConnection($"Data Source={dbPath}"))
            {
                db.Open();
                long Scalar(string sql, string p)
                {
                    using var cmd = db.CreateCommand();
                    cmd.CommandText = sql;
                    cmd.Parameters.AddWithValue("$p", p);
                    return Convert.ToInt64(cmd.ExecuteScalar());
                }
                check(pruned >= 3
                    && Scalar("SELECT count(*) FROM catalog_integrity_history WHERE path=$p", deletedFile) == 0
                    && Scalar("SELECT count(*) FROM catalog_integrity_history WHERE path=$p", reextracted) == 0
                    && Scalar("SELECT count(*) FROM catalog_integrity_history WHERE path=$p AND epoch=1", activeRecovery) == 1
                    && Scalar("SELECT count(*) FROM catalog_integrity_history WHERE path=$p AND epoch=0", activeRecovery) == 0,
                    "PruneIntegrityHistory deletes deleted/re-extracted/superseded snapshots while preserving active recovery epoch");
            }
        }
    }
}
