namespace Scout.Core;

public enum MaintenancePollResult { Skipped, Idle, Advanced }
public sealed record MaintenancePollSnapshot(bool Active,DateTimeOffset NextAttempt,long Started,long Skipped,long Empty,long Failed)
{
    public long Advanced {get;init;}
    public long Cancelled {get;init;}
    public int ConsecutiveFailures {get;init;}
    public string? LastFailureClass {get;init;}
    public DateTimeOffset? LastFailureAt {get;init;}
    public DateTimeOffset? LastSuccessAt {get;init;}
}

/// <summary>Admission for externally ticked maintenance probes. No timer, task,
/// permit or model is retained while idle. The caller owns lifetime and draining.</summary>
public sealed class MaintenancePollPolicy(TimeProvider? timeProvider=null)
{
    readonly object gate=new();
    readonly TimeProvider clock=timeProvider??TimeProvider.System;
    bool active;long generation,started,skipped,empty,failed,advancedCount,cancelledCount;int emptyStreak,failureStreak;
    DateTimeOffset next=DateTimeOffset.MinValue,retryFloor=DateTimeOffset.MinValue;
    DateTimeOffset? lastFailureAt,lastSuccessAt;string? failureClass;
    public MaintenancePollSnapshot Snapshot
    {get{lock(gate)return new(active,next,started,skipped,empty,failed){Advanced=advancedCount,Cancelled=cancelledCount,ConsecutiveFailures=failureStreak,LastFailureClass=failureClass,LastFailureAt=lastFailureAt,LastSuccessAt=lastSuccessAt};}}
    // Progress in another domain wakes idle work, never defeats a failure deadline.
    public void Wake(){lock(gate){generation++;emptyStreak=0;next=retryFloor;}}
    // Explicit operator/configuration retry permits a probe; only success clears health.
    public void Retry(){lock(gate){generation++;emptyStreak=0;next=retryFloor=DateTimeOffset.MinValue;}}
    public async Task<MaintenancePollResult> RunAsync(Func<CancellationToken,Task<bool>> operation,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(operation);token.ThrowIfCancellationRequested();long captured;
        lock(gate)
        {
            if(active||clock.GetUtcNow()<next){skipped++;return MaintenancePollResult.Skipped;}
            captured=generation;active=true;started++;
        }
        bool advanced=false,cancelled=false;Exception? failure=null;
        try
        {
            advanced=await operation(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return advanced?MaintenancePollResult.Advanced:MaintenancePollResult.Idle;
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){cancelled=true;throw;}
        catch(Exception error){failure=error;throw;}
        finally
        {
            lock(gate)
            {
                active=false;var now=clock.GetUtcNow();
                if(failure is not null)
                {
                    failed++;failureStreak=Math.Min(32,failureStreak+1);failureClass=failure.GetType().Name;lastFailureAt=now;
                    retryFloor=now.AddSeconds(Math.Min(300,30*Math.Pow(2,Math.Min(failureStreak-1,4))));next=retryFloor;
                }
                else if(cancelled)
                {
                    cancelledCount++;if(generation==captured)next=retryFloor;
                }
                else
                {
                    failureStreak=0;failureClass=null;retryFloor=DateTimeOffset.MinValue;lastSuccessAt=now;
                    if(advanced)advancedCount++;else empty++;
                    // A wake during an old empty probe remains eligible immediately.
                    if(generation==captured)
                    {
                        if(advanced){emptyStreak=0;next=DateTimeOffset.MinValue;}
                        else next=now.AddSeconds(Math.Min(60,2*Math.Pow(2,Math.Min(emptyStreak++,5))));
                    }
                    else next=DateTimeOffset.MinValue;
                }
            }
        }
    }
}
