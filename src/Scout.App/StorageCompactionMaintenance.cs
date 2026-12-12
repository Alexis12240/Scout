using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    const long WalTruncateThresholdBytes = 8L * 1024 * 1024;
    const long WorkGraphBloatThresholdBytes = 16L * 1024 * 1024;
    const int BloatedWorkGraphNodeBurst = 4096;
    const int BloatedWorkGraphOutboxBurst = 16384;
    readonly MaintenancePollPolicy storageCompactionPoll = new();
    DateTimeOffset nextStorageCompactionAt = DateTimeOffset.MinValue;

    /// <summary>Whether the background compaction ran, what each database returned and what
    /// is still free: without it a pass that never ran, yielded or failed looked the same.</summary>
    string StorageCompactionReport()
    {
        var poll = storageCompactionPoll.Snapshot;
        string next = nextStorageCompactionAt == DateTimeOffset.MinValue ? UiText.Get(UiStrings.Available) : nextStorageCompactionAt.ToLocalTime().ToString("HH:mm:ss");
        var lines = new System.Text.StringBuilder();
        lines.Append(UiText.Get(UiStrings.StorageCompactionPasses, poll.Started, poll.Advanced, poll.Failed, next));
        if (poll.LastFailureClass is not null) lines.Append(UiText.Get(UiStrings.PendingFailure) + poll.LastFailureClass);
        lines.Append('\n');
        if (catalogCoordinator?.LastStorageCompaction is { } pass)
        {
            const double MB = 1024 * 1024;
            lines.Append(UiText.Get(UiStrings.StorageCompactionLastPass, pass.At, pass.ReclaimedBytes / MB, pass.FreeBytesAfter / MB)).Append('\n');
            foreach (var database in pass.Databases.Where(d => d.ReclaimedBytes > 0 || d.FreeBytesAfter >= MB || d.Yielded))
            {
                lines.Append(UiText.Get(UiStrings.StorageCompactionDatabaseLine, database.Name, database.ReclaimedBytes / MB, database.FreeBytesAfter / MB));
                if (database.Yielded) lines.Append(UiText.Get(UiStrings.StorageCompactionYielded));
                lines.Append('\n');
            }
        }
        return lines.ToString();
    }

    bool CanRunStorageCompaction() => StorageCompactionPolicy.CanRun(new(
        Exiting: exiting, Paused: paused, ConfigurationChanging: catalogConfigurationChanging, ManualInitialization: ManualInitialization,
        IndexReady: indexReady, WindowVisible: IsVisible, ForegroundRecentlyActive: ForegroundRecentlyActive,
        IndexingBusy: indexingBusy, QueryBusy: queryBusy));

    Task RunStorageCompactionMaintenance()
    {
        if (!CanRunStorageCompaction() || DateTimeOffset.UtcNow < nextStorageCompactionAt)
        {
            return Task.CompletedTask;
        }
        return backendActivities.RunAsync(RunStorageCompactionMaintenanceCore);
    }

    async Task RunStorageCompactionMaintenanceCore()
    {
        if (!CanRunStorageCompaction() || DateTimeOffset.UtcNow < nextStorageCompactionAt)
        {
            return;
        }
        try
        {
            bool hasRemainingWork = false;
            var result = await storageCompactionPoll.RunAsync(
                async ct =>
                {
                    bool catalogCompacted = await Catalog.ContinueStorageCompactionAsync(ct);
                    bool extraCompacted = await Task.Run(() => CompactBloatedDatabasesAndCheckpoints(ct, out hasRemainingWork), ct);
                    return catalogCompacted || extraCompacted;
                },
                ntfsAccessLifetime.Token);
            if (result is MaintenancePollResult.Advanced or MaintenancePollResult.Idle)
            {
                nextStorageCompactionAt = DateTimeOffset.UtcNow + (hasRemainingWork
                    ? StorageCompactionPolicy.ContinueInterval
                    : StorageCompactionPolicy.NextDelay(Catalog.LastStorageCompaction));
            }
        }
        catch (CatalogScopeChangedException)
        {
        }
        catch (OperationCanceledException) when (ntfsAccessLifetime.IsCancellationRequested || catalogConfigurationChanging || exiting)
        {
        }
        catch (Exception)
        {
            // storageCompactionPoll retains failure count, class, and retry backoff.
        }
    }

    bool CompactBloatedDatabasesAndCheckpoints(CancellationToken token, out bool hasRemainingWork)
    {
        hasRemainingWork = false;
        bool anyCompacted = false;
        string dataDir = Path.GetDirectoryName(store.WorkGraphPath) ?? ScoutSettings.DataDirectory;

        string[] workGraphPaths = new[]
            {
                store.WorkGraphPath
            }
            .Where(File.Exists)
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (string graphPath in workGraphPaths)
        {
            token.ThrowIfCancellationRequested();
            if (!IsWorkGraphBloated(graphPath))
            {
                continue;
            }
            var graph = string.Equals(graphPath, Path.GetFullPath(store.WorkGraphPath), StringComparison.OrdinalIgnoreCase)
                ? store.WorkGraph
                : new DurableWorkGraph(graphPath);
            var burstClock = Stopwatch.StartNew();
            for (int burst = 0; burst < 4 && burstClock.Elapsed < TimeSpan.FromSeconds(3); burst++)
            {
                token.ThrowIfCancellationRequested();
                var result = graph.CompactBloatedWorkGraph(
                    nodeMinAge: TimeSpan.FromDays(7),
                    outboxMinAge: TimeSpan.FromHours(1),
                    maxNodes: BloatedWorkGraphNodeBurst,
                    maxOutboxRows: BloatedWorkGraphOutboxBurst,
                    walThresholdBytes: WalTruncateThresholdBytes,
                    maxVacuumPages: 16384,
                    token: token);
                if (result.DeletedNodes > 0 || result.DeletedOutbox > 0 || result.WalTruncated || result.ReclaimedPages > 0)
                {
                    anyCompacted = true;
                }
                if (result.DeletedNodes < BloatedWorkGraphNodeBurst && result.DeletedOutbox < BloatedWorkGraphOutboxBurst)
                {
                    break;
                }
                if (burst == 3 || burstClock.Elapsed >= TimeSpan.FromSeconds(3))
                {
                    hasRemainingWork = true;
                }
            }
        }

        string[] walTargets = new[]
            {
                store.WorkGraphPath,
                store.DatabasePath,
                store.PdfTextPath,
                ScoutStoragePaths.Preferences(dataDir),
                Path.Combine(dataDir, ScoutStoragePaths.LegacySemanticJobsFileName),
                Path.Combine(dataDir, ScoutStoragePaths.LegacySemanticMultimodalFileName)
            }
            .Where(File.Exists)
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (string dbPath in walTargets)
        {
            token.ThrowIfCancellationRequested();
            string walPath = dbPath + "-wal";
            long walBytes = File.Exists(walPath) ? new FileInfo(walPath).Length : 0;
            if (walBytes <= WalTruncateThresholdBytes)
            {
                continue;
            }
            var wal = DerivedRetention.CheckpointWalIfNeeded(dbPath, WalTruncateThresholdBytes, token);
            if (wal.WalTruncated || wal.WalCheckpointed)
            {
                anyCompacted = true;
            }
            if (wal.WalBytesAfter > WalTruncateThresholdBytes || wal.VacuumYielded)
            {
                hasRemainingWork = true;
            }
        }

        return anyCompacted;
    }

    static bool IsWorkGraphBloated(string graphPath)
    {
        long dbBytes = File.Exists(graphPath) ? new FileInfo(graphPath).Length : 0;
        string walPath = graphPath + "-wal";
        long walBytes = File.Exists(walPath) ? new FileInfo(walPath).Length : 0;
        if (dbBytes >= WorkGraphBloatThresholdBytes || walBytes >= WalTruncateThresholdBytes)
        {
            return true;
        }
        try
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = graphPath, Mode = SqliteOpenMode.ReadOnly, DefaultTimeout = 1 }.ToString());
            db.Open();
            using var exists = db.CreateCommand();
            exists.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='work_outbox'";
            if (exists.ExecuteScalar() is null)
            {
                return false;
            }
            using var count = db.CreateCommand();
            count.CommandText = "SELECT count(*) FROM (SELECT 1 FROM work_outbox WHERE confirmed > 0 LIMIT 4097)";
            return Convert.ToInt64(count.ExecuteScalar()) > 4096;
        }
        catch
        {
            return false;
        }
    }
}
