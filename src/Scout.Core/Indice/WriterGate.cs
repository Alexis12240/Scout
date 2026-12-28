namespace Scout.Core;

/// <summary>One writer at a time, in order of arrival. SemaphoreSlim lets whoever
/// releases it take it again before a waiter wakes up, so a sweep that writes one batch
/// after another could keep a changed file waiting until it ended. Here a release hands
/// the turn to the first one waiting.</summary>
internal sealed class WriterGate
{
    readonly object gate = new();
    readonly LinkedList<TaskCompletionSource> waiting = new();
    bool taken;

    public void Wait(CancellationToken token = default) => WaitAsync(token).GetAwaiter().GetResult();

    public Task WaitAsync(CancellationToken token = default)
    {
        if (token.IsCancellationRequested) return Task.FromCanceled(token);
        TaskCompletionSource turn;
        lock (gate)
        {
            if (!taken)
            {
                taken = true;
                return Task.CompletedTask;
            }
            turn = new(TaskCreationOptions.RunContinuationsAsynchronously);
            waiting.AddLast(turn);
        }
        return token.CanBeCanceled ? CancellableAsync(turn, token) : turn.Task;
    }

    async Task CancellableAsync(TaskCompletionSource turn, CancellationToken token)
    {
        // A turn already handed over stays handed over: only one of the two outcomes wins.
        using var registration = token.Register(() =>
        {
            if (!turn.TrySetCanceled(token)) return;
            lock (gate) waiting.Remove(turn);
        });
        await turn.Task.ConfigureAwait(false);
    }

    public void Release()
    {
        lock (gate)
        {
            if (!taken) throw new SemaphoreFullException();
            while (waiting.First is { } next)
            {
                waiting.RemoveFirst();
                if (next.Value.TrySetResult()) return;
            }
            taken = false;
        }
    }
}
