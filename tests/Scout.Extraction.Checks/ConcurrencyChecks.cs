using Scout.Core;

static class ConcurrencyChecks
{
    public static async Task Run(string parent, Action<bool, string> check)
    {
        string root = Path.Combine(parent, "concurrent-extraction");
        Directory.CreateDirectory(root);

        var index = new IndexStore(Path.Combine(root, "concurrent-index.sqlite"));
        var files = Enumerable.Range(0, 4)
            .Select(i => Path.Combine(root, $"doc-{i}.txt"))
            .ToArray();
        foreach (string file in files)
        {
            await File.WriteAllTextAsync(file, "concurrent body " + Path.GetFileNameWithoutExtension(file));
        }
        index.ConfigureAccess([root]);
        await index.UpdatePathsAsync(files, [root]);
        var revisions = files.Select(p => index.CaptureExtractionRevision(p, 0, false)!).ToArray();

        // 1. Governor-derived concurrency adapts to resource budget and pressure.
        var generousGovernor = new ResourceGovernor(
            policyProvider: () => new(3, 8, 32 * 1024 * 1024, 8 * 1024 * 1024, 0, "test-generous"),
            budgetProvider: () => new(3, 256 * 1024 * 1024, long.MaxValue, 32 * 1024 * 1024, 8 * 1024 * 1024));
        var pressureGovernor = new ResourceGovernor(
            policyProvider: () => new(1, 1, 4 * 1024 * 1024, 1024 * 1024, 150, "test-pressure"),
            budgetProvider: () => new(1, 64 * 1024 * 1024, long.MaxValue, 4 * 1024 * 1024, 1024 * 1024));
        var customSupervisor = new BackendOrchestrator(capacity: 32, governor: generousGovernor);

        await using (var generous = new ExtractionCoordinator(index, supervisor: customSupervisor, governor: generousGovernor))
        await using (var pressured = new ExtractionCoordinator(index, governor: pressureGovernor))
        {
            check(generous.MaxConcurrency == 3 && pressured.MaxConcurrency == 1,
                "ExtractionCoordinator derives bounded concurrency from ResourceGovernor budget and pressure");
        }

        // 2. Bounded parallel workers process queued items concurrently without exceeding MaxConcurrency.
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int readCalls = 0;
        var gatedReader = new ContentReaderSnapshot((path, token) =>
        {
            if (Interlocked.Increment(ref readCalls) == 1)
            {
                firstEntered.TrySetResult();
                releaseFirst.Task.GetAwaiter().GetResult();
            }
            return ContentReader.ReadDetailed(path, token);
        }, ContentReader.CurrentVersion);

        await using (var bounded = new ExtractionCoordinator(index, gatedReader, customSupervisor, generousGovernor, capacity: 8, maxConcurrency: 2))
        {
            var tasks = revisions.Select(r => bounded.ExtractAsync(r)).ToArray();
            await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));

            int observedActive = 0;
            for (int i = 0; i < 200; i++)
            {
                observedActive = Math.Max(observedActive, bounded.Snapshot.Active);
                if (bounded.Snapshot.Active == 2 && bounded.Snapshot.Waiting == 2)
                {
                    break;
                }
                await Task.Delay(10);
            }
            var mid = bounded.Snapshot;
            check(mid.Active == 2 && mid.Waiting == 2 && observedActive <= 2,
                "bounded concurrent ExtractionCoordinator runs up to maxConcurrency workers in parallel while keeping excess requests queued");

            releaseFirst.TrySetResult();
            var results = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));
            check(results.All(r => r.State == ExtractionCommitState.Published)
                && bounded.Snapshot is { Active: 0, Waiting: 0, Completed: 4 }
                && files.All(p => index.DocumentBody(p).Contains("concurrent body")),
                "all concurrently extracted revisions commit cleanly with zero lost updates");
        }

        // 3. DisposeAsync under concurrent load cancels queued work and drains all active workers cleanly.
        string disposeRoot = Path.Combine(parent, "concurrent-dispose");
        Directory.CreateDirectory(disposeRoot);
        var disposeFiles = Enumerable.Range(0, 5)
            .Select(i => Path.Combine(disposeRoot, $"dispose-{i}.txt"))
            .ToArray();
        foreach (string file in disposeFiles)
        {
            await File.WriteAllTextAsync(file, "dispose fixture " + Path.GetFileNameWithoutExtension(file));
        }
        var disposeIndex = new IndexStore(Path.Combine(disposeRoot, "dispose-index.sqlite"));
        disposeIndex.ConfigureAccess([disposeRoot]);
        await disposeIndex.UpdatePathsAsync(disposeFiles, [disposeRoot]);
        var disposeRevs = disposeFiles.Select(p => disposeIndex.CaptureExtractionRevision(p, 0, false)!).ToArray();

        var disposeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposeRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockingReader = new ContentReaderSnapshot((path, token) =>
        {
            disposeEntered.TrySetResult();
            disposeRelease.Task.GetAwaiter().GetResult();
            return ContentReader.ReadDetailed(path, token);
        }, ContentReader.CurrentVersion);

        var closingCoordinator = new ExtractionCoordinator(disposeIndex, blockingReader, customSupervisor, generousGovernor, capacity: 8, maxConcurrency: 3);
        var inFlight = disposeRevs.Select(r => closingCoordinator.ExtractAsync(r)).ToArray();
        await disposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var disposeTask = closingCoordinator.DisposeAsync().AsTask();
        bool rejectedOnClosing = false;
        try
        {
            await closingCoordinator.ExtractAsync(disposeRevs[0]);
        }
        catch (ObjectDisposedException)
        {
            rejectedOnClosing = true;
        }
        check(rejectedOnClosing && !disposeTask.IsCompleted,
            "closing concurrent ExtractionCoordinator rejects new submissions and waits for active workers");

        disposeRelease.TrySetResult();
        await disposeTask.WaitAsync(TimeSpan.FromSeconds(10));
        int settledCancelled = 0;
        int settledOther = 0;
        foreach (var task in inFlight)
        {
            try
            {
                await task.WaitAsync(TimeSpan.FromSeconds(10));
                settledOther++;
            }
            catch (OperationCanceledException)
            {
                settledCancelled++;
            }
        }
        var endSnap = closingCoordinator.Snapshot;
        check(settledCancelled >= 1 && settledCancelled + settledOther == disposeFiles.Length
            && endSnap is { Active: 0, Waiting: 0, Closing: true }
            && closingCoordinator.Persistence.BufferedBytes == 0,
            "DisposeAsync drains all concurrent workers, settles queued tasks deterministically and leaves zero buffered bytes");

        await closingCoordinator.DisposeAsync();
        customSupervisor.Dispose();
        await CrossDomainDispatcher.ForGraph(new DurableWorkGraph(index.WorkGraphPath)).DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await CrossDomainDispatcher.ForGraph(new DurableWorkGraph(disposeIndex.WorkGraphPath)).DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
    }
}
