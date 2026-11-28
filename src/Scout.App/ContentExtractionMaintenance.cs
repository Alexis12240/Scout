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
                // While there is anything left to read, keep the lane going turn
                // after turn at background dispatcher priority instead of one turn
                // per maintenance tick. Typing or a search still blocks the next
                // turn (foreground policy), and an empty queue stops the chain.
                if(!exiting)QueueExtractionTurn();
            }
        }
        catch(BackgroundMaintenanceScopeChangedException){}
        catch(OperationCanceledException)when(ntfsAccessLifetime.IsCancellationRequested||catalogConfigurationChanging){}
        catch(Exception ex){ _=FailureLog.Record(ex,"content-extraction","ContentExtractionMaintenance","maintenance_failed"); }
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
