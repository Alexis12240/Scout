using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

sealed class WindowsNtfsRuntimeHost : INtfsRuntimeHost
{
    static string ServiceName=>NtfsBrokerProtocol.Name(WindowsIdentity.GetCurrent().User!.Value);
    public Task<NtfsRuntimeInspection> InspectAsync(IReadOnlyList<string> roots,CancellationToken token)=>Task.Run(()=>
    {
        var result=new List<NtfsRuntimeRoot>();
        foreach(string root in roots)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                string full=Path.GetFullPath(root),drive=Path.GetPathRoot(full)!;
                var kind=full.StartsWith(@"\\",StringComparison.Ordinal)||drive.Length!=3?NtfsRootKind.Compatible
                    :new DriveInfo(drive).DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase)?NtfsRootKind.Ntfs:NtfsRootKind.Compatible;
                result.Add(new(root,kind));
            }
            catch(Exception error)when(error is IOException or UnauthorizedAccessException or ArgumentException){result.Add(new(root,NtfsRootKind.Unavailable));}
        }
        return new NtfsRuntimeInspection(result,NtfsBrokerClient.ServiceState(ServiceName),File.Exists(Path.Combine(AppContext.BaseDirectory,"ntfs-service","Scout.Ntfs.Service.exe")));
    },token);
    public Task<bool> StartAsync(CancellationToken token)=>Task.Run(()=>NtfsBrokerClient.StartInstalledService(ServiceName,token),token);
    public async Task<bool> ProvisionAsync(CancellationToken token)
    {
        try
        {
            int result=await NtfsSetup.Run(false,token);if(result!=0)throw new IOException("No se completó la preparación NTFS ("+result+").");return true;
        }
        catch(Win32Exception error)when(error.NativeErrorCode==1223){return false;}
    }
    public Task<IReadOnlyList<NtfsRootHealth>> ProbeAsync(IReadOnlyList<string> roots,CancellationToken token)=>Task.Run<IReadOnlyList<NtfsRootHealth>>(()=>
    {
        var result=new List<NtfsRootHealth>();
        foreach(var selected in roots.GroupBy(Path.GetPathRoot,StringComparer.OrdinalIgnoreCase).SelectMany(g=>g.Chunk(32)))
        {
            token.ThrowIfCancellationRequested();bool healthy=false;string reason="component-unavailable";
            try{using var source=NtfsBrokerClient.TryOpen(selected,out reason);if(source is not null){_ = source.Query();healthy=true;reason="verified-journal";}}
            catch(Exception error)when(error is IOException or UnauthorizedAccessException){reason=error.GetType().Name;}
            token.ThrowIfCancellationRequested();foreach(string root in selected)result.Add(new(root,healthy,DateTimeOffset.UtcNow,reason));
        }
        return result;
    },token);
}

public partial class MainWindow
{
    readonly NtfsRuntimeCoordinator ntfsRuntime=new(new WindowsNtfsRuntimeHost());
    string NtfsRuntimeSummary()=>ntfsRuntime.Snapshot.State switch
    {
        NtfsRuntimeState.Ready=>UiText.TranslateLabel("Núcleo NTFS conectado · MFT/USN verificado"),
        NtfsRuntimeState.NoRoots=>UiText.TranslateLabel("Núcleo NTFS · sin carpetas seleccionadas"),
        NtfsRuntimeState.Compatible=>UiText.TranslateLabel("Las carpetas seleccionadas requieren acceso compatible"),
        NtfsRuntimeState.AuthorizationRequired=>UiText.TranslateLabel("Núcleo NTFS pendiente de autorización · funcionamiento limitado"),
        NtfsRuntimeState.ComponentMissing=>UiText.TranslateLabel("Falta el componente NTFS de Scout · preparación incompleta"),
        NtfsRuntimeState.Checking=>UiText.TranslateLabel("Comprobando el núcleo NTFS"),
        NtfsRuntimeState.Preparing=>UiText.TranslateLabel("Preparando el núcleo NTFS"),
        NtfsRuntimeState.Degraded or NtfsRuntimeState.Faulted=>UiText.TranslateLabel("Núcleo NTFS requiere atención · funcionamiento limitado"),
        _=>UiText.TranslateLabel("Núcleo NTFS pendiente de comprobar")
    };
    bool preparingNtfs;
    async Task PrepareNtfsRuntimeAtStartup()
    {
        if(ManualInitialization||exiting||preparingNtfs)return;preparingNtfs=true;
        try
        {
            await ntfsRuntime.EnsureAsync(settings.Roots.ToArray(),token:ntfsAccessLifetime.Token);
            if(ntfsRuntime.Snapshot.State==NtfsRuntimeState.AuthorizationRequired&&!settings.NtfsRuntimeAuthorizationAttempted)
                await AuthorizeNtfs();
        }
        catch(OperationCanceledException)when(ntfsAccessLifetime.IsCancellationRequested){}
        catch(Exception){ /* The lifecycle owner retains the failure class; startup keeps the saved index available. */ }
        finally{preparingNtfs=false;}
        if(!exiting)UpdateStatus();
    }
    Task RunNtfsRuntimeMaintenance()=>backendActivities.RunAsync(RunNtfsRuntimeMaintenanceCore);
    async Task RunNtfsRuntimeMaintenanceCore()
    {
        if(authorizingNtfs||preparingNtfs)return;
        try
        {
            await backgroundMaintenance.RunAsync(BackgroundMaintenanceKind.NtfsRuntime,CaptureMaintenanceContext(),async ct=>
            {
                var before=ntfsRuntime.Snapshot;
                var after=await ntfsRuntime.EnsureAsync(settings.Roots.ToArray(),token:ct);
                if(after.State==NtfsRuntimeState.Ready&&before.State!=NtfsRuntimeState.Ready)
                    await Catalog.RetryNativeAsync(settings.Roots.ToArray(),ct);
                if(!exiting)UpdateStatus();return before!=after;
            },ntfsAccessLifetime.Token);
        }
        catch(BackgroundMaintenanceScopeChangedException){}
        catch(OperationCanceledException)when(ntfsAccessLifetime.IsCancellationRequested||catalogConfigurationChanging){}
        catch(Exception){ /* Health/retry stay visible; background checks never launch UAC. */ }
    }
}
