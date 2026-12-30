namespace Scout.Core;

/// <summary>
/// Decides when a failure to apply the durable change journal must fall back to a
/// whole-catalog reconciliation. The journal keeps every unconfirmed event and gap, so a
/// cancelled or transiently failing apply is simply retried on the next tick; only a
/// failure that repeats is treated as lost coverage.
/// </summary>
public sealed class JournalApplyFailurePolicy(int threshold=3)
{
    int consecutive;
    public int ConsecutiveFailures=>consecutive;

    /// <summary>Returns true when this failure should force a full reconciliation.</summary>
    public bool RecordFailure(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        // Shutdown, a configuration change or a superseded turn: nothing was lost.
        if(error is OperationCanceledException)return false;
        return ++consecutive>=threshold;
    }

    public void RecordSuccess()=>consecutive=0;
}
