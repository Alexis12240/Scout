using System.Reflection;
using Scout.Core;

/// <summary>ConfigureAccess replaces roots and exclusions together: a concurrent access
/// check sees the previous pair or the new pair, never new roots with old exclusions.</summary>
static class AccessPublicationChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        string temporary = Path.Combine(Path.GetTempPath(), "Scout-access-publication-" + Guid.NewGuid().ToString("N"));
        string first = Path.Combine(temporary, "first"), second = Path.Combine(temporary, "second"), secret = Path.Combine(second, "secret");
        Directory.CreateDirectory(first); Directory.CreateDirectory(secret);
        string probe = Path.Combine(secret, "private.txt"); File.WriteAllText(probe, "x");
        try
        {
            var store = new IndexStore(Path.Combine(temporary, "index.sqlite"));
            var canAccess = typeof(IndexStore).GetMethod("CanAccessPath", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string), typeof(string)])!;
            bool Allowed() => (bool)canAccess.Invoke(store, [probe, second])!;
            // Neither configuration admits the probe: the first lacks its root, the second excludes it.
            store.ConfigureAccess([first], []);
            bool deniedA = !Allowed();
            store.ConfigureAccess([second], [secret]);
            bool deniedB = !Allowed();
            check(deniedA && deniedB, "access publication fixture: the probe is denied by each configuration on its own");

            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var writer = Task.Run(() =>
            {
                for (int i = 0; !stop.IsCancellationRequested; i++)
                {
                    if (i % 2 == 0) store.ConfigureAccess([first], []);
                    else store.ConfigureAccess([second], [secret]);
                }
            });
            int admitted = 0, checks = 0;
            var readers = Enumerable.Range(0, Math.Max(2, Environment.ProcessorCount / 2)).Select(_ => Task.Run(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    if (Allowed()) Interlocked.Increment(ref admitted);
                    Interlocked.Increment(ref checks);
                }
            })).ToArray();
            await Task.WhenAll(readers.Append(writer));
            check(admitted == 0 && checks > 0, $"concurrent reconfiguration never admits a path through a mixed roots/exclusions pair ({checks} checks)");
        }
        finally
        {
            try { Directory.Delete(temporary, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
