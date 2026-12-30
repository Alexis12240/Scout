namespace Scout.Core;

public enum NtfsServiceState { Missing, Stopped, Running, Unavailable }
public enum NtfsRootKind { Ntfs, Compatible, Unavailable }
public enum NtfsRuntimeState { NotChecked, Checking, NoRoots, Compatible, AuthorizationRequired, Preparing, ComponentMissing, Ready, Degraded, Faulted }
public sealed record NtfsRuntimeRoot(string Root,NtfsRootKind Kind);
public sealed record NtfsRuntimeInspection(IReadOnlyList<NtfsRuntimeRoot> Roots,NtfsServiceState Service,bool PayloadAvailable,bool AlwaysOn=false);
public sealed record NtfsRuntimeSnapshot(NtfsRuntimeState State,int NativeRoots,int CompatibleRoots,int VerifiedRoots,bool AuthorizationDeclined=false,string? FailureClass=null,NtfsServiceState Service=NtfsServiceState.Missing,bool AlwaysOn=false,bool PayloadAvailable=false)
{
    /// <summary>The component is in place, working or at rest. <see cref="AlwaysOn"/> is one from before, which starts with
    /// Windows and never closes: preparing it again changes that.</summary>
    public bool Installed=>Service is NtfsServiceState.Running or NtfsServiceState.Stopped;
}
public interface INtfsRuntimeHost
{
    Task<NtfsRuntimeInspection> InspectAsync(IReadOnlyList<string> roots,CancellationToken token);
    Task<bool> StartAsync(CancellationToken token);
    // False means the user dismissed Windows authorization, not verified readiness.
    Task<bool> ProvisionAsync(CancellationToken token);
    /// <summary>Only with <paramref name="component"/> is the component asked: a check now and then must not keep it awake.</summary>
    Task<IReadOnlyList<NtfsRootHealth>> ProbeAsync(IReadOnlyList<string> roots,bool component,CancellationToken token);
}

/// <summary>Lifecycle of Scout's integrated NTFS component. No elevation in a
/// query or periodic check: provisioning is a separately authorized preparation.
/// Host actions drain before another scope/check enters this owner.</summary>
public sealed class NtfsRuntimeCoordinator(INtfsRuntimeHost host)
{
    readonly SemaphoreSlim gate=new(1,1);
    NtfsRuntimeSnapshot snapshot=new(NtfsRuntimeState.NotChecked,0,0,0);
    public NtfsRuntimeSnapshot Snapshot=>Volatile.Read(ref snapshot);
    public void ResetAfterDrain()
    {
        if(!gate.Wait(0))throw new InvalidOperationException("El componente NTFS debe drenarse antes de cambiar su alcance.");
        try{Set(new(NtfsRuntimeState.NotChecked,0,0,0));}finally{gate.Release();}
    }
    public async Task<NtfsRuntimeSnapshot> EnsureAsync(IEnumerable<string> roots,bool authorize=false,CancellationToken token=default)
    {
        var captured=roots.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        await gate.WaitAsync(token).ConfigureAwait(false);
        var before=Snapshot;
        try
        {
            Set(before with{State=NtfsRuntimeState.Checking});
            var inspection=await host.InspectAsync(captured,token).ConfigureAwait(false);token.ThrowIfCancellationRequested();
            var selected=inspection.Roots.Where(r=>r.Kind==NtfsRootKind.Ntfs).Select(r=>r.Root).ToArray();
            int compatible=inspection.Roots.Count(r=>r.Kind==NtfsRootKind.Compatible);
            bool inaccessible=inspection.Roots.Any(r=>r.Kind==NtfsRootKind.Unavailable);
            NtfsRuntimeSnapshot Result(NtfsRuntimeState state,int verified=0,bool declined=false)=>new(state,selected.Length,compatible,verified,declined,Service:inspection.Service,AlwaysOn:inspection.AlwaysOn,PayloadAvailable:inspection.PayloadAvailable);
            if(captured.Length==0)return Set(Result(NtfsRuntimeState.NoRoots));
            if(selected.Length==0)return Set(Result(inaccessible?NtfsRuntimeState.Degraded:NtfsRuntimeState.Compatible));
            bool running=inspection.Service==NtfsServiceState.Running;
            // The journal is readable without the component (standard-user source), so
            // roots are verified whether or not it runs: elevation is never a precondition.
            // Explicit authorize=true from Preferences/NTFS still lets the user opt into the elevated MFT service.
            int verified=await Verify(selected,false,token).ConfigureAwait(false);
            if(verified<selected.Length&&!running&&inspection.Service==NtfsServiceState.Stopped)running=await host.StartAsync(token).ConfigureAwait(false);
            if(verified<selected.Length&&running)verified=await Verify(selected,true,token).ConfigureAwait(false);
            bool installed=running||inspection.Service==NtfsServiceState.Stopped;
            if(verified==selected.Length&&(!authorize||installed&&!inspection.AlwaysOn))return Set(Result(inaccessible?NtfsRuntimeState.Degraded:NtfsRuntimeState.Ready,verified));
            if(!authorize)return Set(Result(running||inspection.Service==NtfsServiceState.Unavailable?NtfsRuntimeState.Degraded:NtfsRuntimeState.AuthorizationRequired,verified));
            if(!inspection.PayloadAvailable)return Set(Result(verified==selected.Length&&!inaccessible?NtfsRuntimeState.Ready:NtfsRuntimeState.ComponentMissing,verified));
            Set(Result(NtfsRuntimeState.Preparing,verified));
            bool accepted=await host.ProvisionAsync(token).ConfigureAwait(false);token.ThrowIfCancellationRequested();
            if(!accepted)return Set(Result(verified==selected.Length&&!inaccessible?NtfsRuntimeState.Ready:NtfsRuntimeState.AuthorizationRequired,verified,true));
            // Exit code or SCM 'running' alone is never evidence of USN access.
            inspection=await host.InspectAsync(captured,token).ConfigureAwait(false);
            verified=inspection.Service==NtfsServiceState.Running?await Verify(selected,true,token).ConfigureAwait(false):verified;
            token.ThrowIfCancellationRequested();
            return Set(Result(verified==selected.Length&&!inaccessible?NtfsRuntimeState.Ready:NtfsRuntimeState.Degraded,verified));
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){Set(before);throw;}
        catch(Exception error){Set(Snapshot with{State=NtfsRuntimeState.Faulted,FailureClass=error.GetType().Name});throw;}
        finally{gate.Release();}
    }
    async Task<int> Verify(string[] roots,bool component,CancellationToken token)
    {
        var health=await host.ProbeAsync(roots,component,token).ConfigureAwait(false);token.ThrowIfCancellationRequested();
        return roots.Count(root=>health.Any(h=>h.Healthy&&string.Equals(h.Root,root,StringComparison.OrdinalIgnoreCase)));
    }
    NtfsRuntimeSnapshot Set(NtfsRuntimeSnapshot value){Volatile.Write(ref snapshot,value);return value;}
}
