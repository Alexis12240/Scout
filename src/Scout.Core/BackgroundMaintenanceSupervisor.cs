namespace Scout.Core;

public sealed class BackgroundMaintenanceScopeChangedException(CancellationToken token)
    : OperationCanceledException("El alcance del mantenimiento cambió.",token);

public enum BackgroundMaintenanceKind { PdfText, MftDiscovery, ContentHash, ContentExtraction, MediaRelocation, NtfsRuntime }
public enum MaintenanceBlockReason { None, Closing, ManualInitialization, NotReady, ScopeChanging, Paused, Foreground, Scan, Metadata }
public enum MaintenanceHealthState { Idle, Running, CoolingDown, WaitingRetry, RecoveryReady, Blocked, Closing, Closed }
public sealed record BackgroundMaintenanceContext(bool Ready,bool Paused=false,bool Foreground=false,bool Scanning=false,
    bool ApplyingChanges=false,bool ScopeChanging=false,bool Closing=false,bool ManualInitialization=false);
public sealed record MaintenanceDomainHealth(BackgroundMaintenanceKind Kind,MaintenanceHealthState State,MaintenanceBlockReason BlockReason,MaintenancePollSnapshot Poll);
public sealed record BackgroundMaintenanceHealth(bool Closing,int Active,int Faulted,IReadOnlyList<MaintenanceDomainHealth> Domains)
{public string? CancellationFailureClass {get;init;} public bool Suspended {get;init;}}

