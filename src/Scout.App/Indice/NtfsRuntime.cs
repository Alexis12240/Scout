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
        return new NtfsRuntimeInspection(result,NtfsBrokerClient.ServiceState(ServiceName),File.Exists(Path.Combine(AppContext.BaseDirectory,"ntfs-service","Scout.Ntfs.Service.exe")),AlwaysOn());
    },token);
    /// <summary>Automatic, which is how it was installed before.</summary>
    static bool AlwaysOn()
    {
        try{using var service=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+ServiceName);return service?.GetValue("Start") is 2;}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException){return false;}
    }
    public Task<bool> StartAsync(CancellationToken token)=>Task.Run(()=>NtfsBrokerClient.StartInstalledService(ServiceName,token),token);
    public async Task<bool> ProvisionAsync(CancellationToken token)
    {
        try
        {
            int result=await NtfsSetup.Run(false,token);if(result!=0)throw new IOException("No se completó la preparación NTFS ("+result+").");return true;
        }
        catch(Win32Exception error)when(error.NativeErrorCode==1223){return false;}
    }
    public Task<IReadOnlyList<NtfsRootHealth>> ProbeAsync(IReadOnlyList<string> roots,bool component,CancellationToken token)=>Task.Run<IReadOnlyList<NtfsRootHealth>>(()=>
    {
        var result=new List<NtfsRootHealth>();
        foreach(var selected in roots.GroupBy(Path.GetPathRoot,StringComparer.OrdinalIgnoreCase).SelectMany(g=>g.Chunk(32)))
        {
            token.ThrowIfCancellationRequested();bool healthy=false;string reason="component-unavailable";
            try
            {
                using var source=component?(INtfsChangeSource?)NtfsBrokerClient.TryOpen(selected,out reason):UnprivilegedNtfsJournal.TryOpen(selected[0],null,out reason);
                if(source is not null){_ = source.Query();healthy=true;reason=source is UnprivilegedNtfsJournal?"verified-standard-journal":"verified-journal";}
            }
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
        NtfsRuntimeState.Ready=>UiText.Get(UiStrings.NTFSCoreConnectedMFT),
        NtfsRuntimeState.NoRoots=>UiText.Get(UiStrings.NTFSCoreNoFolders),
        NtfsRuntimeState.Compatible=>UiText.Get(UiStrings.SelectedFoldersRequireCompatible),
        NtfsRuntimeState.AuthorizationRequired=>UiText.Get(UiStrings.NTFSCoreAwaitingAuthorization),
        NtfsRuntimeState.ComponentMissing=>UiText.Get(UiStrings.ScoutNTFSComponentMissing),
        NtfsRuntimeState.Checking=>UiText.Get(UiStrings.CheckingNTFSCore),
        NtfsRuntimeState.Preparing=>UiText.Get(UiStrings.PreparingNTFSCore),
        NtfsRuntimeState.Degraded or NtfsRuntimeState.Faulted=>UiText.Get(UiStrings.NTFSCoreNeedsAttention),
        _=>UiText.Get(UiStrings.NTFSCorePendingCheck)
    };
    bool preparingNtfs;
    async Task PrepareNtfsRuntimeAtStartup()
    {
        if(ManualInitialization||exiting||preparingNtfs)return;preparingNtfs=true;
        try
        {
            // Never a Windows authorization prompt at startup: the journal reads as a standard
            // user, and the elevated component is an advanced choice in NTFS settings.
            await ntfsRuntime.EnsureAsync(settings.Roots.ToArray(),token:ntfsAccessLifetime.Token);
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
