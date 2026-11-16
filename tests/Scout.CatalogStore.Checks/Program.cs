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

await BatchChecks.RunAsync(Check);
await PruneChecks.RunAsync(Check);
Console.WriteLine($"{checks} catalog store checks passed.");
