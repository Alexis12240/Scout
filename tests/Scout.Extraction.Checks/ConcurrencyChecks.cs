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
        var batteryWithStaleBudgetGovernor = new ResourceGovernor(
            policyProvider: () => new(1, 1, 8 * 1024 * 1024, 2 * 1024 * 1024, 40, "test-battery"),
            budgetProvider: () => new(3, 128 * 1024 * 1024, long.MaxValue, 8 * 1024 * 1024, 2 * 1024 * 1024));
        var acSingleBudgetGovernor = new ResourceGovernor(
            policyProvider: () => new(1, 1, 32 * 1024 * 1024, 8 * 1024 * 1024, 0, "test-ac-single"),
            budgetProvider: () => new(1, 128 * 1024 * 1024, long.MaxValue, 32 * 1024 * 1024, 8 * 1024 * 1024));
        var acHighBudgetGovernor = new ResourceGovernor(
            policyProvider: () => new(8, 8, 32 * 1024 * 1024, 8 * 1024 * 1024, 0, "test-ac-high"),
            budgetProvider: () => new(8, 256 * 1024 * 1024, long.MaxValue, 32 * 1024 * 1024, 8 * 1024 * 1024));
        var customSupervisor = new BackendOrchestrator(capacity: 32, governor: generousGovernor);

        await using (var generous = new ExtractionCoordinator(index, supervisor: customSupervisor, governor: generousGovernor))
        await using (var pressured = new ExtractionCoordinator(index, governor: pressureGovernor))
        await using (var battery = new ExtractionCoordinator(index, governor: batteryWithStaleBudgetGovernor))
        await using (var acSingle = new ExtractionCoordinator(index, governor: acSingleBudgetGovernor))
        await using (var acHigh = new ExtractionCoordinator(index, governor: acHighBudgetGovernor))
        {
            check(generous.MaxConcurrency == 3 && pressured.MaxConcurrency == 1
                && battery.MaxConcurrency == 1 && acSingle.MaxConcurrency == 1 && acHigh.MaxConcurrency == 4,
                "ExtractionCoordinator derives bounded concurrency strictly from ResourceGovernor policy and budget");
        }

        // 1b. A sampled (production) governor allocates its idle ceiling up front, whatever the
        // user was doing at construction; the current policy then gates the extra workers.
        var sampled = new ResourceGovernor();
        await using (var production = new ExtractionCoordinator(index, governor: sampled))
        {
            check(ResourceGovernor.IdleParallelism is >= 2 and <= 4 && sampled.MaxBackgroundParallelism == ResourceGovernor.IdleParallelism
                && production.MaxConcurrency == ResourceGovernor.IdleParallelism,
                "sampled governor allocates idle readers at startup so a busy first sample does not cap the session");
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

        // 4. Dynamic policy change pauses secondary workers while DelayMilliseconds > 0 and drains cleanly on DisposeAsync.
        string dynamicRoot = Path.Combine(parent, "dynamic-policy");
        Directory.CreateDirectory(dynamicRoot);
        var dynamicFiles = Enumerable.Range(0, 3)
            .Select(i => Path.Combine(dynamicRoot, $"dyn-{i}.txt"))
            .ToArray();
        foreach (string file in dynamicFiles)
        {
            await File.WriteAllTextAsync(file, "dynamic body " + Path.GetFileNameWithoutExtension(file));
        }
        var dynamicIndex = new IndexStore(Path.Combine(dynamicRoot, "dynamic-index.sqlite"));
        dynamicIndex.ConfigureAccess([dynamicRoot]);
        await dynamicIndex.UpdatePathsAsync(dynamicFiles, [dynamicRoot]);
        var dynamicRevs = dynamicFiles.Select(p => dynamicIndex.CaptureExtractionRevision(p, 0, false)!).ToArray();

        int dynamicDelayMs = 0;
        var dynamicGovernor = new ResourceGovernor(
            policyProvider: () =>
            {
                int delay = Volatile.Read(ref dynamicDelayMs);
                return delay > 0
                    ? new(1, 1, 8 * 1024 * 1024, 2 * 1024 * 1024, delay, "dynamic-battery")
                    : new(2, 8, 32 * 1024 * 1024, 8 * 1024 * 1024, 0, "dynamic-ac-idle");
            },
            budgetProvider: () => new(Volatile.Read(ref dynamicDelayMs) > 0 ? 1 : 2,
                128 * 1024 * 1024, long.MaxValue, 32 * 1024 * 1024, 8 * 1024 * 1024));
        using var dynamicSupervisor = new BackendOrchestrator(capacity: 32, governor: dynamicGovernor);

        int dynamicReads = 0;
        var dynFirstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dynReleaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dynReader = new ContentReaderSnapshot((path, token) =>
        {
            if (Interlocked.Increment(ref dynamicReads) == 1)
            {
                dynFirstEntered.TrySetResult();
                dynReleaseFirst.Task.GetAwaiter().GetResult();
            }
            return ContentReader.ReadDetailed(path, token);
        }, ContentReader.CurrentVersion);

        await using (var dynamicCoordinator = new ExtractionCoordinator(dynamicIndex, dynReader, dynamicSupervisor, dynamicGovernor, capacity: 8))
        {
            try
            {
                check(dynamicCoordinator.MaxConcurrency == 2,
                    "dynamic policy coordinator starts with AC idle worker count");

                Volatile.Write(ref dynamicDelayMs, 40);
                var dynTasks = dynamicRevs.Select(r => dynamicCoordinator.ExtractAsync(r)).ToArray();
                await dynFirstEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await Task.Delay(120);
                check(Volatile.Read(ref dynamicReads) == 1 && dynamicCoordinator.Snapshot is { Active: 1, Waiting: 2 },
                    "secondary worker yields cleanly without claiming work while governor DelayMilliseconds > 0");

                Volatile.Write(ref dynamicDelayMs, 0);
                for (int i = 0; i < 200 && dynamicCoordinator.Snapshot.Active < 2; i++)
                {
                    await Task.Delay(10);
                }
                check(dynamicCoordinator.Snapshot is { Active: 2, Waiting: 1 },
                    "secondary worker resumes claiming work once governor returns to DelayMilliseconds == 0");

                dynReleaseFirst.TrySetResult();
                var dynResults = await Task.WhenAll(dynTasks).WaitAsync(TimeSpan.FromSeconds(10));
                check(dynResults.All(r => r.State == ExtractionCommitState.Published)
                    && dynamicCoordinator.Snapshot is { Active: 0, Waiting: 0, Completed: 3 },
                    "all revisions finish cleanly after dynamic policy transitions");
            }
            finally
            {
                dynReleaseFirst.TrySetResult();
            }
        }

        // Verify DisposeAsync cancels secondary worker WaitAsync immediately without waiting for a long policy delay.
        string dynDisposeRoot = Path.Combine(parent, "dynamic-dispose");
        Directory.CreateDirectory(dynDisposeRoot);
        var dynDisposeFiles = Enumerable.Range(0, 3)
            .Select(i => Path.Combine(dynDisposeRoot, $"dyndisp-{i}.txt"))
            .ToArray();
        foreach (string file in dynDisposeFiles)
        {
            await File.WriteAllTextAsync(file, "dynamic dispose " + Path.GetFileNameWithoutExtension(file));
        }
        var dynDisposeIndex = new IndexStore(Path.Combine(dynDisposeRoot, "dynamic-dispose.sqlite"));
        dynDisposeIndex.ConfigureAccess([dynDisposeRoot]);
        await dynDisposeIndex.UpdatePathsAsync(dynDisposeFiles, [dynDisposeRoot]);
        var dynDisposeRevs = dynDisposeFiles.Select(p => dynDisposeIndex.CaptureExtractionRevision(p, 0, false)!).ToArray();

        Volatile.Write(ref dynamicDelayMs, 0);
        var disposeGateEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposeGateRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dynBlockingReader = new ContentReaderSnapshot((path, token) =>
        {
            disposeGateEntered.TrySetResult();
            disposeGateRelease.Task.GetAwaiter().GetResult();
            return ContentReader.ReadDetailed(path, token);
        }, ContentReader.CurrentVersion);

        var throttledDispose = new ExtractionCoordinator(dynDisposeIndex, dynBlockingReader, dynamicSupervisor, dynamicGovernor, capacity: 8);
        Volatile.Write(ref dynamicDelayMs, 2000);
        var throttledTasks = dynDisposeRevs.Select(r => throttledDispose.ExtractAsync(r)).ToArray();
        await disposeGateEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(50);

        var throttledDisposeTask = throttledDispose.DisposeAsync().AsTask();
        disposeGateRelease.TrySetResult();
        await throttledDisposeTask.WaitAsync(TimeSpan.FromSeconds(1));
        foreach (var task in throttledTasks)
        {
            try
            {
                await task.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (OperationCanceledException)
            {
            }
        }
        check(throttledDispose.Snapshot is { Active: 0, Waiting: 0, Closing: true },
            "DisposeAsync drains immediately even when a secondary worker is waiting on a long governor delay");

        await CrossDomainDispatcher.ForGraph(new DurableWorkGraph(index.WorkGraphPath)).DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await CrossDomainDispatcher.ForGraph(new DurableWorkGraph(disposeIndex.WorkGraphPath)).DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await CrossDomainDispatcher.ForGraph(new DurableWorkGraph(dynamicIndex.WorkGraphPath)).DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await CrossDomainDispatcher.ForGraph(new DurableWorkGraph(dynDisposeIndex.WorkGraphPath)).DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
    }
}
