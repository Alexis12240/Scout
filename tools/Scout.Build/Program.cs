using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace Scout.Build;

internal static class Program
{
    static readonly string[] RequiredRuntimeAssets =
        ["llama", "model", "projector", "ffmpeg", "ffprobe", "poppler", "whisper", "speech_model", "speech_vad"];

    static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
            {
                PrintUsage();
                return 2;
            }

            string repoRoot = FindRepoRoot();
            string command = args[0].ToLowerInvariant();
            string[] rest = args[1..];
            return command switch
            {
                "native" => RunNative(repoRoot, rest),
                "keybridge" => RunKeyBridge(repoRoot, rest),
                "setup" => RunSetup(repoRoot, rest),
                "sync-translations" => TranslationSync.Run(repoRoot, rest),
                "-h" or "--help" or "help" => PrintUsage(),
                _ => throw new ArgumentException($"Subcomando desconocido: {args[0]}")
            };
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException or InvalidOperationException or JsonException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    static int PrintUsage()
    {
        Console.WriteLine("""
            Uso:
              Scout.Build native [--cargo <ruta>]
              Scout.Build keybridge --out <dir> [--rustc <ruta>] [--revision <sha>] [--version <ver>] [--artifacts <dir>]
              Scout.Build setup [--out <dir>] [--version <ver>] [--framework-dependent] [--native-library <dll>] [--runtime-bundle <dir>] [--licenses <dir>]
              Scout.Build sync-translations [--export-from-cs] [--check]
            """);
        return 0;
    }

