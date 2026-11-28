namespace Scout.Core;

public enum AutomaticWorkState { Idle, Scheduled, WaitingRetry, Running }

/// <summary>Coalesces wakeups without holding a lease, model or resource permit.
/// Durable stores remain the authority for eligibility and restart recovery.</summary>
public sealed class AutomaticWorkPolicy(TimeProvider? timeProvider = null)
{
    public const double MinBlockedBackoffSeconds = 30;
    public const double MaxBlockedBackoffSeconds = 300;
    const int MaxBlockedBackoffExponent = 4;
    public static readonly TimeSpan MinPassRestartInterval = TimeSpan.FromSeconds(10);

    /// <summary>Pause after the engine was stopped for exceeding a resource budget. The
    /// worker is released at the stop, so its memory is returned; the pass resumes on its
    /// own. Such a stop used to count as a pass error, which left automatic indexing off
    /// until the user pressed resume.</summary>
    public static readonly TimeSpan ResourceStopRetry = TimeSpan.FromMinutes(5);

    /// <summary>Consecutive failed passes after which automatic work stops for the user.</summary>
    public const int MaxConsecutiveFailures = 5;

    readonly object gate = new();
    readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    DateTimeOffset? due, lastStart, failureWaitUntil;
    bool running, blockedReported;
    int blockedPasses, failedPasses;

    public DateTimeOffset? NextAttempt { get { lock (gate) return due; } }
    public bool Requested { get { lock (gate) return due is not null; } }
    public AutomaticWorkState State
    {
        get
        {
            lock (gate)
            {
                return running ? AutomaticWorkState.Running
                    : due is null ? AutomaticWorkState.Idle
                    : due > clock.GetUtcNow() ? AutomaticWorkState.WaitingRetry
                    : AutomaticWorkState.Scheduled;
            }
        }
    }

    public void Request()
    {
        lock (gate)
        {
            blockedPasses = 0;
            Schedule(clock.GetUtcNow());
        }
    }

    public void Retry(TimeSpan delay)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        lock (gate) Schedule(clock.GetUtcNow() + delay);
    }

    public void ResourceStopped() => Retry(ResourceStopRetry);

    public int ConsecutiveFailures { get { lock (gate) return failedPasses; } }

    /// <summary>Record a failed pass. A failure (an engine deadline, a busy database) used
    /// to switch automatic work off until the user resumed it; now the pass is retried on
    /// its own after 1, 2, 4 and 8 minutes, and file changes cannot shorten that wait.
    /// Returns false once <see cref="MaxConsecutiveFailures"/> failures in a row stop
    /// automatic work: a failure that keeps repeating is for the user to review.</summary>
    public bool PassFailed()
    {
        lock (gate)
        {
            failedPasses++;
            if (failedPasses >= MaxConsecutiveFailures)
            {
                due = null;
                failureWaitUntil = null;
                return false;
            }
            var until = clock.GetUtcNow() + TimeSpan.FromMinutes(Math.Pow(2, failedPasses - 1));
            failureWaitUntil = until;
            due = until;
            return true;
        }
    }

    /// <summary>A pass completed: the next failure starts the waits from the beginning.</summary>
    public void PassSucceeded()
    {
        lock (gate)
        {
            failedPasses = 0;
            failureWaitUntil = null;
        }
    }

    /// <summary>The user resumed automatic work after it stopped for repeated failures.</summary>
    public void ClearFailures()
    {
        lock (gate)
        {
            failedPasses = 0;
            failureWaitUntil = null;
        }
    }

    public void Blocked()
    {
        lock (gate)
        {
            // An unclaimable queue must not trigger repeated full planning every tick.
            double seconds = Math.Min(MaxBlockedBackoffSeconds, MinBlockedBackoffSeconds * Math.Pow(2, Math.Min(blockedPasses, MaxBlockedBackoffExponent)));
            if (!blockedReported)
            {
                blockedPasses++;
                blockedReported = true;
            }
            Schedule(clock.GetUtcNow() + TimeSpan.FromSeconds(seconds));
        }
    }

    void Schedule(DateTimeOffset when)
    {
        // After a failure, no wakeup runs the pass before its wait ends.
        if (failureWaitUntil is { } wait && when < wait)
        {
            when = wait;
        }
        if (due is null || when < due)
        {
            due = when;
        }
    }

    public bool TryStart(bool eligible)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            if (!eligible || running || due is null || due > now || lastStart is { } last && now - last < MinPassRestartInterval)
            {
                return false;
            }
            due = null;
            lastStart = now;
            running = true;
            blockedReported = false;
            return true;
        }
    }

    public void Complete() { lock (gate) running = false; }

    public void Stop()
    {
        lock (gate)
        {
            due = null;
            blockedPasses = 0;
            failedPasses = 0;
            failureWaitUntil = null;
        }
    }
}
