using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Scout.Core;

public enum DomainMigrationOutcome
{
    AlreadyMigrated,
    NoLegacyData,
    Migrated,
    SkippedDiskSpace,
    SkippedBusy
}

public sealed record DomainMigrationDomainResult(
    string TargetPath,
    DomainMigrationOutcome Outcome,
    int LegacyFilesMigrated,
    long BytesBefore,
    long BytesAfter,
    IReadOnlyDictionary<string, long> VerifiedRowCounts);

public sealed record DomainMigrationReport(
    bool Changed,
    IReadOnlyList<DomainMigrationDomainResult> Domains,
    IReadOnlyList<string> ArchivedLegacyFiles,
    string? Failure = null);

/// <summary>
/// Safe, atomic, idempotent migration from the legacy ~11 SQLite layout to the
/// 4 consolidated domain databases (<c>catalog.sqlite</c>, <c>media.sqlite</c>,
/// preserved <c>semantic-native-*.sqlite</c>/<c>semantic.sqlite</c>, and
/// <c>preferences.sqlite</c>).
/// <para>Legacy files are never mutated during migration; staging copies replay any
/// uncheckpointed WAL, verify <c>PRAGMA integrity_check</c>, <c>foreign_key_check</c>,
/// and exact row counts, atomically promote the target file, and archive migrated
/// legacy files as <c>.bak</c>. Existing <c>semantic.sqlite</c> and
/// <c>semantic-native-*.sqlite</c> vector stores are never modified.</para>
/// </summary>
public static class StorageDomainMigration
{
    internal const long DefaultDiskMarginBytes = 256L * 1024 * 1024;
    const int MigrationSchemaVersion = 1;

    public static DomainMigrationReport MigrateDirectory(
        string dataDirectory,
        Func<string, long>? availableBytes = null,
        CancellationToken token = default,
        long? diskMarginBytes = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        token.ThrowIfCancellationRequested();

        string fullDir = Path.GetFullPath(dataDirectory);
        if (!Directory.Exists(fullDir))
        {
            return new(false, [], []);
        }

        CleanupStaleStagingDirs(fullDir);

        availableBytes ??= dir => new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace;
        long margin = diskMarginBytes ?? DefaultDiskMarginBytes;

        var domainResults = new List<DomainMigrationDomainResult>(3);
        var archived = new List<string>();
        bool anyChanged = false;

        var failures = new List<string>();
        DomainMigrationDomainResult RunDomain(Func<DomainMigrationDomainResult> action, string defaultTarget)
        {
            try
            {
                return action();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add($"{Path.GetFileName(defaultTarget)}: {ex.Message}");
                return new(defaultTarget, DomainMigrationOutcome.SkippedBusy, 0, 0, 0, new Dictionary<string, long>());
            }
        }

        var catalogResult = RunDomain(() => MigrateCatalogDomain(fullDir, availableBytes, margin, archived, token), ScoutStoragePaths.Catalog(fullDir));
        domainResults.Add(catalogResult);
        if (catalogResult.Outcome == DomainMigrationOutcome.Migrated) anyChanged = true;

        var mediaResult = RunDomain(() => MigrateMediaDomain(fullDir, availableBytes, margin, archived, token), ScoutStoragePaths.Media(fullDir));
        domainResults.Add(mediaResult);
        if (mediaResult.Outcome == DomainMigrationOutcome.Migrated) anyChanged = true;

        var prefsResult = RunDomain(() => MigratePreferencesDomain(fullDir, availableBytes, margin, archived, token), ScoutStoragePaths.Preferences(fullDir));
        domainResults.Add(prefsResult);
        if (prefsResult.Outcome == DomainMigrationOutcome.Migrated) anyChanged = true;

        string? failure = failures.Count > 0 ? string.Join(" | ", failures) : null;
        return new(anyChanged, domainResults, archived, failure);
    }

