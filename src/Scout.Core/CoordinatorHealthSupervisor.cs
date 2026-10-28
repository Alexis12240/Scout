namespace Scout.Core;

public enum ScoutComponent { SearchNames, SearchLexical, SearchSemantic, InferenceProfile, InferenceText, InferenceMedia, PersistenceBody, ModelCreation, ModelRetirement, PersistenceVectorCheckpoint, PersistenceVectorPublication, PersistenceMediaCache, PersistenceMediaImage, PersistenceMediaPdf, PersistenceMediaTimeline, PersistenceTranscript }
public enum ComponentHealthState { Unobserved, Healthy, Busy, Degraded }
public sealed record ComponentHealthSnapshot(ScoutComponent Component,ComponentHealthState State,int Active,long Started,
    long Succeeded,long Failed,long Cancelled,long Deferred,long Recovered,string? CurrentFailureClass,DateTimeOffset? LastSuccessAt,DateTimeOffset? LastFailureAt);
public sealed record CoordinatorHealthSnapshot(int Active,int Faulted,IReadOnlyList<ComponentHealthSnapshot> Components);
public sealed record SupervisorHealthSnapshot(CoordinatorHealthSnapshot Coordinators,BackgroundMaintenanceHealth Maintenance)
{
    public int Active=>Coordinators.Active+Maintenance.Active;
    public int Faulted=>Coordinators.Faulted+Maintenance.Faulted;
}

/// <summary>Session-scoped, bounded health evidence shared by short-lived domain
/// owners. Start-order fences prevent an older completion from clearing a newer
/// fault. No inputs, paths, exception messages, callbacks, timers or work are retained.
/// This observes real outcomes; it never modifies durable receipts or retries writes.</summary>
public sealed class CoordinatorHealthSupervisor(TimeProvider? clock=null)
{
    sealed class State
    {
        public int Active;public long Started,Succeeded,Failed,Cancelled,Deferred,Recovered,Settled;
        public string? Fault;public DateTimeOffset? SuccessAt,FailureAt;
    }
    enum Outcome { Success, Failure, Cancellation, Deferred }
    readonly object gate=new();readonly TimeProvider time=clock??TimeProvider.System;
    readonly Dictionary<ScoutComponent,State> states=Enum.GetValues<ScoutComponent>().ToDictionary(c=>c,_=>new State());
    public CoordinatorHealthSnapshot Snapshot
    {
        get{lock(gate){var rows=states.Select(p=>new ComponentHealthSnapshot(p.Key,p.Value.Fault is not null?ComponentHealthState.Degraded:p.Value.Active>0?ComponentHealthState.Busy:p.Value.Succeeded>0?ComponentHealthState.Healthy:ComponentHealthState.Unobserved,
            p.Value.Active,p.Value.Started,p.Value.Succeeded,p.Value.Failed,p.Value.Cancelled,p.Value.Deferred,p.Value.Recovered,p.Value.Fault,p.Value.SuccessAt,p.Value.FailureAt)).ToArray();
            return new(rows.Sum(r=>r.Active),rows.Count(r=>r.CurrentFailureClass is not null),Array.AsReadOnly(rows));}}
    }
    public SupervisorHealthSnapshot Capture(BackgroundMaintenanceHealth maintenance)
    {ArgumentNullException.ThrowIfNull(maintenance);return new(Snapshot,maintenance);}
    public Operation Begin(ScoutComponent component)
    {lock(gate){if(!states.TryGetValue(component,out var state))throw new ArgumentOutOfRangeException(nameof(component));state.Active++;return new(this,component,++state.Started);}}
    void Finish(ScoutComponent component,long sequence,Outcome outcome,string? failure)
    {
        lock(gate)
        {
            var s=states[component];s.Active--;var now=time.GetUtcNow();
            switch(outcome)
            {
                case Outcome.Success:s.Succeeded++;s.SuccessAt=now;break;
                case Outcome.Failure:s.Failed++;s.FailureAt=now;break;
                case Outcome.Cancellation:s.Cancelled++;break;
                case Outcome.Deferred:s.Deferred++;break;
            }
            // Cancellation, deferral and CAS rejection are not evidence of recovery.
            if(outcome is not (Outcome.Success or Outcome.Failure)||sequence<s.Settled)return;
            s.Settled=sequence;
            if(outcome==Outcome.Failure)s.Fault=failure;
            else{if(s.Fault is not null)s.Recovered++;s.Fault=null;}
        }
    }
    public sealed class Operation:IDisposable
    {
        CoordinatorHealthSupervisor? owner;readonly ScoutComponent component;readonly long sequence;
        internal Operation(CoordinatorHealthSupervisor owner,ScoutComponent component,long sequence){this.owner=owner;this.component=component;this.sequence=sequence;}
        void End(Outcome outcome,string? failure=null)=>Interlocked.Exchange(ref owner,null)?.Finish(component,sequence,outcome,failure);
        public void Succeed()=>End(Outcome.Success);
        public void Fail(Exception error){ArgumentNullException.ThrowIfNull(error);End(Outcome.Failure,error.GetType().Name);}
        public void Cancel()=>End(Outcome.Cancellation);
        public void Defer()=>End(Outcome.Deferred);
        public void Dispose()=>End(Outcome.Failure,"UnsettledOperation");
    }
}
