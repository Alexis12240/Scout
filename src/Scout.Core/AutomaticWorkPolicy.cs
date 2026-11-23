namespace Scout.Core;

public enum AutomaticWorkState { Idle, Scheduled, WaitingRetry, Running }

/// <summary>Coalesces wakeups without holding a lease, model or resource permit.
/// Durable stores remain the authority for eligibility and restart recovery.</summary>
public sealed class AutomaticWorkPolicy(TimeProvider? timeProvider = null)
{
    readonly object gate = new();
    readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    DateTimeOffset? due, lastStart;
    bool running, blockedReported;
    int blockedPasses;
    public DateTimeOffset? NextAttempt { get { lock(gate)return due; } }
    public bool Requested { get { lock(gate)return due is not null; } }
    public AutomaticWorkState State { get { lock(gate)return running ? AutomaticWorkState.Running : due is null ? AutomaticWorkState.Idle : due>clock.GetUtcNow() ? AutomaticWorkState.WaitingRetry : AutomaticWorkState.Scheduled; } }
    public void Request()
    {
        lock(gate){blockedPasses=0;Schedule(clock.GetUtcNow());}
    }
    public void Retry(TimeSpan delay)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay,TimeSpan.Zero);
        lock(gate)Schedule(clock.GetUtcNow()+delay);
    }
    /// <summary>Pause after the engine was stopped for exceeding a resource budget. The
    /// worker is released at the stop, so its memory is returned; the pass resumes on its
    /// own. Such a stop used to count as a pass error, which left automatic indexing off
    /// until the user pressed resume.</summary>
    public static readonly TimeSpan ResourceStopRetry = TimeSpan.FromMinutes(5);
    public void ResourceStopped() => Retry(ResourceStopRetry);
    public void Blocked()
    {
        lock(gate)
        {
            // An unclaimable queue must not trigger repeated full planning every tick.
            double seconds=Math.Min(300,30*Math.Pow(2,Math.Min(blockedPasses,4)));
            if(!blockedReported){blockedPasses++;blockedReported=true;}
            Schedule(clock.GetUtcNow()+TimeSpan.FromSeconds(seconds));
        }
    }
    void Schedule(DateTimeOffset when){if(due is null||when<due)due=when;}
    public bool TryStart(bool eligible)
    {
        lock(gate)
        {
            var now=clock.GetUtcNow();
            if(!eligible||running||due is null||due>now||lastStart is {} last&&now-last<TimeSpan.FromSeconds(10))return false;
            due=null;lastStart=now;running=true;blockedReported=false;return true;
        }
    }
    public void Complete(){lock(gate)running=false;}
    public void Stop(){lock(gate){due=null;blockedPasses=0;}}
}