    public static bool NeedsCatalogMigration(string dataDirectory)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory) || !Directory.Exists(dataDirectory))
        {
            return false;
        }
        string fullDir = Path.GetFullPath(dataDirectory);
        string target = ScoutStoragePaths.Catalog(fullDir);
        string[] legacy =
        [
            Path.Combine(fullDir, ScoutStoragePaths.LegacyIndexFileName),
            Path.Combine(fullDir, ScoutStoragePaths.LegacyIndexFileName + ScoutStoragePaths.LegacyWorkGraphSuffix),
            Path.Combine(fullDir, ScoutStoragePaths.LegacyIndexFileName + ScoutStoragePaths.LegacyWorkGraphSuffix + ScoutStoragePaths.LegacyMftSuffix),
            Path.Combine(fullDir, ScoutStoragePaths.LegacyChangesFileName),
            Path.Combine(fullDir, ScoutStoragePaths.LegacyContentHashesFileName),
            Path.Combine(fullDir, ScoutStoragePaths.LegacySemanticJobsFileName)
        ];
        if (!legacy.Any(File.Exists))
        {
            return false;
        }
        return !File.Exists(target) || !HasMigrationReceipt(target, "catalog");
    }

    static DomainMigrationDomainResult MigrateCatalogDomain(
        string dataDir,
        Func<string, long> availableBytes,
        long diskMarginBytes,
        List<string> archived,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string target = ScoutStoragePaths.Catalog(dataDir);
        string legacyIndex = Path.Combine(dataDir, ScoutStoragePaths.LegacyIndexFileName);
        string legacyWorkGraph = legacyIndex + ScoutStoragePaths.LegacyWorkGraphSuffix;
        string legacyMft = legacyWorkGraph + ScoutStoragePaths.LegacyMftSuffix;
        string legacyChanges = Path.Combine(dataDir, ScoutStoragePaths.LegacyChangesFileName);
        string legacyHashes = Path.Combine(dataDir, ScoutStoragePaths.LegacyContentHashesFileName);
        string legacyJobs = Path.Combine(dataDir, ScoutStoragePaths.LegacySemanticJobsFileName);

        string[] allSources = [legacyIndex, legacyWorkGraph, legacyMft, legacyChanges, legacyHashes, legacyJobs];
        string[] existingSources = allSources.Where(File.Exists).ToArray();

        if (File.Exists(target) && HasMigrationReceipt(target, "catalog"))
        {
            ArchiveLegacySources(existingSources, archived);
            return new(target, DomainMigrationOutcome.AlreadyMigrated, 0, FileSizeWithWal(target), FileSizeWithWal(target), new Dictionary<string, long>());
        }

        if (existingSources.Length == 0)
        {
            return new(target, File.Exists(target) ? DomainMigrationOutcome.AlreadyMigrated : DomainMigrationOutcome.NoLegacyData, 0, 0, 0, new Dictionary<string, long>());
        }

        bool mergeUnreceiptedTarget = File.Exists(target);
        long bytesBefore = existingSources.Sum(FileSizeWithWal) + (mergeUnreceiptedTarget ? FileSizeWithWal(target) : 0);
        if (availableBytes(dataDir) < bytesBefore + diskMarginBytes)
        {
            return new(target, DomainMigrationOutcome.SkippedDiskSpace, 0, bytesBefore, 0, new Dictionary<string, long>());
        }

        string stagingDir = CreateStagingDir(dataDir);
        try
        {
            string stagingTarget = Path.Combine(stagingDir, ScoutStoragePaths.CatalogFileName);
            var expectedCounts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

            if (File.Exists(legacyIndex))
            {
                CopyDatabaseWithWal(legacyIndex, stagingTarget);
                ReplayWalAndReadSourceCounts(stagingTarget,
                [
                    "files", "catalog_volume", "catalog_instance", "catalog_location", "catalog_revision",
                    "catalog_content", "catalog_revision_content", "catalog_source_revision",
                    "catalog_integrity_history", "catalog_body_history", "catalog_folders",
                    "catalog_extraction", "catalog_repair_attempt"
                ], expectedCounts, out long bodyChars);
                expectedCounts["__files_body_chars"] = bodyChars;
                _ = new IndexStore(stagingTarget);
                _ = new DurableWorkGraph(stagingTarget);
            }
            else
            {
                using (var fresh = OpenFreshIncremental(stagingTarget)) { }
                _ = new IndexStore(stagingTarget);
                _ = new DurableWorkGraph(stagingTarget);
            }

            if (File.Exists(legacyChanges))
            {
                string staged = StageCopy(legacyChanges, stagingDir, "changes.sqlite");
                var counts = ReplayWalAndReadSourceCounts(staged,
                [
                    "change_clock", "change_events", "change_content_events", "change_gaps",
                    "change_integrity_gaps", "change_cursor", "change_identity", "ntfs_cursor", "change_dispatch_cursor"
                ], expectedCounts, out _);
                new ChangeJournal(stagingTarget).DisposeAsync().AsTask().GetAwaiter().GetResult();
                MergeTablesFromSource(stagingTarget, staged,
                [
                    ("change_clock", true),
                    ("change_events", false),
                    ("change_content_events", false),
                    ("change_gaps", true),
                    ("change_integrity_gaps", true),
                    ("change_cursor", true),
                    ("change_identity", true),
                    ("ntfs_cursor", true),
                    ("change_dispatch_cursor", true)
                ], token);
            }

            if (File.Exists(legacyHashes))
            {
                string staged = StageCopy(legacyHashes, stagingDir, "content-hashes.sqlite");
                ReplayWalAndReadSourceCounts(staged, ["file_hash_checkpoint", "file_hash_publication"], expectedCounts, out _);
                _ = new ResumableFileHashStore(stagingTarget);
                MergeTablesFromSource(stagingTarget, staged,
                [
                    ("file_hash_checkpoint", true),
                    ("file_hash_publication", true)
                ], token);
            }

            if (File.Exists(legacyMft))
            {
                string staged = StageCopy(legacyMft, stagingDir, "mft.sqlite");
                ReplayWalAndReadSourceCounts(staged, ["discovery_cursor", "discovery_record"], expectedCounts, out _);
                EnsureMftSchema(stagingTarget);
                MergeTablesFromSource(stagingTarget, staged,
                [
                    ("discovery_cursor", true),
                    ("discovery_record", true)
                ], token);
            }

            if (File.Exists(legacyWorkGraph))
            {
                string staged = StageCopy(legacyWorkGraph, stagingDir, "work-graph.sqlite");
                ReplayWalAndReadSourceCounts(staged,
                [
                    "work_node", "work_edge", "work_outbox", "work_owner", "work_source",
                    "work_schedule", "work_cost_sample", "work_scheduler_meta",
                    "work_dispatch_order", "work_dispatch_lane", "work_inference_lane",
                    "work_recovery_cursor", "work_recovery_family_cursor", "work_retirement_cursor"
                ], expectedCounts, out _);
                MergeWorkGraphFromSource(stagingTarget, staged, token);
            }

            long mergedJobsExpected = 0;
            if (File.Exists(legacyJobs))
            {
                string staged = StageCopy(legacyJobs, stagingDir, "semantic-jobs.sqlite");
                var jobTableCounts = ReplayWalAndReadSourceCounts(staged, ["semantic_cursor", "semantic_session"], new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase), out _);
                if (jobTableCounts.TryGetValue("semantic_cursor", out long cursorCount))
                {
                    expectedCounts["work_profile_cursor"] = expectedCounts.GetValueOrDefault("work_profile_cursor") + cursorCount;
                }
                if (jobTableCounts.TryGetValue("semantic_session", out long sessionCount))
                {
                    expectedCounts["work_session"] = expectedCounts.GetValueOrDefault("work_session") + sessionCount;
                }
                mergedJobsExpected = MergeSemanticJobsIntoWorkGraph(stagingTarget, staged, token);
            }

            if (mergeUnreceiptedTarget && File.Exists(target))
            {
                new ChangeJournal(stagingTarget).DisposeAsync().AsTask().GetAwaiter().GetResult();
                _ = new ResumableFileHashStore(stagingTarget);
                EnsureMftSchema(stagingTarget);
                string stagedPartial = StageCopy(target, stagingDir, "partial-catalog.sqlite");
                var partialCounts = ReplayWalAndReadSourceCounts(stagedPartial,
                [
                    "files", "file_hash_checkpoint", "file_hash_publication", "work_node", "work_source",
                    "work_profile_cursor", "work_session", "change_events", "discovery_record"
                ], new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase), out long partialBodyChars);
                foreach (var (tbl, cnt) in partialCounts)
                {
                    if (cnt > expectedCounts.GetValueOrDefault(tbl)) expectedCounts[tbl] = cnt;
                }
                if (partialBodyChars > expectedCounts.GetValueOrDefault("__files_body_chars"))
                {
                    expectedCounts["__files_body_chars"] = partialBodyChars;
                }
                MergeTablesFromSource(stagingTarget, stagedPartial,
                [
                    ("files", false),
                    ("catalog_volume", false),
                    ("catalog_instance", false),
                    ("catalog_location", false),
                    ("catalog_revision", false),
                    ("catalog_content", false),
                    ("catalog_revision_content", false),
                    ("catalog_source_revision", false),
                    ("catalog_integrity_history", false),
                    ("catalog_body_history", false),
                    ("catalog_folders", false),
                    ("catalog_extraction", false),
                    ("catalog_repair_attempt", false),
                    ("change_clock", false),
                    ("change_events", false),
                    ("change_content_events", false),
                    ("change_gaps", false),
                    ("change_integrity_gaps", false),
                    ("change_cursor", false),
                    ("change_identity", false),
                    ("ntfs_cursor", false),
                    ("change_dispatch_cursor", false),
                    ("file_hash_checkpoint", true),
                    ("file_hash_publication", true),
                    ("discovery_cursor", false),
                    ("discovery_record", false),
                    ("work_source", true),
                    ("work_node", true),
                    ("work_edge", false),
                    ("work_outbox", true),
                    ("work_owner", true),
                    ("work_schedule", true),
                    ("work_profile_cursor", true),
                    ("work_session", true)
                ], token);
            }

            VerifyDatabaseIntegrity(stagingTarget);
            var verifiedCounts = VerifyRowCounts(stagingTarget, expectedCounts, checkBodyChars: expectedCounts.ContainsKey("__files_body_chars"));
            if (mergedJobsExpected > 0)
            {
                verifiedCounts["__semantic_jobs_merged"] = mergedJobsExpected;
            }

            WriteMigrationReceipt(stagingTarget, "catalog", string.Join(",", existingSources.Select(Path.GetFileName)));
            if (mergeUnreceiptedTarget && !ArchiveUnreceiptedPartialTarget(target, archived))
            {
                return new(target, DomainMigrationOutcome.SkippedBusy, 0, bytesBefore, 0, new Dictionary<string, long>());
            }
            PromoteStagingDatabase(stagingTarget, target);
            ArchiveLegacySources(existingSources, archived);

            long bytesAfter = FileSizeWithWal(target);
            return new(target, DomainMigrationOutcome.Migrated, existingSources.Length, bytesBefore, bytesAfter, verifiedCounts);
        }
        catch (SqliteException ex) when (DurableWorkGraph.IsTransientBusy(ex))
        {
            return new(target, DomainMigrationOutcome.SkippedBusy, 0, bytesBefore, 0, new Dictionary<string, long>());
        }
        finally
        {
            CleanupStagingDir(stagingDir);
        }
    }

    static DomainMigrationDomainResult MigrateMediaDomain(
        string dataDir,
        Func<string, long> availableBytes,
        long diskMarginBytes,
        List<string> archived,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string target = ScoutStoragePaths.Media(dataDir);
        string legacyPdfPages = Path.Combine(dataDir, ScoutStoragePaths.LegacyIndexFileName + ScoutStoragePaths.LegacyPdfPagesSuffix);
        string altLegacyPdfPages = Path.Combine(dataDir, "pdf-pages.sqlite");
        if (!File.Exists(legacyPdfPages) && File.Exists(altLegacyPdfPages))
        {
            legacyPdfPages = altLegacyPdfPages;
        }
        string legacyTranscripts = Path.Combine(dataDir, ScoutStoragePaths.LegacyTranscriptsFileName);
        string legacyMultimodal = Path.Combine(dataDir, ScoutStoragePaths.LegacySemanticMultimodalFileName);

        string[] existingSources = new[] { legacyPdfPages, legacyTranscripts, legacyMultimodal }.Where(File.Exists).ToArray();

        if (File.Exists(target) && HasMigrationReceipt(target, "media"))
        {
            ArchiveLegacySources(existingSources, archived);
            return new(target, DomainMigrationOutcome.AlreadyMigrated, 0, FileSizeWithWal(target), FileSizeWithWal(target), new Dictionary<string, long>());
        }

        if (existingSources.Length == 0)
        {
            return new(target, File.Exists(target) ? DomainMigrationOutcome.AlreadyMigrated : DomainMigrationOutcome.NoLegacyData, 0, 0, 0, new Dictionary<string, long>());
        }

        bool mergeUnreceiptedTarget = File.Exists(target);
        long bytesBefore = existingSources.Sum(FileSizeWithWal) + (mergeUnreceiptedTarget ? FileSizeWithWal(target) : 0);
        if (availableBytes(dataDir) < bytesBefore + diskMarginBytes)
        {
            return new(target, DomainMigrationOutcome.SkippedDiskSpace, 0, bytesBefore, 0, new Dictionary<string, long>());
        }

        string stagingDir = CreateStagingDir(dataDir);
        try
        {
            string stagingTarget = Path.Combine(stagingDir, ScoutStoragePaths.MediaFileName);
            using (var fresh = OpenFreshIncremental(stagingTarget)) { }
            _ = new PdfPageTextStore(stagingTarget);
            _ = new TranscriptStore(stagingTarget);
            _ = new MultimodalStore(stagingTarget);

            var expectedCounts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var distinctRevisionPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var distinctProofPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (File.Exists(legacyPdfPages))
            {
                string staged = StageCopy(legacyPdfPages, stagingDir, "pdf-pages.sqlite");
                ReplayWalAndReadSourceCounts(staged,
                [
                    "pdf_sources", "pdf_text_continuation", "pdf_pages", "pdf_page_ocr", "pdf_legacy_ocr_archive"
                ], expectedCounts, out _);
                CollectDistinctPaths(staged, "derived_revision", distinctRevisionPaths);
                CollectDistinctPaths(staged, "derived_source_proof", distinctProofPaths);
                MergeTablesFromSource(stagingTarget, staged,
                [
                    ("pdf_sources", true),
                    ("pdf_text_continuation", true),
                    ("pdf_pages", true),
                    ("pdf_page_ocr", true),
                    ("pdf_legacy_ocr_archive", true)
                ], token);
                MergeDerivedCoordinationTables(stagingTarget, staged, token);
            }

            if (File.Exists(legacyTranscripts))
            {
                string staged = StageCopy(legacyTranscripts, stagingDir, "transcripts.sqlite");
                ReplayWalAndReadSourceCounts(staged, ["transcript_window", "transcript_legacy_archive"], expectedCounts, out _);
                CollectDistinctPaths(staged, "derived_revision", distinctRevisionPaths);
                CollectDistinctPaths(staged, "derived_source_proof", distinctProofPaths);
                MergeTablesFromSource(stagingTarget, staged,
                [
                    ("transcript_window", true),
                    ("transcript_legacy_archive", true)
                ], token);
                MergeDerivedCoordinationTables(stagingTarget, staged, token);
            }

            if (File.Exists(legacyMultimodal))
            {
                string staged = StageCopy(legacyMultimodal, stagingDir, "semantic-multimodal.sqlite");
                ReplayWalAndReadSourceCounts(staged,
                [
                    "media_documents", "media_units", "pdf_progress", "media_cache",
                    "media_prune_cursor", "media_timeline", "pdf_ocr_pending"
                ], expectedCounts, out _);
                CollectDistinctPaths(staged, "derived_revision", distinctRevisionPaths);
                CollectDistinctPaths(staged, "derived_source_proof", distinctProofPaths);
                MergeTablesFromSource(stagingTarget, staged,
                [
                    ("media_documents", true),
                    ("media_units", true),
                    ("pdf_progress", true),
                    ("media_cache", true),
                    ("media_prune_cursor", true),
                    ("media_timeline", true),
                    ("pdf_ocr_pending", true)
                ], token);
                MergeDerivedCoordinationTables(stagingTarget, staged, token);
            }

            if (mergeUnreceiptedTarget && File.Exists(target))
            {
                string stagedPartial = StageCopy(target, stagingDir, "partial-media.sqlite");
                var partialCounts = ReplayWalAndReadSourceCounts(stagedPartial,
                [
                    "pdf_sources", "pdf_text_continuation", "pdf_pages", "pdf_page_ocr", "pdf_legacy_ocr_archive",
                    "transcript_window", "transcript_legacy_archive",
                    "media_documents", "media_units", "pdf_progress", "media_cache",
                    "media_prune_cursor", "media_timeline", "pdf_ocr_pending"
                ], new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase), out _);
                foreach (var (tbl, cnt) in partialCounts)
                {
                    if (cnt > expectedCounts.GetValueOrDefault(tbl)) expectedCounts[tbl] = cnt;
                }
                CollectDistinctPaths(stagedPartial, "derived_revision", distinctRevisionPaths);
                CollectDistinctPaths(stagedPartial, "derived_source_proof", distinctProofPaths);
                MergeTablesFromSource(stagingTarget, stagedPartial,
                [
                    ("pdf_sources", true),
                    ("pdf_text_continuation", true),
                    ("pdf_pages", true),
                    ("pdf_page_ocr", true),
                    ("pdf_legacy_ocr_archive", true),
                    ("transcript_window", true),
                    ("transcript_legacy_archive", true),
                    ("media_documents", true),
                    ("media_units", true),
                    ("pdf_progress", true),
                    ("media_cache", true),
                    ("media_prune_cursor", true),
                    ("media_timeline", true),
                    ("pdf_ocr_pending", true)
                ], token);
                MergeDerivedCoordinationTables(stagingTarget, stagedPartial, token);
            }

            if (distinctRevisionPaths.Count > 0) expectedCounts["derived_revision"] = distinctRevisionPaths.Count;
            if (distinctProofPaths.Count > 0) expectedCounts["derived_source_proof"] = distinctProofPaths.Count;

            VerifyDatabaseIntegrity(stagingTarget);
            var verifiedCounts = VerifyRowCounts(stagingTarget, expectedCounts, checkBodyChars: false);

            WriteMigrationReceipt(stagingTarget, "media", string.Join(",", existingSources.Select(Path.GetFileName)));
            if (mergeUnreceiptedTarget && !ArchiveUnreceiptedPartialTarget(target, archived))
            {
                return new(target, DomainMigrationOutcome.SkippedBusy, 0, bytesBefore, 0, new Dictionary<string, long>());
            }
            PromoteStagingDatabase(stagingTarget, target);
            ArchiveLegacySources(existingSources, archived);

            long bytesAfter = FileSizeWithWal(target);
            return new(target, DomainMigrationOutcome.Migrated, existingSources.Length, bytesBefore, bytesAfter, verifiedCounts);
        }
        catch (SqliteException ex) when (DurableWorkGraph.IsTransientBusy(ex))
        {
            return new(target, DomainMigrationOutcome.SkippedBusy, 0, bytesBefore, 0, new Dictionary<string, long>());
        }
        finally
        {
            CleanupStagingDir(stagingDir);
        }
    }

    static DomainMigrationDomainResult MigratePreferencesDomain(
        string dataDir,
        Func<string, long> availableBytes,
        long diskMarginBytes,
        List<string> archived,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string target = ScoutStoragePaths.Preferences(dataDir);
        string legacyPrefs = Path.Combine(dataDir, ScoutStoragePaths.LegacyQueryPreferencesFileName);

        if (File.Exists(target) && HasMigrationReceipt(target, "preferences"))
        {
            if (File.Exists(legacyPrefs)) ArchiveLegacySources([legacyPrefs], archived);
            return new(target, DomainMigrationOutcome.AlreadyMigrated, 0, FileSizeWithWal(target), FileSizeWithWal(target), new Dictionary<string, long>());
        }

        if (!File.Exists(legacyPrefs))
        {
            return new(target, File.Exists(target) ? DomainMigrationOutcome.AlreadyMigrated : DomainMigrationOutcome.NoLegacyData, 0, 0, 0, new Dictionary<string, long>());
        }

        bool mergeUnreceiptedTarget = File.Exists(target);
        long bytesBefore = FileSizeWithWal(legacyPrefs) + (mergeUnreceiptedTarget ? FileSizeWithWal(target) : 0);
        if (availableBytes(dataDir) < bytesBefore + diskMarginBytes)
        {
            return new(target, DomainMigrationOutcome.SkippedDiskSpace, 0, bytesBefore, 0, new Dictionary<string, long>());
        }

        string stagingDir = CreateStagingDir(dataDir);
        try
        {
            string stagingTarget = Path.Combine(stagingDir, ScoutStoragePaths.PreferencesFileName);
            using (var fresh = OpenFreshIncremental(stagingTarget)) { }
            _ = new QueryAffinityStore(stagingTarget);

            var expectedCounts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            string staged = StageCopy(legacyPrefs, stagingDir, "query-preferences.sqlite");
            ReplayWalAndReadSourceCounts(staged, ["query_affinity"], expectedCounts, out _);
            MergeTablesFromSource(stagingTarget, staged, [("query_affinity", true)], token);
            if (mergeUnreceiptedTarget && File.Exists(target))
            {
                string stagedPartial = StageCopy(target, stagingDir, "partial-preferences.sqlite");
                var partialCounts = ReplayWalAndReadSourceCounts(stagedPartial, ["query_affinity"], new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase), out _);
                if (partialCounts.TryGetValue("query_affinity", out long partialPrefCount) && partialPrefCount > expectedCounts.GetValueOrDefault("query_affinity"))
                {
                    expectedCounts["query_affinity"] = partialPrefCount;
                }
                MergeTablesFromSource(stagingTarget, stagedPartial, [("query_affinity", true)], token);
            }

            string catalogPath = ScoutStoragePaths.Catalog(dataDir);
            if (File.Exists(catalogPath))
            {
                var metaGen = new IndexStore(catalogPath, readOnly: true).MetadataGeneration();
                if (!string.IsNullOrEmpty(metaGen.Identity))
                {
                    string legacyIndexPath = Path.Combine(dataDir, ScoutStoragePaths.LegacyIndexFileName);
                    string oldScope = ComputeQueryAffinityScope(legacyIndexPath, metaGen.Identity);
                    string newScope = ComputeQueryAffinityScope(catalogPath, metaGen.Identity);
                    if (!string.Equals(oldScope, newScope, StringComparison.Ordinal))
                    {
                        RemapQueryAffinityScope(stagingTarget, oldScope, newScope);
                    }
                }
            }

            VerifyDatabaseIntegrity(stagingTarget);
            var verifiedCounts = VerifyRowCounts(stagingTarget, expectedCounts, checkBodyChars: false);

            WriteMigrationReceipt(stagingTarget, "preferences", ScoutStoragePaths.LegacyQueryPreferencesFileName);
            if (mergeUnreceiptedTarget && !ArchiveUnreceiptedPartialTarget(target, archived))
            {
                return new(target, DomainMigrationOutcome.SkippedBusy, 0, bytesBefore, 0, new Dictionary<string, long>());
            }
            PromoteStagingDatabase(stagingTarget, target);
            ArchiveLegacySources([legacyPrefs], archived);

            long bytesAfter = FileSizeWithWal(target);
            return new(target, DomainMigrationOutcome.Migrated, 1, bytesBefore, bytesAfter, verifiedCounts);
        }
        catch (SqliteException ex) when (DurableWorkGraph.IsTransientBusy(ex))
        {
            return new(target, DomainMigrationOutcome.SkippedBusy, 0, bytesBefore, 0, new Dictionary<string, long>());
        }
        finally
        {
            CleanupStagingDir(stagingDir);
        }
    }

    static SqliteConnection OpenFreshIncremental(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 10 }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA auto_vacuum=INCREMENTAL; PRAGMA journal_mode=WAL;";
        cmd.ExecuteNonQuery();
        return db;
    }

    static void CleanupStaleStagingDirs(string dataDir)
    {
        try
        {
            foreach (string dir in Directory.GetDirectories(dataDir, ".migration-staging-*"))
            {
                try { Directory.Delete(dir, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static string CreateStagingDir(string dataDir)
    {
        string dir = Path.Combine(dataDir, ".migration-staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static void CleanupStagingDir(string stagingDir)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static string StageCopy(string sourcePath, string stagingDir, string fileName)
    {
        string dest = Path.Combine(stagingDir, fileName);
        CopyDatabaseWithWal(sourcePath, dest);
        return dest;
    }

    static void CopyDatabaseWithWal(string sourcePath, string destPath)
    {
        CopyFileShared(sourcePath, destPath);
        string wal = sourcePath + "-wal";
        if (File.Exists(wal))
        {
            CopyFileShared(wal, destPath + "-wal");
        }
    }

    static void CopyFileShared(string sourcePath, string destPath)
    {
        using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var output = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
        input.CopyTo(output, 1024 * 1024);
    }

    static Dictionary<string, long> ReplayWalAndReadSourceCounts(
        string stagedPath,
        string[] tables,
        Dictionary<string, long> accumulator,
        out long filesBodyChars)
    {
        filesBodyChars = 0;
        var counts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = stagedPath, Pooling = false, DefaultTimeout = 10 }.ToString());
        db.Open();
        using (var checkpoint = db.CreateCommand())
        {
            checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            checkpoint.ExecuteNonQuery();
        }
        var existing = ReadTableNames(db);
        foreach (string table in tables)
        {
            if (!existing.Contains(table)) continue;
            using var cmd = db.CreateCommand();
            cmd.CommandText = $"SELECT count(*) FROM {table}";
            long count = Convert.ToInt64(cmd.ExecuteScalar());
            counts[table] = count;
            accumulator[table] = accumulator.GetValueOrDefault(table) + count;
        }
        if (existing.Contains("files"))
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT coalesce(sum(length(body)), 0) FROM files";
            filesBodyChars = Convert.ToInt64(cmd.ExecuteScalar());
        }
        return counts;
    }

    static void CollectDistinctPaths(string stagedPath, string table, HashSet<string> paths)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = stagedPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        if (!ReadTableNames(db).Contains(table)) return;
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"SELECT path FROM {table}";
        using var rows = cmd.ExecuteReader();
        while (rows.Read())
        {
            if (!rows.IsDBNull(0)) paths.Add(rows.GetString(0));
        }
    }

    static void MergeTablesFromSource(
        string targetPath,
        string sourcePath,
        IReadOnlyList<(string Table, bool Replace)> tables,
        CancellationToken token)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = targetPath, Pooling = false, DefaultTimeout = 10 }.ToString());
        db.Open();
        using (var attach = db.CreateCommand())
        {
            attach.CommandText = "ATTACH DATABASE $src AS src_db;";
            attach.Parameters.AddWithValue("$src", sourcePath);
            attach.ExecuteNonQuery();
        }
        try
        {
            var srcTables = ReadTableNames(db, "src_db");
            var dstTables = ReadTableNames(db, "main");
            using var tx = db.BeginTransaction();
            foreach (var (table, replace) in tables)
            {
                token.ThrowIfCancellationRequested();
                if (!srcTables.Contains(table) || !dstTables.Contains(table)) continue;
                var srcCols = ReadColumns(db, "src_db", table);
                var dstCols = ReadColumns(db, "main", table);
                var common = srcCols.Where(dstCols.Contains).ToArray();
                if (common.Length == 0) continue;
                string colList = string.Join(", ", common);
                string conflict = replace ? "INSERT OR REPLACE" : "INSERT OR IGNORE";
                using var copy = db.CreateCommand();
                copy.Transaction = tx;
                copy.CommandText = $"{conflict} INTO main.{table}({colList}) SELECT {colList} FROM src_db.{table};";
                copy.ExecuteNonQuery();
            }
            tx.Commit();
        }
        finally
        {
            using var detach = db.CreateCommand();
            detach.CommandText = "DETACH DATABASE src_db;";
            detach.ExecuteNonQuery();
        }
    }

    static void MergeDerivedCoordinationTables(string targetPath, string sourcePath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = targetPath, Pooling = false, DefaultTimeout = 10 }.ToString());
        db.Open();
        using (var attach = db.CreateCommand())
        {
            attach.CommandText = "ATTACH DATABASE $src AS src_db;";
            attach.Parameters.AddWithValue("$src", sourcePath);
            attach.ExecuteNonQuery();
        }
        try
        {
            var srcTables = ReadTableNames(db, "src_db");
            using var tx = db.BeginTransaction();
            if (srcTables.Contains("derived_revision"))
            {
                using var cmd = db.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO main.derived_revision(path, epoch)
                    SELECT path, epoch FROM src_db.derived_revision
                    WHERE true
                    ON CONFLICT(path) DO UPDATE SET epoch = MAX(derived_revision.epoch, excluded.epoch);
                    """;
                cmd.ExecuteNonQuery();
            }
            if (srcTables.Contains("derived_source_proof"))
            {
                var cols = ReadColumns(db, "src_db", "derived_source_proof");
                string epochExpr = cols.Contains("epoch") ? "epoch" : "0";
                using var cmd = db.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = $"""
                    INSERT INTO main.derived_source_proof(path, stamp, bytes, hash, epoch)
                    SELECT path, stamp, bytes, hash, {epochExpr} FROM src_db.derived_source_proof
                    WHERE true
                    ON CONFLICT(path) DO UPDATE SET
                        stamp = CASE WHEN excluded.epoch > derived_source_proof.epoch OR (excluded.epoch = derived_source_proof.epoch AND excluded.stamp >= derived_source_proof.stamp) THEN excluded.stamp ELSE derived_source_proof.stamp END,
                        bytes = CASE WHEN excluded.epoch > derived_source_proof.epoch OR (excluded.epoch = derived_source_proof.epoch AND excluded.stamp >= derived_source_proof.stamp) THEN excluded.bytes ELSE derived_source_proof.bytes END,
                        hash = CASE WHEN excluded.epoch > derived_source_proof.epoch OR (excluded.epoch = derived_source_proof.epoch AND excluded.stamp >= derived_source_proof.stamp) THEN excluded.hash ELSE derived_source_proof.hash END,
                        epoch = MAX(derived_source_proof.epoch, excluded.epoch);
                    """;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
        finally
        {
            using var detach = db.CreateCommand();
            detach.CommandText = "DETACH DATABASE src_db;";
            detach.ExecuteNonQuery();
        }
    }

    static void MergeWorkGraphFromSource(string targetPath, string sourcePath, CancellationToken token)
    {
        MergeTablesFromSource(targetPath, sourcePath,
        [
            ("work_node", false),
            ("work_edge", false),
            ("work_outbox", false),
            ("work_owner", false),
            ("work_source", false),
            ("work_schedule", false),
            ("work_cost_sample", false),
            ("work_scheduler_meta", false),
            ("work_dispatch_order", false),
            ("work_dispatch_lane", false),
            ("work_inference_lane", false),
            ("work_recovery_cursor", false),
            ("work_recovery_family_cursor", false),
            ("work_retirement_cursor", false)
        ], token);
    }

    static long MergeSemanticJobsIntoWorkGraph(string targetPath, string jobsSourcePath, CancellationToken token)
    {
        using var dst = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = targetPath, Pooling = false, DefaultTimeout = 10 }.ToString());
        dst.Open();
        using var src = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = jobsSourcePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 10 }.ToString());
        src.Open();

        var srcTables = ReadTableNames(src);
        using var tx = dst.BeginTransaction();

        if (srcTables.Contains("semantic_scheduler"))
        {
            using var readPaused = src.CreateCommand();
            readPaused.CommandText = "SELECT paused FROM semantic_scheduler WHERE id=1";
            if (readPaused.ExecuteScalar() is long p && p != 0)
            {
                using var setPaused = dst.CreateCommand();
                setPaused.Transaction = tx;
                setPaused.CommandText = "INSERT INTO work_scheduler_meta(key,value) VALUES('paused',1) ON CONFLICT(key) DO UPDATE SET value=1";
                setPaused.ExecuteNonQuery();
            }
        }

        if (srcTables.Contains("semantic_cursor"))
        {
            using var readCursor = src.CreateCommand();
            readCursor.CommandText = "SELECT profile, path FROM semantic_cursor WHERE path IS NOT NULL";
            using var rows = readCursor.ExecuteReader();
            using var insCursor = dst.CreateCommand();
            insCursor.Transaction = tx;
            insCursor.CommandText = "INSERT OR IGNORE INTO work_profile_cursor(profile, path) VALUES($p, $path)";
            var pParam = insCursor.Parameters.Add("$p", SqliteType.Text);
            var pathParam = insCursor.Parameters.Add("$path", SqliteType.Text);
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                pParam.Value = rows.GetString(0);
                pathParam.Value = rows.GetString(1);
                insCursor.ExecuteNonQuery();
            }
        }

        if (srcTables.Contains("semantic_session"))
        {
            using var readSession = src.CreateCommand();
            readSession.CommandText = "SELECT id, started_ms, last_ms, state, snapshot_json FROM semantic_session ORDER BY started_ms DESC";
            using var rows = readSession.ExecuteReader();
            using var insSession = dst.CreateCommand();
            insSession.Transaction = tx;
            insSession.CommandText = "INSERT OR IGNORE INTO work_session(id, started_ms, last_ms, state, snapshot_json) VALUES($i, $s, $l, $t, $j)";
            var iP = insSession.Parameters.Add("$i", SqliteType.Text);
            var sP = insSession.Parameters.Add("$s", SqliteType.Integer);
            var lP = insSession.Parameters.Add("$l", SqliteType.Integer);
            var tP = insSession.Parameters.Add("$t", SqliteType.Text);
            var jP = insSession.Parameters.Add("$j", SqliteType.Text);
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                iP.Value = rows.GetString(0);
                sP.Value = rows.GetInt64(1);
                lP.Value = rows.GetInt64(2);
                tP.Value = rows.GetString(3);
                jP.Value = rows.GetString(4);
                insSession.ExecuteNonQuery();
            }
        }

        long mergedJobs = 0;
        if (srcTables.Contains("semantic_job"))
        {
            bool hasInputPlan = srcTables.Contains("semantic_input_plan");
            using (var idxCmd = dst.CreateCommand())
            {
                idxCmd.Transaction = tx;
                idxCmd.CommandText = "CREATE INDEX IF NOT EXISTS idx_migration_work_node_source_stage ON work_node(source, stage);";
                idxCmd.ExecuteNonQuery();
            }

            var existingSourcesByRev = new Dictionary<(string Path, long Stamp, long Bytes, int Epoch), List<(string Source, string Profile)>>();
            using (var readExisting = dst.CreateCommand())
            {
                readExisting.Transaction = tx;
                readExisting.CommandText = "SELECT source, path, stamp, bytes, epoch, profile FROM work_source WHERE path IS NOT NULL AND profile IS NOT NULL";
                using var existingRows = readExisting.ExecuteReader();
                while (existingRows.Read())
                {
                    token.ThrowIfCancellationRequested();
                    string srcId = existingRows.GetString(0);
                    string p = existingRows.GetString(1).ToUpperInvariant();
                    long s = existingRows.IsDBNull(2) ? 0 : existingRows.GetInt64(2);
                    long b = existingRows.IsDBNull(3) ? 0 : existingRows.GetInt64(3);
                    int e = existingRows.IsDBNull(4) ? 0 : existingRows.GetInt32(4);
                    string prof = existingRows.GetString(5);
                    var key = (p, s, b, e);
                    if (!existingSourcesByRev.TryGetValue(key, out var list))
                    {
                        list = new List<(string Source, string Profile)>(1);
                        existingSourcesByRev[key] = list;
                    }
                    list.Add((srcId, prof));
                }
            }

            string? FindExistingSource(string path, long stamp, long bytes, int epoch, string profile)
            {
                if (!existingSourcesByRev.TryGetValue((path.ToUpperInvariant(), stamp, bytes, epoch), out var candidates))
                {
                    return null;
                }
                for (int i = 0; i < candidates.Count; i++)
                {
                    string candidateProfile = candidates[i].Profile;
                    if (string.Equals(candidateProfile, profile, StringComparison.Ordinal)
                        || (candidateProfile.Length > profile.Length
                            && candidateProfile[profile.Length] == '|'
                            && candidateProfile.StartsWith(profile, StringComparison.Ordinal)))
                    {
                        return candidates[i].Source;
                    }
                }
                return null;
            }

            using var updateExisting = dst.CreateCommand();
            updateExisting.Transaction = tx;
            updateExisting.CommandText = """
                UPDATE work_source
                SET created_ms = CASE WHEN created_ms = 0 THEN $created ELSE MIN(created_ms, $created) END,
                    updated_ms = MAX(updated_ms, $updated),
                    input_plan_json = COALESCE(input_plan_json, $plan)
                WHERE source = $source;
                UPDATE work_node
                SET checkpoint = MAX(checkpoint, $checkpoint),
                    updated_ms = MAX(updated_ms, $updated),
                    error = COALESCE(error, $error),
                    retry_at = MAX(retry_at, $retry)
                WHERE source = $source AND stage IN ('embedding', 'media');
                """;
            var ueSource = updateExisting.Parameters.Add("$source", SqliteType.Text);
            var ueCreated = updateExisting.Parameters.Add("$created", SqliteType.Integer);
            var ueUpdated = updateExisting.Parameters.Add("$updated", SqliteType.Integer);
            var uePlan = updateExisting.Parameters.Add("$plan", SqliteType.Text);
            var ueCheckpoint = updateExisting.Parameters.Add("$checkpoint", SqliteType.Integer);
            var ueError = updateExisting.Parameters.Add("$error", SqliteType.Text);
            var ueRetry = updateExisting.Parameters.Add("$retry", SqliteType.Integer);

            using var insertNew = dst.CreateCommand();
            insertNew.Transaction = tx;
            insertNew.CommandText = """
                INSERT OR IGNORE INTO work_source(source,path,title,root,stamp,bytes,epoch,profile,document,content_version,characters,created_ms,updated_ms,input_plan_json)
                VALUES($source,$path,$title,$root,$stamp,$bytes,$epoch,$profile,'',$cv,$chars,$created,$updated,$plan);
                INSERT OR IGNORE INTO work_node(id,source,stage,state,retry_at,attempts,checkpoint,error,updated_ms)
                VALUES($stageId,$source,$stage,$state,$retry,$attempts,$checkpoint,$error,$updated);
                INSERT OR IGNORE INTO work_node(id,source,stage,state,updated_ms)
                VALUES($pubId,$source,'publish',$pubState,$updated);
                INSERT OR IGNORE INTO work_edge(node,dependency) VALUES($pubId,$stageId);
                INSERT OR IGNORE INTO work_schedule(node,family,priority,queued_at) VALUES($stageId,$family,0,$created);
                INSERT OR IGNORE INTO work_schedule(node,family,priority,queued_at) VALUES($pubId,$pubFamily,100,$created);
                """;
            var inSource = insertNew.Parameters.Add("$source", SqliteType.Text);
            var inPath = insertNew.Parameters.Add("$path", SqliteType.Text);
            var inTitle = insertNew.Parameters.Add("$title", SqliteType.Text);
            var inRoot = insertNew.Parameters.Add("$root", SqliteType.Text);
            var inStamp = insertNew.Parameters.Add("$stamp", SqliteType.Integer);
            var inBytes = insertNew.Parameters.Add("$bytes", SqliteType.Integer);
            var inEpoch = insertNew.Parameters.Add("$epoch", SqliteType.Integer);
            var inProfile = insertNew.Parameters.Add("$profile", SqliteType.Text);
            var inCv = insertNew.Parameters.Add("$cv", SqliteType.Integer);
            var inChars = insertNew.Parameters.Add("$chars", SqliteType.Integer);
            var inCreated = insertNew.Parameters.Add("$created", SqliteType.Integer);
            var inUpdated = insertNew.Parameters.Add("$updated", SqliteType.Integer);
            var inPlan = insertNew.Parameters.Add("$plan", SqliteType.Text);
            var inStageId = insertNew.Parameters.Add("$stageId", SqliteType.Text);
            var inStage = insertNew.Parameters.Add("$stage", SqliteType.Text);
            var inState = insertNew.Parameters.Add("$state", SqliteType.Text);
            var inRetry = insertNew.Parameters.Add("$retry", SqliteType.Integer);
            var inAttempts = insertNew.Parameters.Add("$attempts", SqliteType.Integer);
            var inCheckpoint = insertNew.Parameters.Add("$checkpoint", SqliteType.Integer);
            var inError = insertNew.Parameters.Add("$error", SqliteType.Text);
            var inPubId = insertNew.Parameters.Add("$pubId", SqliteType.Text);
            var inPubState = insertNew.Parameters.Add("$pubState", SqliteType.Text);
            var inFamily = insertNew.Parameters.Add("$family", SqliteType.Text);
            var inPubFamily = insertNew.Parameters.Add("$pubFamily", SqliteType.Text);

            using var readJobs = src.CreateCommand();
            readJobs.CommandText = hasInputPlan
                ? """
                  SELECT j.path, j.profile, j.revision, j.state, j.retry_ms, j.checkpoint, j.attempts, j.error, j.created_ms, j.updated_ms, ip.plan_json
                  FROM semantic_job j
                  LEFT JOIN semantic_input_plan ip ON ip.job_key = j.key
                  WHERE j.state != 'superseded'
                  """
                : """
                  SELECT j.path, j.profile, j.revision, j.state, j.retry_ms, j.checkpoint, j.attempts, j.error, j.created_ms, j.updated_ms, NULL
                  FROM semantic_job j
                  WHERE j.state != 'superseded'
                  """;
            using var rows = readJobs.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                string path = rows.GetString(0);
                string profile = rows.GetString(1);
                string revJson = rows.GetString(2);
                string jobState = rows.GetString(3);
                long retryMs = rows.GetInt64(4);
                int checkpoint = rows.GetInt32(5);
                int attempts = rows.GetInt32(6);
                string? error = rows.IsDBNull(7) ? null : rows.GetString(7);
                long createdMs = rows.GetInt64(8);
                long updatedMs = rows.GetInt64(9);
                string? planJson = rows.IsDBNull(10) ? null : rows.GetString(10);

                var doc = ParseJobRevision(path, revJson);
                if (FindExistingSource(doc.Path, doc.Stamp, doc.Bytes, doc.RevisionEpoch, profile) is string existingSource)
                {
                    ueSource.Value = existingSource;
                    ueCreated.Value = createdMs;
                    ueUpdated.Value = updatedMs;
                    uePlan.Value = (object?)planJson ?? DBNull.Value;
                    ueCheckpoint.Value = checkpoint;
                    ueError.Value = (object?)error ?? DBNull.Value;
                    ueRetry.Value = retryMs;
                    updateExisting.ExecuteNonQuery();
                    mergedJobs++;
                    continue;
                }

                bool isMedia = profile.Contains("|media-v1|", StringComparison.Ordinal);
                string stage = isMedia ? "media" : "embedding";
                string mappedState = jobState switch
                {
                    "committed" => "completed",
                    "empty" => "empty",
                    "retry_wait" => "retry",
                    "running" => "retry",
                    _ => "ready"
                };
                string pubState = jobState switch
                {
                    "committed" => "completed",
                    "empty" => "empty",
                    _ => "ready"
                };
                string source = DurableWorkGraph.Source(doc, profile);
                inSource.Value = source;
                inPath.Value = doc.Path;
                inTitle.Value = doc.Title;
                inRoot.Value = doc.Root;
                inStamp.Value = doc.Stamp;
                inBytes.Value = doc.Bytes;
                inEpoch.Value = doc.RevisionEpoch;
                inProfile.Value = profile;
                inCv.Value = doc.ContentVersion;
                inChars.Value = doc.Characters;
                inCreated.Value = createdMs;
                inUpdated.Value = updatedMs;
                inPlan.Value = (object?)planJson ?? DBNull.Value;
                inStageId.Value = source + "/" + stage;
                inStage.Value = stage;
                inState.Value = mappedState;
                inRetry.Value = jobState == "running" ? 0 : retryMs;
                inAttempts.Value = attempts;
                inCheckpoint.Value = checkpoint;
                inError.Value = (object?)error ?? DBNull.Value;
                inPubId.Value = source + "/publish";
                inPubState.Value = pubState;
                inFamily.Value = isMedia ? "media.unit" : "text/embedding";
                inPubFamily.Value = isMedia ? "media.publish" : "text/publication";
                insertNew.ExecuteNonQuery();
                var insertedKey = (doc.Path.ToUpperInvariant(), doc.Stamp, doc.Bytes, doc.RevisionEpoch);
                if (!existingSourcesByRev.TryGetValue(insertedKey, out var insertedList))
                {
                    insertedList = new List<(string Source, string Profile)>(1);
                    existingSourcesByRev[insertedKey] = insertedList;
                }
                insertedList.Add((source, profile));
                mergedJobs++;
            }

            using (var dropIdxCmd = dst.CreateCommand())
            {
                dropIdxCmd.Transaction = tx;
                dropIdxCmd.CommandText = "DROP INDEX IF EXISTS idx_migration_work_node_source_stage;";
                dropIdxCmd.ExecuteNonQuery();
            }
        }

        tx.Commit();
        return mergedJobs;
    }

    static IndexedDocument ParseJobRevision(string path, string revisionJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(revisionJson);
            var root = doc.RootElement;
            long stamp = root.TryGetProperty("Stamp", out var s) ? s.GetInt64() : 0;
            long bytes = root.TryGetProperty("Bytes", out var b) ? b.GetInt64() : 0;
            string title = root.TryGetProperty("Title", out var t) ? t.GetString() ?? Path.GetFileName(path) : Path.GetFileName(path);
            string rootDir = root.TryGetProperty("Root", out var r) ? r.GetString() ?? "" : "";
            int cv = root.TryGetProperty("ContentVersion", out var c) ? c.GetInt32() : 0;
            int chars = root.TryGetProperty("Characters", out var ch) ? ch.GetInt32() : 0;
            int epoch = root.TryGetProperty("RevisionEpoch", out var e) ? e.GetInt32() : 0;
            return new(path, title, rootDir, stamp, bytes, chars, cv, epoch);
        }
        catch (JsonException)
        {
            return new(path, Path.GetFileName(path), "", 0, 0);
        }
    }

    static void EnsureMftSchema(string targetPath)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = targetPath, Pooling = false, DefaultTimeout = 10 }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS discovery_cursor(root TEXT PRIMARY KEY,volume TEXT,journal TEXT,root_id TEXT,next TEXT,complete INTEGER);
            CREATE TABLE IF NOT EXISTS discovery_record(root TEXT,file TEXT,parent TEXT,name TEXT,attrs INTEGER,PRIMARY KEY(root,file));
            CREATE INDEX IF NOT EXISTS discovery_parent ON discovery_record(root,parent);
            """;
        cmd.ExecuteNonQuery();
    }

    static void VerifyDatabaseIntegrity(string path)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 10 }.ToString());
        db.Open();
        using var check = db.CreateCommand();
        check.CommandText = "PRAGMA integrity_check;";
        if (!string.Equals(check.ExecuteScalar() as string, "ok", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"La verificación PRAGMA integrity_check falló tras migrar {Path.GetFileName(path)}.");
        }
        check.CommandText = "PRAGMA foreign_key_check;";
        using var fk = check.ExecuteReader();
        if (fk.Read())
        {
            throw new InvalidDataException($"La verificación PRAGMA foreign_key_check falló tras migrar {Path.GetFileName(path)}.");
        }
    }

    static Dictionary<string, long> VerifyRowCounts(
        string targetPath,
        IReadOnlyDictionary<string, long> expectedCounts,
        bool checkBodyChars)
    {
        var verified = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = targetPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        var existing = ReadTableNames(db);
        foreach (var (table, expected) in expectedCounts)
        {
            if (table == "__files_body_chars")
            {
                if (existing.Contains("files"))
                {
                    using var charsCmd = db.CreateCommand();
                    charsCmd.CommandText = "SELECT coalesce(sum(length(body)), 0) FROM files";
                    long actualChars = Convert.ToInt64(charsCmd.ExecuteScalar());
                    if (actualChars != expected)
                    {
                        throw new InvalidDataException($"Pérdida de contenido en files: esperado={expected}, actual={actualChars}.");
                    }
                    verified[table] = actualChars;
                }
                continue;
            }

            if (!existing.Contains(table))
            {
                if (expected > 0) throw new InvalidDataException($"Falta la tabla migrada {table}.");
                continue;
            }
            using var cmd = db.CreateCommand();
            cmd.CommandText = $"SELECT count(*) FROM {table}";
            long actual = Convert.ToInt64(cmd.ExecuteScalar());
            if (actual < expected)
            {
                throw new InvalidDataException($"Pérdida de filas en {table}: esperado>={expected}, actual={actual}.");
            }
            verified[table] = actual;
        }
        return verified;
    }

    static bool HasMigrationReceipt(string path, string domain)
    {
        try
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 2 }.ToString());
            db.Open();
            using var check = db.CreateCommand();
            check.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='storage_domain_migration'";
            if (check.ExecuteScalar() is null) return false;
            check.CommandText = "SELECT version FROM storage_domain_migration WHERE domain=$d";
            check.Parameters.AddWithValue("$d", domain);
            return check.ExecuteScalar() is long v && v >= MigrationSchemaVersion;
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    static void WriteMigrationReceipt(string path, string domain, string summary)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 10 }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS storage_domain_migration(
                domain TEXT PRIMARY KEY,
                version INTEGER NOT NULL,
                completed_at_utc INTEGER NOT NULL,
                source_summary TEXT NOT NULL
            );
            INSERT INTO storage_domain_migration(domain, version, completed_at_utc, source_summary)
            VALUES($d, $v, $ts, $sum)
            ON CONFLICT(domain) DO UPDATE SET version=excluded.version, completed_at_utc=excluded.completed_at_utc, source_summary=excluded.source_summary;
            """;
        cmd.Parameters.AddWithValue("$d", domain);
        cmd.Parameters.AddWithValue("$v", MigrationSchemaVersion);
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$sum", summary);
        cmd.ExecuteNonQuery();
    }

    static void PromoteStagingDatabase(string stagingPath, string targetPath)
    {
        // Clear idle pooled handles created by staging schema initializers (IndexStore,
        // DurableWorkGraph, etc.) so SQLite can switch staging cleanly to DELETE mode and
        // fold every byte into the single atomic staging file before moving it to targetPath.
        SqliteConnection.ClearAllPools();
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = stagingPath, Pooling = false, DefaultTimeout = 10 }.ToString()))
        {
            db.Open();
            using var checkpoint = db.CreateCommand();
            checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE); PRAGMA journal_mode=DELETE;";
            checkpoint.ExecuteNonQuery();
        }
        foreach (string side in new[] { stagingPath + "-wal", stagingPath + "-shm" })
        {
            if (File.Exists(side)) File.Delete(side);
        }
        File.Move(stagingPath, targetPath, overwrite: false);
    }

    static void ArchiveLegacySources(IEnumerable<string> legacyPaths, List<string> archived)
    {
        foreach (string legacy in legacyPaths)
        {
            if (!File.Exists(legacy)) continue;
            ClearPool(legacy);
            string backup = legacy + ".bak";
            if (TryMoveFile(legacy, backup))
            {
                archived.Add(backup);
            }
            foreach (string side in new[] { legacy + "-wal", legacy + "-shm", legacy + ".coordinator" })
            {
                if (!File.Exists(side)) continue;
                if (side.EndsWith(".coordinator", StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(side); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
                else
                {
                    TryMoveFile(side, side + ".bak");
                }
            }
        }
    }

    static bool TryMoveFile(string source, string destination)
    {
        try
        {
            File.Move(source, destination, overwrite: true);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    static void ClearPool(string path)
    {
        try
        {
            using (var rw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString()))
                SqliteConnection.ClearPool(rw);
            using (var ro = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString()))
                SqliteConnection.ClearPool(ro);
        }
        catch (SqliteException) { }
    }

    static long FileSizeWithWal(string path)
    {
        long total = File.Exists(path) ? new FileInfo(path).Length : 0;
        string wal = path + "-wal";
        if (File.Exists(wal)) total += new FileInfo(wal).Length;
        return total;
    }

    static HashSet<string> ReadTableNames(SqliteConnection db, string schema = "main")
    {
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"SELECT name FROM {schema}.sqlite_master WHERE type='table'";
        using var rows = cmd.ExecuteReader();
        while (rows.Read()) tables.Add(rows.GetString(0));
        return tables;
    }

    static bool ArchiveUnreceiptedPartialTarget(string targetPath, List<string> archived)
    {
        ClearPool(targetPath);
        SqliteConnection.ClearAllPools();
        if (!File.Exists(targetPath)) return true;
        string backup = targetPath + ".pre-migration.bak";
        if (!TryMoveFile(targetPath, backup)) return false;
        archived.Add(backup);
        foreach (string side in new[] { targetPath + "-wal", targetPath + "-shm" })
        {
            if (File.Exists(side)) TryMoveFile(side, side + ".pre-migration.bak");
        }
        return !File.Exists(targetPath);
    }

    static HashSet<string> ReadColumns(SqliteConnection db, string schema, string table)
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"SELECT name FROM pragma_table_info('{table}', '{schema}')";
        using var rows = cmd.ExecuteReader();
        while (rows.Read()) cols.Add(rows.GetString(0));
        return cols;
    }

    static string ComputeQueryAffinityScope(string indexDatabasePath, string identity)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new[] { "scout-query-affinity-v1", indexDatabasePath, identity }))));

    static void RemapQueryAffinityScope(string preferencesPath, string oldScope, string newScope)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = preferencesPath, Pooling = false, DefaultTimeout = 10 }.ToString());
        db.Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$old", oldScope);
        cmd.Parameters.AddWithValue("$new", newScope);
        cmd.CommandText = """
            INSERT OR IGNORE INTO query_affinity(scope,query,path,root,file_id,revision_id,stamp,bytes,epoch,strength,last_used)
            SELECT $new,query,path,root,file_id,revision_id,stamp,bytes,epoch,strength,last_used FROM query_affinity WHERE scope=$old;
            DELETE FROM query_affinity WHERE scope=$old;
            """;
        cmd.ExecuteNonQuery();
        tx.Commit();
    }
}
