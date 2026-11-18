using Scout;

var cache = new AsyncIconCache<string>(2);
int loads = 0;

void Check(bool ok, string message)
{
    if (!ok)
    {
        throw new Exception(message);
    }
    Console.WriteLine("PASS " + message);
}

async Task<string?> Load()
{
    Interlocked.Increment(ref loads);
    await Task.Yield();
    return "icon";
}

await cache.GetAsync("one", Load);
await cache.GetAsync("two", Load);
cache.Invalidate("ONE");
await cache.GetAsync("two", Load);
await cache.GetAsync("one", Load);
Check(loads == 3 && cache.Count == 2, "changing one application preserves unrelated cached icons");

var started = new TaskCompletionSource();
var finish = new TaskCompletionSource<string?>();
var old = cache.GetAsync("race", () =>
{
    started.SetResult();
    return finish.Task;
});
await started.Task;
cache.Invalidate("race");
await cache.GetAsync("race", Load);
finish.SetResult(null);
await old;
await cache.GetAsync("race", Load);
Check(loads == 4, "a stale failed load cannot evict a replacement icon after invalidation");

await cache.GetAsync("missing", () => Task.FromResult<string?>(null));
await cache.GetAsync("missing", Load);
Check(loads == 5 && cache.Count <= 2, "missing icons retry while retained entries remain bounded");

AppDiscoveryChecks.Run(Check);
