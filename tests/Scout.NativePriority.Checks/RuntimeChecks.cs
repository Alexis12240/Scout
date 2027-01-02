using Scout.Core;
static class RuntimeChecks
{
    sealed class Host:INtfsRuntimeHost
    {
        public NtfsServiceState Service=NtfsServiceState.Missing;
        public bool Payload=true,Healthy=true,Accept=true,StartWorks=true,ProvisionRuns=true,StandardJournal,AlwaysOn;
        public int Starts,Provisions,Probes,Inspections,Asked;
        public Func<IReadOnlyList<string>,CancellationToken,Task<NtfsRuntimeInspection>>? Inspect;
        public Func<CancellationToken,Task<bool>>? Prepare;
        public Task<NtfsRuntimeInspection> InspectAsync(IReadOnlyList<string> roots,CancellationToken token)
        {
            Inspections++;return Inspect is null?Task.FromResult(new NtfsRuntimeInspection(roots.Select(r=>new NtfsRuntimeRoot(r,r.StartsWith("compat")?NtfsRootKind.Compatible:r.StartsWith("offline")?NtfsRootKind.Unavailable:NtfsRootKind.Ntfs)).ToArray(),Service,Payload,AlwaysOn)):Inspect(roots,token);
        }
        public Task<bool> StartAsync(CancellationToken token){Starts++;if(StartWorks)Service=NtfsServiceState.Running;return Task.FromResult(StartWorks);}
        public async Task<bool> ProvisionAsync(CancellationToken token)
        {Provisions++;if(Prepare is not null)return await Prepare(token);if(Accept&&ProvisionRuns){Service=NtfsServiceState.Running;AlwaysOn=false;}return Accept;}
        public Task<IReadOnlyList<NtfsRootHealth>> ProbeAsync(IReadOnlyList<string> roots,bool component,CancellationToken token)
        {Probes++;if(component)Asked++;return Task.FromResult<IReadOnlyList<NtfsRootHealth>>(roots.Select(r=>new NtfsRootHealth(r,(component?Service==NtfsServiceState.Running:StandardJournal)&&Healthy&&!r.EndsWith("denied"),DateTimeOffset.UtcNow,"fixture")).ToArray());}
    }
    public static async Task Run(Action<bool,string> check)
    {
        var legacySettings=System.Text.Json.JsonSerializer.Deserialize<ScoutSettings>("{\"NtfsSetupExplained\":true}")!;
        check(!legacySettings.NtfsRuntimeAuthorizationAttempted,"legacy explanation preference does not disable integrated NTFS preparation");
        legacySettings.NtfsRuntimeAuthorizationAttempted=true;
        check(System.Text.Json.JsonSerializer.Deserialize<ScoutSettings>(System.Text.Json.JsonSerializer.Serialize(legacySettings))!.NtfsRuntimeAuthorizationAttempted,"authorization attempt survives settings serialization without introducing an NTFS enable switch");
        // The change journal reads as a standard user: with no component installed, an NTFS
        // root is ready without any Windows authorization prompt.
        {
            var standard=new Host{StandardJournal=true};var standardRuntime=new NtfsRuntimeCoordinator(standard);
            var readyStandard=await standardRuntime.EnsureAsync(["native","compat-share"]);
            check(readyStandard is{State:NtfsRuntimeState.Ready,VerifiedRoots:1,CompatibleRoots:1,Service:NtfsServiceState.Missing}
                &&standard.Provisions==0&&standard.Starts==0,"a root readable through the standard-user journal is ready without installing or starting the elevated component");
            var optedIn=await standardRuntime.EnsureAsync(["native","compat-share"],authorize:true);
            check(optedIn is{State:NtfsRuntimeState.Ready,Service:NtfsServiceState.Running}&&standard.Provisions==1,
                "explicit authorize=true still allows standard-user opt-in to install Scout.Ntfs.Service");
            // At rest is how it spends the day: neither a check nor the button wakes it or installs it again.
            standard.Service=NtfsServiceState.Stopped;int asked=standard.Asked;
            for(int i=0;i<5;i++)await standardRuntime.EnsureAsync(["native"]);
            var again=await standardRuntime.EnsureAsync(["native"],authorize:true);
            check(again is{State:NtfsRuntimeState.Ready,Installed:true}&&standard.Starts==0&&standard.Asked==asked&&standard.Provisions==1,
                "a component at rest stays at rest while the standard-user journal answers");
            // One from before, which starts with Windows, is only changed when the user asks.
            standard.Service=NtfsServiceState.Running;standard.AlwaysOn=true;
            var before=await standardRuntime.EnsureAsync(["native"]);
            check(before is{State:NtfsRuntimeState.Ready,AlwaysOn:true}&&standard.Provisions==1&&standard.Asked==asked,"an earlier component is recognized without asking Windows for anything");
            var renewed=await standardRuntime.EnsureAsync(["native"],authorize:true);
            check(renewed is{State:NtfsRuntimeState.Ready,AlwaysOn:false}&&standard.Provisions==2,"preparing it again leaves it on demand");
        }
        var host=new Host();var runtime=new NtfsRuntimeCoordinator(host);
        check((await runtime.EnsureAsync([])).State==NtfsRuntimeState.NoRoots&&host.Provisions==0,"empty Scout scope never installs an unnecessary NTFS component");
        check((await runtime.EnsureAsync(["compat-network"])).State==NtfsRuntimeState.Compatible&&host.Provisions==0,"unsupported filesystem uses its required compatible provider rather than requesting elevation");
        check((await runtime.EnsureAsync(["offline-volume"])).State==NtfsRuntimeState.Degraded,"unavailable volumes are not presented as verified native readiness");
        check((await runtime.EnsureAsync(["native"])).State==NtfsRuntimeState.AuthorizationRequired&&host.Provisions==0,"normal NTFS startup reports a required component without elevating in a background probe");
        host.Payload=false;check((await runtime.EnsureAsync(["native"],true)).State==NtfsRuntimeState.ComponentMissing&&host.Provisions==0,"missing packaged component is explicit and never launches an unusable UAC request");
        host.Payload=true;host.Accept=false;var declined=await runtime.EnsureAsync(["native"],true);
        check(declined is{State:NtfsRuntimeState.AuthorizationRequired,AuthorizationDeclined:true}&&host.Provisions==1,"dismissed Windows authorization remains incomplete instead of becoming a successful compatible setup");
        for(int i=0;i<20;i++)await runtime.EnsureAsync(["native"]);
        check(host.Provisions==1,"periodic readiness checks cannot repeat Windows authorization after cancellation");
        host.Accept=true;var ready=await runtime.EnsureAsync(["native","compat-share"],true);
        check(ready is{State:NtfsRuntimeState.Ready,NativeRoots:1,VerifiedRoots:1,CompatibleRoots:1}&&host.Probes>0,"preparation verifies journal access and keeps native plus compatible roots in one Scout lifecycle");
        host.Service=NtfsServiceState.Stopped;int installs=host.Provisions;
        check((await runtime.EnsureAsync(["native"])).State==NtfsRuntimeState.Ready&&host.Starts==1&&host.Provisions==installs,"a stopped integrated component starts normally and reconnects without another elevation");
        host.Service=NtfsServiceState.Stopped;host.StartWorks=false;
        check((await runtime.EnsureAsync(["native"])).State==NtfsRuntimeState.AuthorizationRequired&&host.Provisions==installs,"denied normal service start requests preparation rather than silently accepting a stopped component");
        host.Service=NtfsServiceState.Running;host.Healthy=false;
        check((await runtime.EnsureAsync(["native"])).State==NtfsRuntimeState.Degraded,"SCM running status alone cannot claim usable MFT USN access");
        host.Healthy=true;var partial=await runtime.EnsureAsync(["native","native-denied"]);
        check(partial is{State:NtfsRuntimeState.Degraded,NativeRoots:2,VerifiedRoots:1},"one authorized root cannot mask another root whose journal access failed");
        host.Service=NtfsServiceState.Missing;host.ProvisionRuns=false;
        check((await runtime.EnsureAsync(["native"],true)).State==NtfsRuntimeState.Degraded,"successful installer exit without a running verified provider does not complete Scout preparation");
        host.ProvisionRuns=true;host.Inspect=(_,_)=>throw new IOException("private path should not enter health");bool failed=false;
        try{await runtime.EnsureAsync(["native"]);}catch(IOException){failed=true;}
        check(failed&&runtime.Snapshot is{State:NtfsRuntimeState.Faulted,FailureClass:nameof(IOException)},"runtime lifecycle retains the fault class and propagates failure to common supervision");
        host.Inspect=null;host.Service=NtfsServiceState.Running;
        check((await runtime.EnsureAsync(["native"])) is{State:NtfsRuntimeState.Ready,FailureClass:null},"only a successful fresh verification recovers the lifecycle after a fault");
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var drain=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Service=NtfsServiceState.Missing;host.Prepare=async _=>{entered.SetResult();await drain.Task;host.Service=NtfsServiceState.Running;return true;};
        using var stop=new CancellationTokenSource();var pending=runtime.EnsureAsync(["native"],true,stop.Token);await entered.Task;stop.Cancel();
        int inspected=host.Inspections;var replacement=runtime.EnsureAsync(["native-new"]);
        check(!pending.IsCompleted&&!replacement.IsCompleted&&host.Inspections==inspected,"cancelled preparation drains physically before a replacement scope can inspect or reconnect");
        bool rejected=false;try{runtime.ResetAfterDrain();}catch(InvalidOperationException){rejected=true;}
        check(rejected,"scope reset cannot erase the state of a still-running privileged preparation");
        drain.SetResult();bool cancelled=false;try{await pending;}catch(OperationCanceledException){cancelled=true;}
        check(cancelled&&(await replacement).State==NtfsRuntimeState.Ready,"a physically drained cancelled preparation cannot orphan the next scope");
        runtime.ResetAfterDrain();check(runtime.Snapshot.State==NtfsRuntimeState.NotChecked,"a new drained scope cannot inherit the old scope's verified-ready label");
        await using var supervisor=new BackgroundMaintenanceSupervisor();int callbacks=0;
        foreach(var context in new[]{new BackgroundMaintenanceContext(true,Foreground:true),new BackgroundMaintenanceContext(true,Paused:true),new BackgroundMaintenanceContext(true,ScopeChanging:true)})
            await supervisor.RunAsync(BackgroundMaintenanceKind.NtfsRuntime,context,_=>{callbacks++;return Task.FromResult(false);});
        check(callbacks==0,"integrated NTFS runtime checks honor foreground pause and scope policy before contacting Windows");
    }
}
