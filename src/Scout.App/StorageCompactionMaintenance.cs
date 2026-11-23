using System;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    static readonly TimeSpan StorageCompactionInterval = TimeSpan.FromHours(6);
    readonly MaintenancePollPolicy storageCompactionPoll = new();
    DateTimeOffset nextStorageCompactionAt = DateTimeOffset.MinValue;

    internal MaintenancePollSnapshot StorageCompactionSnapshot => storageCompactionPoll.Snapshot;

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
