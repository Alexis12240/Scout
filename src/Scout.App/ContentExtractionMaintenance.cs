using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    bool extractionChainQueued;
    Task RunContentExtractionMaintenance()=>backendActivities.RunAsync(RunContentExtractionMaintenanceCore);
    async Task RunContentExtractionMaintenanceCore()
    {
        try
        {
            var result=await backgroundMaintenance.RunAsync(BackgroundMaintenanceKind.ContentExtraction,CaptureMaintenanceContext(),ct=>Catalog.ContinueExtractionAsync(settings.Roots.ToArray(),ct),ntfsAccessLifetime.Token);
            if(result==MaintenancePollResult.Advanced)
            {
                // Text just became available: start the meaning pass now rather
                // than on the next maintenance tick.
                RequestAutomaticSemantics();_=RunAutomaticSemantics();
                if(!exiting){await RefreshIndexedResults();UpdateStatus();}
                // Files the change journal just confirmed keep the lane going turn
                // after turn; the backlog continues at the regular tick cadence.
                if(!exiting&&await Task.Run(store.HasPriorityExtraction))QueueExtractionTurn();
            }
        }
        catch(BackgroundMaintenanceScopeChangedException){}
        catch(OperationCanceledException)when(ntfsAccessLifetime.IsCancellationRequested||catalogConfigurationChanging){}
        catch(Exception){ /* The supervisor retains the fault without blaming the change journal. */ }
    }
    /// <summary>Runs one extraction turn soon, at background dispatcher priority,
    /// without waiting for the maintenance tick (1 s visible, 5 s hidden).</summary>
    void QueueExtractionTurn()
    {
        if(extractionChainQueued||exiting)return;
        extractionChainQueued=true;backgroundMaintenance.Wake(BackgroundMaintenanceKind.ContentExtraction);
        Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{extractionChainQueued=false;if(!exiting)_=RunContentExtractionMaintenance();}));
    }
}
