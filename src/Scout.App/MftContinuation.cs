using System;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

public partial class MainWindow
{
    string mftContinuationError="";
    Task RunMftContinuation()=>backendActivities.RunAsync(RunMftContinuationCore);
    async Task RunMftContinuationCore()
    {
        try
        {
            var result=await backgroundMaintenance.RunAsync(BackgroundMaintenanceKind.MftDiscovery,CaptureMaintenanceContext(),ct=>Catalog.ContinueMftAsync(settings.Roots.ToArray(),ct),ntfsAccessLifetime.Token);
            if(result!=MaintenancePollResult.Skipped)mftContinuationError="";
        }
        catch(BackgroundMaintenanceScopeChangedException){}
        catch(OperationCanceledException) when(ntfsAccessLifetime.IsCancellationRequested||catalogConfigurationChanging){}
        catch(Exception error){mftContinuationError="MFT pendiente: "+error.GetType().Name;}
    }
}
