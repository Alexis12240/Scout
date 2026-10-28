using System.Text.Json;
using Scout;

static class InstalledRuntimeChecks
{
    internal static void Run(string root, Action<bool, string> check)
    {
        string app = Path.Combine(root, "installed"), bundle = Path.Combine(app, "runtime");
        string native = Path.Combine(bundle, "llama-b11671-vulkan"); Directory.CreateDirectory(native);
        string server = Path.Combine(native, "llama-server.exe"), model = Path.Combine(bundle, "model.gguf");
        foreach (var path in new[] { server, model, Path.Combine(native, "llama.dll"), Path.Combine(bundle, LlamaPinnedRuntime.ArchiveName) })
            File.WriteAllText(path, "Discovery fixture; never executed or loaded.");
        File.WriteAllText(Path.Combine(bundle, "scout-runtime.json"), JsonSerializer.Serialize(new
        { SchemaVersion = 1, RuntimePath = "llama-b11671-vulkan/llama-server.exe", ModelPath = "model.gguf" }));
        var empty = new SemanticEngineOptions("LlamaCpp", "Auto", "CPU", "", "", "Equilibrado");
        var discovered = NativeSemanticEngineAdapter.ResolveRuntimePaths(empty, app);
        check(discovered == (server, model), "runtime discovery uses the installation-owned bundle");
        string chosen = Path.Combine(root, "chosen.gguf");
        check(NativeSemanticEngineAdapter.ResolveRuntimePaths(empty with { NativeModelPath = chosen }, app) == (server, chosen),
            "installed discovery only supplies the missing path and preserves the selected model");
        File.WriteAllText(Path.Combine(bundle, "scout-runtime.json"), "invalid");
        check(NativeSemanticEngineAdapter.ResolveRuntimePaths(empty with { NativeRuntimePath = server, NativeModelPath = chosen }, app) == (server, chosen),
            "fully configured profiles do not read another runtime manifest");
        bool refused = false;
        try { NativeSemanticEngineAdapter.ResolveRuntimePaths(empty, app); } catch (InvalidDataException) { refused = true; }
        check(refused, "malformed installed bundle fails explicitly instead of searching another cache");
    }
}
