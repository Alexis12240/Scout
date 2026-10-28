using System.Security.Cryptography;
using System.Text.Json;
using Scout;
using Scout.Core;

int checks = 0;
void Check(bool pass, string message) { if (!pass) throw new Exception(message); checks++; Console.WriteLine("PASS " + message); }
void Reject(Action run, string message)
{
    bool rejected = false;
    try { run(); } catch (InvalidDataException) { rejected = true; }
    Check(rejected, message);
}
string root = Path.Combine(Path.GetTempPath(), "ScoutDistribution-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    string bundle = Path.Combine(root, "installed", "runtime"); Directory.CreateDirectory(bundle);
    string Write(string relative, string text = "Synthetic fixture; never executed.")
    {
        string path = Path.Combine(bundle, relative.Replace('/', Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text); return path;
    }
    MediaArtifact Artifact(string relative)
    {
        string file = Write(relative);
        return new() { Path = relative.Replace(Path.DirectorySeparatorChar, '/'),
            Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))), Build = "fixture", License = "fixture" };
    }
    string model = Write("model.gguf");
    string server = Write("llama-b11671-vulkan/llama-server.exe");
    Write("llama-b11671-vulkan/llama.dll"); Write("llama-b11671-bin-win-vulkan-x64.zip");
    var entry = new { SchemaVersion = 1, RuntimePath = "llama-b11671-vulkan/llama-server.exe", ModelPath = "model.gguf" };
    string manifest = Write("scout-runtime.json", JsonSerializer.Serialize(entry));
    Check(RuntimeAssetPaths.TryFindInstalled(Path.GetDirectoryName(bundle)!, out var runtime, out var weights)
        && runtime == server && weights == model, "owned runtime discovered without .evaluation or current-directory lookup");
    Check(!RuntimeAssetPaths.TryFindInstalled(root, out _, out _), "absent bundle leaves legacy/configured discovery available");
    foreach (string path in new[] { "../escape.exe", "/absolute.exe", "C:\\absolute.exe", "\\\\server\\share", "dir/../file", "dir//file", "file:stream", "./file", "" })
        Reject(() => RuntimeAssetPaths.Resolve(manifest, path, relativeOnly: true), "reject nonportable bundle path: " + path);
    Check(RuntimeAssetPaths.Resolve(manifest, "llama-b11671-vulkan\\llama-server.exe", relativeOnly: true) == server,
        "Windows relative separators resolve identically on the portable checker");
    Check(RuntimeAssetPaths.Resolve(manifest, model) == model, "legacy explicit absolute artifact paths are preserved");
    Write("scout-runtime.json", JsonSerializer.Serialize(entry with { SchemaVersion = 2 }));
    Reject(() => RuntimeAssetPaths.TryFindInstalled(Path.GetDirectoryName(bundle)!, out _, out _), "unsupported owned bundle cannot silently select development cache");
    Write("scout-runtime.json", JsonSerializer.Serialize(entry));
    File.Delete(server);
    Reject(() => RuntimeAssetPaths.TryFindInstalled(Path.GetDirectoryName(bundle)!, out _, out _), "incomplete owned bundle reports an actionable failure"); Write("llama-b11671-vulkan/llama-server.exe");

    var ffmpeg = Artifact("ffmpeg/ffmpeg.exe"); var ffprobe = Artifact("ffmpeg/ffprobe.exe");
    var rasterizer = Artifact("pdf/bin/pdftoppm.exe"); var info = Artifact("pdf/bin/pdfinfo.exe");
    var tools = new NativeMediaTools(ffmpeg, ffprobe, new(rasterizer, info, new() { ["poppler.dll"] = new string('a', 64) }));
    Write("media-tools.json", JsonSerializer.Serialize(tools));
    var loaded = NativeMediaTools.Load(model)!;
    Check(await loaded.Ffmpeg.VerifyAsync(default) && loaded.Pdf!.Rasterizer.Path == Path.Combine(bundle, "pdf", "bin", "pdftoppm.exe"),
        "media and PDF paths resolve before existing artifact verification");
    File.AppendAllText(loaded.Ffmpeg.Path, "tampered");
    Check(!await loaded.Ffmpeg.VerifyAsync(default), "relocatable manifests do not bypass SHA-256 verification");
    Write("ffmpeg/ffmpeg.exe");
    var whisper = Artifact("speech/whisper-cli.exe"); var speechModel = Artifact("speech/ggml-base.bin");
    Write("speech-tools.json", JsonSerializer.Serialize(new SpeechTools(whisper, speechModel, new() { ["whisper.dll"] = new string('b', 64) })));
    var original = new MediaOptions { AsrEnabled = true };
    var resolved = SpeechTools.Resolve(original, model, loaded.Ffmpeg);
    Check(resolved.Whisper.IsConfigured && resolved.Whisper.Path == Path.Combine(bundle, "speech", "whisper-cli.exe")
        && resolved.AllowExternalProcesses && !original.Whisper.IsConfigured && !original.AllowExternalProcesses,
        "ASR resolves a copy without changing stored user preferences");
    Check(!SpeechTools.Resolve(new MediaOptions(), model, loaded.Ffmpeg).Whisper.IsConfigured, "discovery does not enable disabled transcription");
    var configured = new MediaOptions { AsrEnabled = true, Whisper = resolved.Whisper, WhisperModel = resolved.WhisperModel };
    Check(SpeechTools.Resolve(configured, model, loaded.Ffmpeg).Whisper.Path == resolved.Whisper.Path, "explicit configured ASR artifacts retain precedence");

    string moved = Path.Combine(root, "moved", "runtime"); Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
    Directory.Move(bundle, moved);
    var relocated = NativeMediaTools.Load(Path.Combine(moved, "model.gguf"))!;
    Check(await relocated.Ffmpeg.VerifyAsync(default) && relocated.Ffmpeg.Sha256 == loaded.Ffmpeg.Sha256
        && relocated.Ffmpeg.Path.StartsWith(moved + Path.DirectorySeparatorChar, StringComparison.Ordinal),
        "moving the whole installation preserves bytes and hash spelling while resolving its new location");
    Check(RuntimeAssetPaths.TryFindInstalled(Path.GetDirectoryName(moved)!, out runtime, out weights)
        && runtime.StartsWith(moved + Path.DirectorySeparatorChar, StringComparison.Ordinal) && File.Exists(weights),
        "native bundle remains discoverable after relocation");
    bundle = moved; model = Path.Combine(bundle, "model.gguf"); manifest = Path.Combine(bundle, "scout-runtime.json");
    foreach (var invalid in new Dictionary<string, string>[] {
        new() { ["../outside.dll"] = new string('a', 64) }, new() { ["C:\\outside.dll"] = new string('a', 64) },
        new() { ["ok.dll"] = "unverified" }, new() { ["A.dll"] = new string('a', 64), ["a.dll"] = new string('b', 64) } })
        Reject(() => RuntimeAssetPaths.ValidateDependencies(invalid), "reject unsafe, unverified or case-ambiguous dependency inventory");
    Write("media-tools.json", "{}"); Reject(() => NativeMediaTools.Load(model), "missing media fields produce a concrete manifest error");
    Write("media-tools.json", new string(' ', RuntimeAssetPaths.MaximumManifestBytes + 1));
    Reject(() => NativeMediaTools.Load(model), "manifest read is bounded independently of file metadata");
    Write("media-tools.json", "{"); Reject(() => NativeMediaTools.Load(model), "invalid JSON is reported as invalid dependency data");
    if (!OperatingSystem.IsWindows())
    {
        string outside = Path.Combine(root, "outside"); Directory.CreateDirectory(outside); File.WriteAllText(Path.Combine(outside, "fake.exe"), "fixture");
        Directory.CreateSymbolicLink(Path.Combine(bundle, "linked"), outside);
        Reject(() => RuntimeAssetPaths.Resolve(manifest, "linked/fake.exe"), "relative artifact cannot escape through a directory link");
        Directory.Delete(Path.Combine(bundle, "linked"));
        string alias = Path.Combine(root, "alias"); Directory.CreateSymbolicLink(alias, bundle);
        Reject(() => RuntimeAssetPaths.Resolve(Path.Combine(alias, "manifest.json"), "model.gguf"), "bundle root cannot escape through a directory link");
        Directory.Delete(alias);
    }
    Console.WriteLine($"{checks}/{checks} distribution checks passed; no executable or model was run.");
}
finally { Directory.Delete(root, true); }
