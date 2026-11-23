using System;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    static readonly TimeSpan StorageCompactionInterval = TimeSpan.FromHours(6);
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
            var result = await storageCompactionPoll.RunAsync(
                ct => Catalog.ContinueStorageCompactionAsync(ct),
                ntfsAccessLifetime.Token);
            if (result is MaintenancePollResult.Advanced or MaintenancePollResult.Idle)
            {
                nextStorageCompactionAt = DateTimeOffset.UtcNow + StorageCompactionInterval;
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
}
