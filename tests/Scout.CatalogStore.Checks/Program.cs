// Catalogue store checks and the reproducible metadata benchmark.
//   dotnet run --project tests/Scout.CatalogStore.Checks -c Release -- --bench 30000 [output.json]
int benchIndex = Array.IndexOf(args, "--bench");
if (benchIndex >= 0)
{
    int files = args.Length > benchIndex + 1 && int.TryParse(args[benchIndex + 1], out var parsed) ? parsed : 30000;
    string? output = args.Length > benchIndex + 2 ? args[benchIndex + 2] : null;
    await CatalogBenchmark.RunAsync(files, output);
    return;
}
Console.WriteLine("No checks yet.");