    static string FindRepoRoot()
    {
        string? dir = Directory.GetCurrentDirectory();
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir, "Scout.slnx")))
            {
                return dir;
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new InvalidOperationException("Ejecuta Scout.Build desde la raíz o una subcarpeta del repositorio Scout.");
    }

    static Dictionary<string, string?> ParseFlags(string[] args, HashSet<string> valueFlags, HashSet<string> switchFlags)
    {
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            string flag = args[i];
            if (switchFlags.Contains(flag))
            {
                result[flag] = "true";
                continue;
            }
            if (valueFlags.Contains(flag))
            {
                if (i + 1 >= args.Length)
                {
                    throw new ArgumentException($"Falta el valor para {flag}.");
                }
                result[flag] = args[++i];
                continue;
            }
            throw new ArgumentException($"Opción desconocida: {flag}");
        }
        return result;
    }

    static int RunNative(string repoRoot, string[] args)
    {
        var opts = ParseFlags(args, ["--cargo"], []);
        string cargo = opts.TryGetValue("--cargo", out string? explicitCargo) && !string.IsNullOrWhiteSpace(explicitCargo)
            ? RequireExistingFile(explicitCargo, $"No se encontró Cargo en: {explicitCargo}")
            : ResolveRustTool("cargo.exe") ?? throw new InvalidOperationException("Rust/Cargo no disponible. Instale el toolchain MSVC o indique --cargo.");

        string rustc = Path.Combine(Path.GetDirectoryName(cargo)!, "rustc.exe");
        if (!File.Exists(rustc))
        {
            rustc = Environment.GetEnvironmentVariable("RUSTC") is { Length: > 0 } envRustc && File.Exists(envRustc)
                ? envRustc
                : ResolveRustTool("rustc.exe") ?? throw new InvalidOperationException("No se encontró rustc.exe en el toolchain.");
        }

        string sysroot = CaptureStdout(rustc, "--print sysroot").Trim();
        string linker = Path.Combine(sysroot, "lib", "rustlib", "x86_64-pc-windows-msvc", "bin", "rust-lld.exe");
        if (!File.Exists(linker))
        {
            throw new InvalidOperationException($"Falta rust-lld del toolchain x64 MSVC en: {linker}");
        }

        string manifest = Path.Combine(repoRoot, "native", "scout_identity", "Cargo.toml");
        string targetDir = Path.Combine(repoRoot, "native", "scout_identity", "target");
        var env = new Dictionary<string, string> { ["RUSTC"] = rustc };
        RunProcess(cargo, [
            "rustc", "--manifest-path", manifest, "--target-dir", targetDir,
            "--release", "--offline", "--locked", "--",
            "-C", $"linker={linker}", "-C", "link-arg=/NOENTRY", "-C", "link-arg=/NODEFAULTLIB"
        ], repoRoot, env);
        return 0;
    }

    static int RunKeyBridge(string repoRoot, string[] args)
    {
        var opts = ParseFlags(args, ["--out", "--rustc", "--revision", "--version", "--artifacts"], []);
        if (!opts.TryGetValue("--out", out string? outArg) || string.IsNullOrWhiteSpace(outArg))
        {
            throw new ArgumentException("Falta --out <directorio> para keybridge.");
        }

        string version = opts.TryGetValue("--version", out string? v) && !string.IsNullOrWhiteSpace(v)
            ? v
            : ReadProductVersion(repoRoot)
                ?? ReadCsprojVersion(Path.Combine(repoRoot, "src", "Scout.KeyBridge", "Scout.KeyBridge.csproj"))
                ?? throw new InvalidOperationException("No se encontró ScoutProductVersion ni Version.");
        string rustc = opts.TryGetValue("--rustc", out string? explicitRustc) && !string.IsNullOrWhiteSpace(explicitRustc)
            ? RequireExistingFile(explicitRustc, $"No se encontró rustc en: {explicitRustc}")
            : ResolveRustTool("rustc.exe") ?? throw new InvalidOperationException("Rust/rustc no disponible. Instale el toolchain MSVC o indique --rustc.");

        string outDir = Path.GetFullPath(outArg);
        if (Directory.Exists(outDir) && Directory.EnumerateFileSystemEntries(outDir).Any())
        {
            throw new IOException($"Usa una carpeta nueva y vacía para KeyBridge: {outDir}");
        }

        string artifacts = opts.TryGetValue("--artifacts", out string? art) && !string.IsNullOrWhiteSpace(art)
            ? Path.GetFullPath(art)
            : Path.Combine(repoRoot, ".evaluation", "keyboard-build-" + Guid.NewGuid().ToString("N"));
        string revision = opts.TryGetValue("--revision", out string? rev) && !string.IsNullOrWhiteSpace(rev)
            ? rev
            : CaptureStdout("git", "-C \"" + repoRoot + "\" rev-parse HEAD", repoRoot).Trim();

        Directory.CreateDirectory(outDir);
        RunProcess("dotnet", [
            "publish", Path.Combine(repoRoot, "src", "Scout.KeyBridge", "Scout.KeyBridge.csproj"),
            "--artifacts-path", artifacts, "-c", "Release", "-r", "win-x64",
            "--self-contained", "true", "-p:PublishReadyToRun=true", "-p:DebugType=None",
            $"-p:Version={version}", $"-p:SourceRevisionId={revision}", "-o", outDir
        ], repoRoot);

        string sysroot = CaptureStdout(rustc, "--print sysroot").Trim();
        string linker = Path.Combine(sysroot, "lib", "rustlib", "x86_64-pc-windows-msvc", "bin", "rust-lld.exe");
        if (!File.Exists(linker))
        {
            throw new InvalidOperationException("Falta rust-lld del toolchain x64 MSVC.");
        }

        var rustArgs = new List<string>
        {
            Path.Combine(repoRoot, "src", "Scout.KeyBridge", "launcher.rs"),
            "-C", "opt-level=z", "-C", "panic=abort",
            "-C", $"linker={linker}",
            "-C", "link-arg=/ENTRY:mainCRTStartup",
            "-C", "link-arg=/SUBSYSTEM:WINDOWS",
            "-C", "link-arg=/NODEFAULTLIB",
            "-C", "link-arg=/DEBUG:NONE"
        };

        string? rc = FindWindowsSdkRc();
        if (rc is not null)
        {
            Directory.CreateDirectory(artifacts);
            string res = Path.Combine(artifacts, "launcher.res");
            RunProcess(rc, ["/nologo", "/fo", res, "launcher.rc"], Path.Combine(repoRoot, "src", "Scout.KeyBridge"));
            rustArgs.Add("-C");
            rustArgs.Add($"link-arg={res}");
        }
        else
        {
            Console.Error.WriteLine("Aviso: rc.exe no disponible; el lanzador nativo se compila sin icono.");
        }

        rustArgs.Add("-o");
        rustArgs.Add(Path.Combine(outDir, "Scout.KeyBridge.Launch.exe"));
        RunProcess(rustc, rustArgs, repoRoot);

        var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(outDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(outDir, file);
            hashes[rel] = Sha256Hex(file);
        }
        File.WriteAllText(
            Path.Combine(outDir, "bridge-files.json"),
            JsonSerializer.Serialize(hashes, new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        Console.WriteLine($"Paquete del auxiliar: {hashes.Count} archivos; {outDir}");
        return 0;
    }

    static int RunSetup(string repoRoot, string[] args)
    {
        var opts = ParseFlags(
            args,
            ["--out", "--version", "--native-library", "--runtime-bundle", "--licenses"],
            ["--framework-dependent"]);

        string version = opts.TryGetValue("--version", out string? v) && !string.IsNullOrWhiteSpace(v)
            ? v
            : ReadCsprojVersion(Path.Combine(repoRoot, "src", "Scout.App", "Scout.App.csproj")) ?? "0.13.35-alpha.local";
        string outDir = opts.TryGetValue("--out", out string? o) && !string.IsNullOrWhiteSpace(o)
            ? Path.GetFullPath(o)
            : Path.Combine(repoRoot, "candidates", "setup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));

        if (Directory.Exists(outDir) && Directory.EnumerateFileSystemEntries(outDir).Any())
        {
            throw new IOException("Usa una carpeta de salida nueva y vacía; no se sobrescriben entregas anteriores.");
        }

        Directory.CreateDirectory(outDir);
        string artifacts = Path.Combine(outDir, "artifacts");
        string selfContained = opts.ContainsKey("--framework-dependent") ? "false" : "true";
        string payload = Path.Combine(outDir, "payload");
        string setup = Path.Combine(outDir, "setup");

        string nativeDll;
        if (opts.TryGetValue("--native-library", out string? explicitDll) && !string.IsNullOrWhiteSpace(explicitDll))
        {
            nativeDll = RequireExistingFile(explicitDll, $"Falta scout_identity.dll en: {explicitDll}");
        }
        else
        {
            RunNative(repoRoot, []);
            nativeDll = RequireExistingFile(
                Path.Combine(repoRoot, "native", "scout_identity", "target", "release", "scout_identity.dll"),
                "Falta scout_identity.dll de esta compilación.");
        }

        (string Project, string Target)[] entries =
        [
            (Path.Combine(repoRoot, "src", "Scout.App", "Scout.App.csproj"), payload),
            (Path.Combine(repoRoot, "src", "Scout.Ntfs.Service", "Scout.Ntfs.Service.csproj"), Path.Combine(payload, "ntfs-service")),
            (Path.Combine(repoRoot, "src", "Scout.Setup", "Scout.Setup.csproj"), setup)
        ];

        foreach (var entry in entries)
        {
            RunProcess("dotnet", [
                "publish", entry.Project, "--artifacts-path", artifacts,
                "-c", "Release", "-r", "win-x64", "--self-contained", selfContained,
                "-p:PublishReadyToRun=true",
                "-p:ScoutNativeEnabled=false", "-p:EnableWindowsTargeting=true",
                $"-p:Version={version}", "-p:DebugType=None", "-o", entry.Target
            ], repoRoot);
        }

        string revision = CaptureStdout("git", "-C \"" + repoRoot + "\" rev-parse HEAD", repoRoot).Trim();
        RunKeyBridge(repoRoot, [
            "--out", Path.Combine(payload, "keyboard"),
            "--version", version,
            "--revision", revision,
            "--artifacts", Path.Combine(outDir, "keyboard-artifacts")
        ]);

        File.Copy(nativeDll, Path.Combine(payload, "scout_identity.dll"), overwrite: true);
        File.Copy(nativeDll, Path.Combine(payload, "ntfs-service", "scout_identity.dll"), overwrite: true);

        string uninstall = Path.Combine(payload, "uninstall");
        CopyDirectory(setup, uninstall);

        if (opts.TryGetValue("--runtime-bundle", out string? runtimeArg) && !string.IsNullOrWhiteSpace(runtimeArg))
        {
            string runtime = Path.GetFullPath(runtimeArg);
            RunProcess("python", [Path.Combine(repoRoot, "tools", "Prepare-Core01Runtime.py"), "verify", runtime], repoRoot);
            VerifyRuntimeLock(repoRoot, runtime);
            CopyDirectory(runtime, Path.Combine(payload, "runtime"));
            File.Copy(Path.Combine(repoRoot, "semantic", "runtime-lock.json"), Path.Combine(payload, "runtime-lock.json"), overwrite: true);
        }

        if (opts.TryGetValue("--licenses", out string? licensesArg) && !string.IsNullOrWhiteSpace(licensesArg))
        {
            CopyDirectory(Path.GetFullPath(licensesArg), Path.Combine(payload, "licenses"));
        }

        string packageProj = Path.Combine(repoRoot, "tools", "Scout.Package", "Scout.Package.csproj");
        RunProcess("dotnet", ["run", "--project", packageProj, "--artifacts-path", artifacts, "-c", "Release", "--", "create", payload, version], repoRoot);
        RunProcess("dotnet", ["run", "--project", packageProj, "--artifacts-path", artifacts, "-c", "Release", "--", "verify", payload], repoRoot);

        File.WriteAllText(
            Path.Combine(outDir, "LEEME.txt"),
            """
            Scout — Windows x64
            Abre setup\Scout.Setup.exe directamente (detecta automáticamente la carpeta payload).
            La instalación conserva índices, modelos y preferencias en la carpeta de datos de Scout.
            La preparación NTFS puede solicitar UAC; la interfaz de Scout no se eleva.
            Los modelos y motores semánticos existentes se conservan; no se descargan automáticamente.
            Si este paquete incluye payload\runtime, sus modelos y motores fijados se instalan con Scout.
            No es una release firmada ni una aceptación Windows: comprobar UAC, accesos, reinicio y uso real.
            """,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        Console.WriteLine($"Panel ejecutable y payload verificado: {outDir}");
        Console.WriteLine($"Instalador directo: {Path.Combine(setup, "Scout.Setup.exe")}");
        return 0;
    }

    static void VerifyRuntimeLock(string repoRoot, string runtimeDir)
    {
        using var invDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(runtimeDir, "runtime-inventory.json")));
        using var lockDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(repoRoot, "semantic", "runtime-lock.json")));
        var sources = invDoc.RootElement.GetProperty("Sources");
        var assets = lockDoc.RootElement.GetProperty("Assets");
        foreach (var prop in sources.EnumerateObject())
        {
            if (!assets.TryGetProperty(prop.Name, out var pinned))
            {
                throw new InvalidDataException($"Runtime distinto del lock: {prop.Name}");
            }
            string actualSha = prop.Value.GetProperty("Sha256").GetString() ?? "";
            string actualFile = prop.Value.GetProperty("File").GetString() ?? "";
            if (!string.Equals(actualSha, pinned.GetProperty("Sha256").GetString(), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(actualFile, pinned.GetProperty("File").GetString(), StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Runtime distinto del lock: {prop.Name}");
            }
        }
        foreach (string required in RequiredRuntimeAssets)
        {
            if (!sources.TryGetProperty(required, out _))
            {
                throw new InvalidDataException($"Falta una dependencia de la instalación completa: {required}");
            }
        }
    }

    static string? ReadProductVersion(string repoRoot)
    {
        string propsPath = Path.Combine(repoRoot, "Directory.Build.props");
        if (!File.Exists(propsPath))
        {
            return null;
        }
        var doc = XDocument.Load(propsPath);
        string? raw = doc.Root?.Descendants("ScoutProductVersion").FirstOrDefault()?.Value?.Trim();
        return string.IsNullOrWhiteSpace(raw) ? null : raw;
    }

    static string? ReadCsprojVersion(string csprojPath)
    {
        if (!File.Exists(csprojPath))
        {
            return null;
        }
        var doc = XDocument.Load(csprojPath);
        string? raw = doc.Root?.Descendants("Version").FirstOrDefault()?.Value?.Trim();
        return string.IsNullOrWhiteSpace(raw) || raw.StartsWith("$(", StringComparison.Ordinal) ? null : raw;
    }

    static string? ResolveRustTool(string exeName)
    {
        string? fromPath = FindOnPath(exeName);
        if (fromPath is not null)
        {
            return fromPath;
        }

        string? cargoHome = Environment.GetEnvironmentVariable("CARGO_HOME");
        if (!string.IsNullOrWhiteSpace(cargoHome))
        {
            string candidate = Path.Combine(cargoHome, "bin", exeName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(profile))
        {
            string candidate = Path.Combine(profile, ".cargo", "bin", exeName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        const string workToolchains = @"C:\Work\tools\rust\rustup\toolchains";
        if (Directory.Exists(workToolchains))
        {
            string? match = Directory.EnumerateDirectories(workToolchains)
                .OrderByDescending(static d => d, StringComparer.OrdinalIgnoreCase)
                .Select(d => Path.Combine(d, "bin", exeName))
                .FirstOrDefault(File.Exists);
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    static string? FindOnPath(string exeName)
    {
        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(dir.Trim('"'), exeName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    static string? FindWindowsSdkRc()
    {
        const string kitsRoot = @"C:\Program Files (x86)\Windows Kits\10\bin";
        if (!Directory.Exists(kitsRoot))
        {
            return null;
        }
        return Directory.EnumerateFiles(kitsRoot, "rc.exe", SearchOption.AllDirectories)
            .Where(static p => string.Equals(Path.GetFileName(Path.GetDirectoryName(p)), "x64", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
            .LastOrDefault();
    }

    static string RequireExistingFile(string path, string message)
    {
        string full = Path.GetFullPath(path);
        if (!File.Exists(full))
        {
            throw new FileNotFoundException(message, full);
        }
        return full;
    }

    static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, dir)));
        }
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    static string Sha256Hex(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    static string CaptureStdout(string fileName, string arguments, string? workingDirectory = null)
    {
        var psi = new ProcessStartInfo(fileName, arguments)
        {
            WorkingDirectory = workingDirectory ?? Directory.GetCurrentDirectory(),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"No se pudo iniciar {fileName}");
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"{fileName} falló ({proc.ExitCode}): {stderr}".Trim());
        }
        return stdout;
    }

    static void RunProcess(string fileName, IReadOnlyList<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string>? env = null)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false
        };
        foreach (string arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }
        if (env is not null)
        {
            foreach (var kv in env)
            {
                psi.Environment[kv.Key] = kv.Value;
            }
        }
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"No se pudo iniciar {fileName}");
        proc.WaitForExit();
        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"{Path.GetFileName(fileName)} terminó con código {proc.ExitCode}.");
        }
    }
}
