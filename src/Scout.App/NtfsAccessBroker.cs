using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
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
        if(authorizingNtfs||exiting)return;authorizingNtfs=true;
        try
        {
            if(!await EnsureIndexReady())return;
            string sid=WindowsIdentity.GetCurrent().User!.Value;
            if(NtfsBrokerClient.ServiceProcess(NtfsBrokerProtocol.Name(sid))==0)
            {
                int result=await NtfsSetup.Run(false,ntfsAccessLifetime.Token);
                if(result!=0)throw new IOException("No se completó la instalación del auxiliar NTFS ("+result+").");
            }
            await nativeChanges.RetryUnavailableAsync(ntfsAccessLifetime.Token);
            await store.SeedAuthorizedMftAsync(settings.Roots.ToArray(),ntfsAccessLifetime.Token);
            Notify("Indexación rápida instalada; se conectará automáticamente al abrir Scout.");
        }
        catch(OperationCanceledException) when(ntfsAccessLifetime.IsCancellationRequested){}
        catch(Win32Exception error) when(error.NativeErrorCode==1223){Notify("Instalación cancelada; continúa el modo compatible.");}
        catch(Exception error){Notify("NTFS: "+error.Message+" · continúa el modo compatible.");}
        finally{authorizingNtfs=false;}
    }
}
