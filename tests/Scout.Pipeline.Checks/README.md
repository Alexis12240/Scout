# Checkpoint pipeline checks

Run `dotnet run --project tests/Scout.Pipeline.Checks -c Release`.

The linked production helper allows exactly one checkpoint task to overlap the following inference. Barrier-controlled fixtures prove overlap and serialized writes without SQLite, model processes, UI, file corpus or GPU. They cover error propagation, cancelled enqueues and active writes, drain on disposal, simultaneous enqueue/disposal, bounded vector snapshots and preservation of simultaneous inference/save failures.

`QueueSaveAsync(save, token)` drains the previous write, rejects a cancelled/closed/failed pipeline, then schedules the next callback. It returns without waiting for that new write. `ThrowIfFailed()` only inspects completed writes and never blocks on an active one. `FlushAsync()` observes and removes the pending write; an observed failure prevents future enqueues, while disposal does not rethrow it a second time after a failed explicit Flush. A failure first observed during Dispose remains the Dispose result.

The callback must check document signature and cancellation immediately before persistence. The generic overload cannot inspect the caller's captured data. The vector overload validates 1–8 finite vectors of dimension 256 and owns a snapshot for its one writer; callers must keep supplied input unchanged until enqueue returns. A cancelled operation still drains an already-started write. Cancellation is not a claim that an already-running database transaction was rolled back.

Always flush before the document's atomic completion/Put or abandoning that document context. Use `await using` on every path, or `SemanticBatchPipeline.RunAsync` to aggregate an inference error and a separate checkpoint error rather than masking either during cleanup. These tests establish scheduling/lifecycle, not an end-to-end speedup or database crash-recovery result.
