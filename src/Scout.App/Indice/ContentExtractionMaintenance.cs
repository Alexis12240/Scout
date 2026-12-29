using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    bool extractionChainQueued;
    int extractionPriorityCheckQueued;
    readonly ExtractionIdleBackoffPolicy extractionIdleBackoff = new();
    DateTimeOffset lastIoExtractionFailureLoggedAt = DateTimeOffset.MinValue;

    Task RunContentExtractionMaintenance() => backendActivities.RunAsync(RunContentExtractionMaintenanceCore);

    async Task RunContentExtractionMaintenanceCore()
    {
        ReadProgramFolders();
        if (exiting || backgroundBootGrace.IsActive || !indexReady || store.IsReadOnly || !extractionIdleBackoff.ShouldRun())
        {
            return;
        }
        // Transcribing keeps the graphics card or half the processor busy: not from the battery.
        store.TranscriptionWaits ??= () => settings.Media.AsrEnabled && ResourceGovernor.Unplugged;
        try
        {
            var result = await backgroundMaintenance.RunAsync(
                BackgroundMaintenanceKind.ContentExtraction,
                CaptureMaintenanceContext(),
                ct => Catalog.ContinueExtractionAsync(settings.Roots.ToArray(), ct),
                ntfsAccessLifetime.Token);
            if (result == MaintenancePollResult.Advanced)
            {
                extractionIdleBackoff.RecordAdvanced();
                // Text just became available: start the meaning pass now rather
                // than on the next maintenance tick.
                RequestAutomaticSemantics();
                RunAutomaticSemantics().Observe("extraction-semantics");
                if (!exiting)
                {
                    if (IsVisible) await RefreshIndexedResults();
                    UpdateStatus();
                }
                // While there is anything left to read, keep the lane going turn
                // after turn at background dispatcher priority instead of one turn
                // per maintenance tick. Typing or a search still blocks the next
                // turn (foreground policy), and an empty queue stops the chain.
                if (!exiting) QueueExtractionTurn();
            }
            else if (result == MaintenancePollResult.Idle)
            {
                // Nothing extracted (only Deferred/Blocked/IOException files remain):
                // do NOT chain immediately; apply exponential backoff (60 s -> 5 min).
                extractionIdleBackoff.RecordEmptyOrFailure();
            }
        }
        catch (BackgroundMaintenanceScopeChangedException) { }
        catch (BackendResourceBudgetException)
        {
            // Transient coordinator/persistence budget deferral: back off cleanly without recording a failure.
            extractionIdleBackoff.RecordEmptyOrFailure();
        }
        catch (OperationCanceledException) when (ntfsAccessLifetime.IsCancellationRequested || catalogConfigurationChanging) { }
        catch (IOException ex)
        {
            extractionIdleBackoff.RecordEmptyOrFailure();
            var now = DateTimeOffset.UtcNow;
            if (now - lastIoExtractionFailureLoggedAt >= TimeSpan.FromMinutes(30))
            {
                lastIoExtractionFailureLoggedAt = now;
                _ = FailureLog.Record(ex, "content-extraction", "ContentExtractionMaintenance", "maintenance_failed");
            }
        }
        catch (Exception ex)
        {
            extractionIdleBackoff.RecordEmptyOrFailure();
            _ = FailureLog.Record(ex, "content-extraction", "ContentExtractionMaintenance", "maintenance_failed");
        }
    }

    /// <summary>Runs one extraction turn soon, at background dispatcher priority,
    /// without waiting for the maintenance tick (1 s visible, 5 s hidden).</summary>
    void QueueExtractionTurn()
    {
        if (extractionChainQueued || exiting || backgroundBootGrace.IsActive) return;
        if (!extractionIdleBackoff.ShouldRun())
        {
            if (indexReady && Interlocked.CompareExchange(ref extractionPriorityCheckQueued, 1, 0) == 0)
            {
                _ = WakeExtractionIfPriorityPendingAsync();
            }
            return;
        }
        ScheduleExtractionDispatch();
    }

    void ScheduleExtractionDispatch()
    {
        if (extractionChainQueued || exiting || backgroundBootGrace.IsActive) return;
        extractionChainQueued = true;
        backgroundMaintenance.Wake(BackgroundMaintenanceKind.ContentExtraction);
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            extractionChainQueued = false;
            if (!exiting && !backgroundBootGrace.IsActive) _ = RunContentExtractionMaintenance();
        }));
    }

    async Task WakeExtractionIfPriorityPendingAsync()
    {
        try
        {
            if (exiting || !indexReady || backgroundBootGrace.IsActive) return;
            bool hasPriority = await Task.Run(() => store.HasUnblockedExtractionPriority());
            if (!hasPriority || exiting || backgroundBootGrace.IsActive) return;
            extractionIdleBackoff.RecordAdvanced();
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ScheduleExtractionDispatch));
        }
        catch
        {
        }
        finally
        {
            Volatile.Write(ref extractionPriorityCheckQueued, 0);
        }
    }
}
