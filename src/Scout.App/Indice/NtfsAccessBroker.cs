using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    bool authorizingNtfs;
    readonly CancellationTokenSource ntfsAccessLifetime=new();
    Task AuthorizeNtfs()=>backendActivities.RunAsync(AuthorizeNtfsCore);
    async Task AuthorizeNtfsCore()
    {
        if(authorizingNtfs||exiting||catalogConfigurationChanging)return;authorizingNtfs=true;
        try
        {
            if(!await EnsureIndexReady())return;
            // Persist before invoking Windows: cancellation or a crash must not
            // cause an automatic UAC prompt on every subsequent launch.
            settings.NtfsRuntimeAuthorizationAttempted=true;settings.Save();
            var result=await ntfsRuntime.EnsureAsync(settings.Roots.ToArray(),true,ntfsAccessLifetime.Token);
            if(result.State==NtfsRuntimeState.Ready)
            {
                await Catalog.RetryNativeAsync(settings.Roots.ToArray(),ntfsAccessLifetime.Token);
                await Catalog.SeedAuthorizedMftAsync(settings.Roots.ToArray(),ntfsAccessLifetime.Token);
            }
            backgroundMaintenance.Wake(BackgroundMaintenanceKind.NtfsRuntime);
            Notify(NtfsRuntimeSummary());
        }
        catch(OperationCanceledException)when(ntfsAccessLifetime.IsCancellationRequested||catalogConfigurationChanging){}
        catch(Exception error){if(!exiting)Notify(NtfsRuntimeSummary()+" · "+error.GetType().Name);}
        finally{authorizingNtfs=false;if(!exiting)UpdateStatus();}
    }
}
