using System;
using Scout.Core;
using System.Linq;
using System.Threading.Tasks;

namespace Scout;

public partial class MainWindow
{
    Task RunContentHashMaintenance()=>backendActivities.RunAsync(RunContentHashMaintenanceCore);
    async Task RunContentHashMaintenanceCore()
    {
        try
        {
            await backgroundMaintenance.RunAsync(BackgroundMaintenanceKind.ContentHash,CaptureMaintenanceContext(),ct=>Catalog.ContinueContentHashAsync(settings.Roots.ToArray(),ct),ntfsAccessLifetime.Token);
        }
        catch(BackgroundMaintenanceScopeChangedException){}
        catch(OperationCanceledException) when(ntfsAccessLifetime.IsCancellationRequested||catalogConfigurationChanging){}
        catch(Exception){ /* The supervisor retains the fault class and retry deadline. */ }
    }
}
