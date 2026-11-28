// Catalogue store checks and the reproducible metadata benchmark.
//   dotnet run --project tests/Scout.CatalogStore.Checks -c Release
//   dotnet run --project tests/Scout.CatalogStore.Checks -c Release -- --bench 30000 [output.json]
// Every check uses a new temporary folder; no user index is ever opened.
int benchIndex = Array.IndexOf(args, "--bench");
if (benchIndex >= 0)
{
    int files = args.Length > benchIndex + 1 && int.TryParse(args[benchIndex + 1], out var parsed) ? parsed : 30000;
    string? output = args.Length > benchIndex + 2 ? args[benchIndex + 2] : null;
    await CatalogBenchmark.RunAsync(files, output);
    return;
}

int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL " + name);
    checks++;
    Console.WriteLine("PASS " + name);
}

// A database written by another build (copied into a fresh fixture) must be
// recognised as current: reopening it writes nothing.
int reopenIndex = Array.IndexOf(args, "--reopen");
if (reopenIndex >= 0)
{
    using var fixture = new Fixture();
    File.Copy(args[reopenIndex + 1], fixture.Database);
    SchemaChecks.ReopenWritesNothing(fixture, Check, "supplied database");
    return;
}

if (args.Contains("--lock")) { await CatalogLockChecks.RunAsync(Check); return; }
if (args.Contains("--missing")) { await MissingTreeChecks.RunAsync(Check); return; }
await BatchChecks.RunAsync(Check);
await PruneChecks.RunAsync(Check);
await SchemaChecks.RunAsync(Check);
await RangeChecks.RunAsync(Check);
await CompactionChecks.RunAsync(Check);
await CatalogLockChecks.RunAsync(Check);
await MissingTreeChecks.RunAsync(Check);
await CatalogNameChecks.RunAsync(Check);
Console.WriteLine($"{checks} catalog store checks passed.");
