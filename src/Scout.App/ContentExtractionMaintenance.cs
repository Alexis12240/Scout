using System;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    Task RunContentExtractionMaintenance()=>backendActivities.RunAsync(RunContentExtractionMaintenanceCore);
    async Task RunContentExtractionMaintenanceCore()
    {
        try
        {
            var result=await backgroundMaintenance.RunAsync(BackgroundMaintenanceKind.ContentExtraction,CaptureMaintenanceContext(),ct=>Catalog.ContinueExtractionAsync(settings.Roots.ToArray(),ct),ntfsAccessLifetime.Token);
            if(result==MaintenancePollResult.Advanced){RequestAutomaticSemantics();if(!exiting){await RefreshIndexedResults();UpdateStatus();}}
        }
        catch(BackgroundMaintenanceScopeChangedException){}
        catch(OperationCanceledException)when(ntfsAccessLifetime.IsCancellationRequested||catalogConfigurationChanging){}
        catch(Exception){ /* The supervisor retains the fault without blaming the change journal. */ }
    }
}