/// <summary>Owns health, retry admission and physical draining of the bounded
/// background maintenance domains. No parser, business SQL, inference, timer or
/// periodic task lives here. Durable recovery remains with each domain's store.</summary>
public sealed class BackgroundMaintenanceSupervisor : IAsyncDisposable
{
    sealed class Lane(TimeProvider clock)
    {public readonly MaintenancePollPolicy Poll=new(clock);public MaintenanceBlockReason Block;}
    readonly object gate=new();readonly TimeProvider clock;
    readonly Dictionary<BackgroundMaintenanceKind,Lane> lanes;
    readonly CancellationTokenSource lifetime=new();
    readonly TaskCompletionSource drained=new(TaskCreationOptions.RunContinuationsAsynchronously);
    bool closing,suspended;int active;string? cancellationFailure;
    CancellationTokenSource scopeLifetime=new();
    TaskCompletionSource scopeDrained=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public BackgroundMaintenanceSupervisor(TimeProvider? clock=null)
    {this.clock=clock??TimeProvider.System;lanes=Enum.GetValues<BackgroundMaintenanceKind>().ToDictionary(k=>k,_=>new Lane(this.clock));}
    Lane Get(BackgroundMaintenanceKind kind)=>lanes.TryGetValue(kind,out var lane)?lane:throw new ArgumentOutOfRangeException(nameof(kind));
    public BackgroundMaintenanceHealth Snapshot
    {
        get
        {
            lock(gate)
            {
                var now=clock.GetUtcNow();var domains=lanes.Select(pair=>
                {
                    var p=pair.Value.Poll.Snapshot;
                    var state=p.Active?(closing?MaintenanceHealthState.Closing:MaintenanceHealthState.Running)
                        :closing?MaintenanceHealthState.Closed
                        :p.ConsecutiveFailures>0?(now<p.NextAttempt?MaintenanceHealthState.WaitingRetry:MaintenanceHealthState.RecoveryReady)
                        :suspended?MaintenanceHealthState.Blocked
                        :pair.Value.Block!=MaintenanceBlockReason.None?MaintenanceHealthState.Blocked
                        :now<p.NextAttempt?MaintenanceHealthState.CoolingDown:MaintenanceHealthState.Idle;
                    return new MaintenanceDomainHealth(pair.Key,state,suspended?MaintenanceBlockReason.ScopeChanging:pair.Value.Block,p);
                }).ToArray();
                return new(closing,active,domains.Count(d=>d.Poll.ConsecutiveFailures>0),Array.AsReadOnly(domains)){CancellationFailureClass=cancellationFailure,Suspended=suspended};
            }
        }
    }
    static MaintenanceBlockReason Block(BackgroundMaintenanceKind kind,BackgroundMaintenanceContext c)
        =>c.Closing?MaintenanceBlockReason.Closing:c.ManualInitialization?MaintenanceBlockReason.ManualInitialization
        :!c.Ready?MaintenanceBlockReason.NotReady:c.ScopeChanging?MaintenanceBlockReason.ScopeChanging
        :c.Paused?MaintenanceBlockReason.Paused:c.Foreground?MaintenanceBlockReason.Foreground
        // Content extraction commits only for the revision it captured, and the
        // sweep already interleaves extraction batches: blocking it for a whole
        // reconciliation left new files and the backlog unread for its duration.
        :c.Scanning&&kind is not (BackgroundMaintenanceKind.PdfText or BackgroundMaintenanceKind.ContentExtraction)?MaintenanceBlockReason.Scan
        :c.ApplyingChanges&&kind is BackgroundMaintenanceKind.ContentHash or BackgroundMaintenanceKind.MftDiscovery or BackgroundMaintenanceKind.MediaRelocation?MaintenanceBlockReason.Metadata
        :MaintenanceBlockReason.None;
    public Task<MaintenancePollResult> RunAsync(BackgroundMaintenanceKind kind,BackgroundMaintenanceContext context,
        Func<CancellationToken,Task<bool>> operation,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(context);ArgumentNullException.ThrowIfNull(operation);var lane=Get(kind);
        token.ThrowIfCancellationRequested();CancellationToken scopeToken;
        lock(gate)
        {
            lane.Block=closing?MaintenanceBlockReason.Closing:suspended?MaintenanceBlockReason.ScopeChanging:Block(kind,context);
            if(lane.Block!=MaintenanceBlockReason.None)return Task.FromResult(MaintenancePollResult.Skipped);
            active++;scopeToken=scopeLifetime.Token;
        }
        return RunCore();
        async Task<MaintenancePollResult> RunCore()
        {
            try
            {
                using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token,scopeToken);
                return await lane.Poll.RunAsync(operation,linked.Token).ConfigureAwait(false);
            }
            catch(OperationCanceledException)when(scopeToken.IsCancellationRequested&&!token.IsCancellationRequested&&!lifetime.IsCancellationRequested)
            {throw new BackgroundMaintenanceScopeChangedException(scopeToken);}
            finally{lock(gate){active--;if(active==0){if(closing)drained.TrySetResult();if(suspended)scopeDrained.TrySetResult();}}}
        }
    }
    public void Wake(BackgroundMaintenanceKind kind){lock(gate){if(!closing)Get(kind).Poll.Wake();}}
    public void WakeAll(){lock(gate){if(closing)return;foreach(var lane in lanes.Values)lane.Poll.Wake();}}
    public void Retry(BackgroundMaintenanceKind kind){lock(gate){var lane=Get(kind);if(!closing)lane.Poll.Retry();}}
    public Task SuspendAndDrainAsync()
    {
        CancellationTokenSource retired;
        lock(gate)
        {
            if(closing)return drained.Task;if(suspended)return scopeDrained.Task;
            suspended=true;scopeDrained=new(TaskCreationOptions.RunContinuationsAsynchronously);retired=scopeLifetime;
            if(active==0)scopeDrained.TrySetResult();
        }
        try{retired.Cancel();}catch(AggregateException error){lock(gate)cancellationFailure=error.GetType().Name;}
        return scopeDrained.Task;
    }
    public void Resume()
    {
        CancellationTokenSource retired;
        lock(gate)
        {
            if(closing||!suspended)return;
            if(active!=0)throw new InvalidOperationException("El mantenimiento anterior debe drenarse antes de cambiar de alcance.");
            retired=scopeLifetime;scopeLifetime=new();suspended=false;
            foreach(var lane in lanes.Values){lane.Block=MaintenanceBlockReason.None;lane.Poll.Retry();}
        }
        retired.Dispose();
    }
    public Task CloseAsync()
    {
        lock(gate){if(closing)return drained.Task;closing=true;if(active==0)drained.TrySetResult();}
        try{lifetime.Cancel();}catch(AggregateException error){lock(gate)cancellationFailure=error.GetType().Name;}
        return drained.Task;
    }
    public async ValueTask DisposeAsync()=>await CloseAsync().ConfigureAwait(false);
}
