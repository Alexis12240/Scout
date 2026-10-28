using System;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    MediaRelocationMaintenance? mediaRelocationMaintenance;
    Task RunMediaRelocationMaintenance()=>backendActivities.RunAsync(RunMediaRelocationMaintenanceCore);
    async Task RunMediaRelocationMaintenanceCore()
    {
        try
        {
            if(indexReady&&mediaRepairVersion!=semanticRefreshNotifiedVersion)
            {
                semanticRefreshNotifiedVersion=mediaRepairVersion;
                backgroundMaintenance.Wake(BackgroundMaintenanceKind.MediaRelocation);semanticRefreshPoll.Wake();
            }
            bool repaired=false;
            await backgroundMaintenance.RunAsync(BackgroundMaintenanceKind.MediaRelocation,CaptureMaintenanceContext(),async ct=>
            {
                var maintenance=mediaRelocationMaintenance??=new(store,NativeMediaStorePath);
                long before=maintenance.Snapshot.Relocated;bool advanced=await maintenance.ContinueAsync(ct);
                repaired=maintenance.Snapshot.Relocated>before;
                if(repaired)semanticRefreshPoll.Wake();
                await RefreshSemanticViewAfterRepair(ct);return advanced;
            },ntfsAccessLifetime.Token);
            if(repaired&&!exiting){await RefreshIndexedResults();UpdateStatus();}
        }
        catch(BackgroundMaintenanceScopeChangedException){}
        catch(OperationCanceledException)when(ntfsAccessLifetime.IsCancellationRequested||catalogConfigurationChanging){}
        catch(Exception){ /* Health and retry deadline belong to the maintenance supervisor. */ }
    }
}
