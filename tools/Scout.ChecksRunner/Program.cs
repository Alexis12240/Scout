using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Scout.ChecksRunner;

internal static class Program
{
    sealed record SuiteRule(string Category, string[] Args, string Reason);
    sealed record SuiteResult(string Suite, string Category, string Status, int Passes, double Seconds, string Detail, string Log);

    static readonly Dictionary<string, SuiteRule> SuiteRules = new(StringComparer.Ordinal)
    {
        ["Scout.ActionPanel.Checks"] = new("Desktop", [], "WPF: abre una ventana para medir el panel de acciones."),
        ["Scout.Backend.Benchmarks"] = new("BuildOnly", [], "Benchmark, no es una suite: exige una ruta JSON de salida."),
        ["Scout.Hook.Checks"] = new("Manual", [], "Instala un gancho de teclado global real; ejecutar a mano con Scout cerrado."),
        ["Scout.Html.Checks"] = new("Desktop", [], "WPF + WebView2: muestra ventanas de vista previa."),
        ["Scout.Identity.Checks"] = new("Run", ["--require-rust"], "Exige que la identidad pase por la DLL Rust compilada."),
        ["Scout.KeyBridge.Checks"] = new("Desktop", [], "Crea ventanas Win32 con nombres del canal de activación de Scout."),
        ["Scout.KeyBridge.LauncherFixture"] = new("BuildOnly", [], "Fixture auxiliar, no es una suite."),
        ["Scout.Layout.Checks"] = new("Desktop", [], "WPF: abre ventanas para medir el diseño."),
        ["Scout.Material.Checks"] = new("Desktop", [], "WPF: abre ventanas con material de fondo."),
        ["Scout.Migration.Checks"] = new("BuildOnly", [], "Exige una copia de index.sqlite personal y un destino en .evaluation."),
        ["Scout.Multimodal.Checks"] = new("BuildOnly", [], "Exige fixtures multimedia y media-tools.json del runtime nativo."),
        ["Scout.Pdf.Layout.Checks"] = new("Desktop", [], "WPF: renderiza la vista PDF en una ventana."),
        ["Scout.Pdf.Refresh.Checks"] = new("BuildOnly", [], "Exige --diagnose/--repair sobre datos de evaluación y modelo."),
        ["Scout.Preferences.Checks"] = new("Desktop", [], "WPF: abre Preferencias y escribe capturas en docs/qa-local-*."),
        ["Scout.Quality.Checks"] = new("BuildOnly", [], "Exige --evaluate con copia de datos personales y modelo."),
        ["Scout.Section1.Checks"] = new("BuildOnly", [], "Exige hardware/energía real, llama-server y GGUF en .evaluation."),
        ["Scout.Semantic.Checks"] = new("BuildOnly", [], "Exige un Python con el módulo semántico opcional (ML)."),
        ["Scout.Setup.Ui.Checks"] = new("Desktop", [], "WPF: muestra el panel de instalación."),
        ["Scout.Startup.Checks"] = new("Manual", [], "Arranca la app WPF completa (perfil aislado); ejecutar a mano con Scout cerrado."),
        ["Scout.Theme.Checks"] = new("Desktop", [], "WPF: abre ventanas por tema y color."),
        ["Scout.Worker.Checks"] = new("Run", ["{python}"], "Recibe la ruta de Python (fixture sin dependencias de ML).")
    };

    static int Main(string[] args)
    {
        string filter = "*";
        bool buildOnly = false, noBuild = false, includeDesktop = false, includePython = false, stopOnFirstFailure = false;
        string configuration = "Release";
        string? logDirectoryArg = null;
        int timeoutSeconds = 600;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--filter": filter = NextArg(args, ref i, "--filter"); break;
                case "--build-only": buildOnly = true; break;
                case "--no-build": noBuild = true; break;
                case "--include-desktop": includeDesktop = true; break;
                case "--include-python": includePython = true; break;
                case "--stop-on-first-failure": stopOnFirstFailure = true; break;
                case "--configuration":
                    configuration = NextArg(args, ref i, "--configuration");
                    if (configuration is not ("Release" or "Debug"))
                    {
                        Console.Error.WriteLine("--configuration debe ser Release o Debug.");
                        return 2;
                    }
                    break;
                case "--log-directory": logDirectoryArg = NextArg(args, ref i, "--log-directory"); break;
                case "--timeout-seconds":
                    timeoutSeconds = Math.Clamp(int.Parse(NextArg(args, ref i, "--timeout-seconds")), 10, 7200);
                    break;
                case "-h":
                case "--help":
                    Console.WriteLine("Uso: Scout.ChecksRunner [--filter <patron>] [--build-only] [--no-build] [--include-desktop] [--include-python] [--configuration Release|Debug] [--stop-on-first-failure] [--log-directory <ruta>] [--timeout-seconds <n>]");
                    return 0;
                default:
                    Console.Error.WriteLine($"Opción desconocida: {args[i]}");
                    return 2;
            }
        }

        string repoRoot = FindRepoRoot();
        string checksRoot = Path.Combine(repoRoot, ".evaluation", "checks");
        Directory.CreateDirectory(checksRoot);
        string lockPath = Path.Combine(checksRoot, ".runner.lock");
        using var runnerLock = AcquireLock(lockPath);

        string logDir = logDirectoryArg is not null
            ? Path.GetFullPath(logDirectoryArg)
            : Path.Combine(checksRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(logDir);

        string solutionPath = Path.Combine(repoRoot, "Scout.slnx");
        var slnProjects = ReadSolutionProjects(solutionPath);
        var suites = DiscoverSuites(repoRoot, filter, slnProjects);
        if (suites.Count == 0)
        {
            Console.Error.WriteLine($"Ninguna suite coincide con '{filter}'.");
            return 2;
        }

        var results = new List<SuiteResult>();
        if (!noBuild)
        {
            var buildRes = BuildSolution(repoRoot, solutionPath, configuration, logDir);
            results.Add(buildRes);
            if (buildRes.Status is "FALLO" or "NO COMPILA")
            {
                WriteSummary(logDir, configuration, results);
                return 1;
            }
        }

        string? pythonPath = ResolvePython();
        foreach (var suite in suites)
        {
            if (buildOnly)
            {
                string status = suite.InSolution || noBuild ? "COMPILADA" : BuildProject(repoRoot, suite.Project, configuration, logDir);
                results.Add(new(suite.Name, suite.Category, status, 0, 0, suite.Reason, suite.InSolution ? "build.log" : suite.Name + "-build.log"));
                continue;
            }

            bool skip = suite.Category switch
            {
                "Desktop" => !includeDesktop,
                "BuildOnly" => true,
                "Manual" => true,
                _ => false
            };

            if (skip)
            {
                results.Add(new(suite.Name, suite.Category, "OMITIDA", 0, 0, suite.Reason, ""));
                continue;
            }

            if (suite.Args.Contains("{python}") && pythonPath is null)
            {
                results.Add(new(suite.Name, suite.Category, "OMITIDA", 0, 0, "Python no encontrado en PATH.", ""));
                continue;
            }

            if (!noBuild && !suite.InSolution)
            {
                string buildStatus = BuildProject(repoRoot, suite.Project, configuration, logDir);
                if (buildStatus != "OK")
                {
                    results.Add(new(suite.Name, suite.Category, "NO COMPILA", 0, 0, "Falló compilación", suite.Name + "-build.log"));
                    if (stopOnFirstFailure) break;
                    continue;
                }
            }

            string? exe = FindSuiteExecutable(suite.Folder, suite.Name, configuration);
            if (exe is null)
            {
                results.Add(new(suite.Name, suite.Category, "NO COMPILA", 0, 0, "Sin ejecutable compilado.", ""));
                if (stopOnFirstFailure) break;
                continue;
            }

            string[] resolvedArgs = suite.Args.Select(a => a == "{python}" ? pythonPath! : a).ToArray();
            var runRes = RunSuite(suite.Name, suite.Category, exe, resolvedArgs, repoRoot, logDir, timeoutSeconds);
            results.Add(runRes);
            Console.WriteLine($"{runRes.Status,-10} {runRes.Suite,-34} {runRes.Seconds,6:F2}s  PASS={runRes.Passes}");
            if (runRes.Status is "FALLO" or "TIEMPO" or "NO COMPILA")
            {
                PrintFailureLogTail(logDir, runRes.Log);
                if (stopOnFirstFailure) break;
            }
        }

        if (includePython && !buildOnly && pythonPath is not null)
        {
            foreach (string pyFile in Directory.EnumerateFiles(Path.Combine(repoRoot, "tests"), "test_*.py").OrderBy(static p => p))
            {
                string name = Path.GetFileNameWithoutExtension(pyFile);
                var pyRes = RunSuite(name, "Python", pythonPath, ["-m", "unittest", "discover", "-s", "tests", "-p", Path.GetFileName(pyFile), "-v"], repoRoot, logDir, timeoutSeconds);
                results.Add(pyRes);
                Console.WriteLine($"{pyRes.Status,-10} {pyRes.Suite,-34} {pyRes.Seconds,6:F2}s");
                if (stopOnFirstFailure && pyRes.Status is "FALLO" or "TIEMPO")
                {
                    break;
                }
            }
        }

        WriteSummary(logDir, configuration, results);
        bool failed = results.Any(r => r.Status is "FALLO" or "TIEMPO" or "NO COMPILA");
        return failed ? 1 : 0;
    }

    static string NextArg(string[] args, ref int index, string flag)
    {
        if (index + 1 >= args.Length) throw new ArgumentException($"Falta valor para {flag}");
        return args[++index];
    }

    static string FindRepoRoot()
    {
        string? dir = Directory.GetCurrentDirectory();
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir, "Scout.slnx"))) return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new InvalidOperationException("Ejecuta Scout.ChecksRunner dentro del repositorio Scout.");
    }

    static FileStream AcquireLock(string lockPath)
    {
        try
        {
            return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            throw new IOException($"Ya existe otro corredor en ejecución ({lockPath}).");
        }
    }

    static HashSet<string> ReadSolutionProjects(string solutionPath)
    {
        var doc = XDocument.Load(solutionPath);
        return doc.Descendants("Project")
            .Select(p => p.Attribute("Path")?.Value.Replace('/', Path.DirectorySeparatorChar))
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .Select(static p => Path.GetFileNameWithoutExtension(p!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    sealed record SuiteInfo(string Name, string Folder, string Project, string Category, string[] Args, string Reason, bool InSolution);

    static List<SuiteInfo> DiscoverSuites(string repoRoot, string filter, HashSet<string> inSln)
    {
        string pattern = filter.IndexOfAny(['*', '?', '[']) >= 0 ? filter : $"*{filter}*";
        string regexPattern = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        var rx = new Regex(regexPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var list = new List<SuiteInfo>();
        foreach (string dir in Directory.EnumerateDirectories(Path.Combine(repoRoot, "tests")).OrderBy(static d => d))
        {
            string name = Path.GetFileName(dir);
            string proj = Path.Combine(dir, name + ".csproj");
            if (!File.Exists(proj) || !rx.IsMatch(name)) continue;
            var rule = SuiteRules.TryGetValue(name, out var r) ? r : new SuiteRule("Run", [], "");
            list.Add(new(name, dir, proj, rule.Category, rule.Args, rule.Reason, inSln.Contains(name)));
        }
        return list;
    }

    static SuiteResult BuildSolution(string repoRoot, string slnPath, string config, string logDir)
    {
        var sw = Stopwatch.StartNew();
        var psi = new ProcessStartInfo("dotnet", ["build", slnPath, "-c", config, "--nologo"])
        {
            WorkingDirectory = repoRoot, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd() + Environment.NewLine + p.StandardError.ReadToEnd();
        p.WaitForExit();
        File.WriteAllText(Path.Combine(logDir, "build.log"), output);
        return new("Scout.slnx", "Compilación", p.ExitCode == 0 ? "OK" : "NO COMPILA", 0, sw.Elapsed.TotalSeconds, p.ExitCode == 0 ? "Compilación correcta" : $"Exit {p.ExitCode}", "build.log");
    }

    static string BuildProject(string repoRoot, string project, string config, string logDir)
    {
        string name = Path.GetFileNameWithoutExtension(project);
        var psi = new ProcessStartInfo("dotnet", ["build", project, "-c", config, "--nologo"])
        {
            WorkingDirectory = repoRoot, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd() + Environment.NewLine + p.StandardError.ReadToEnd();
        p.WaitForExit();
        File.WriteAllText(Path.Combine(logDir, name + "-build.log"), output);
        return p.ExitCode == 0 ? "OK" : "NO COMPILA";
    }

    static string? FindSuiteExecutable(string folder, string name, string config)
    {
        string binConfig = Path.Combine(folder, "bin", config);
        if (!Directory.Exists(binConfig)) return null;
        return Directory.EnumerateFiles(binConfig, name + ".exe", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    static SuiteResult RunSuite(string name, string category, string exe, string[] args, string repoRoot, string logDir, int timeoutSeconds)
    {
        var sw = Stopwatch.StartNew();
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = repoRoot, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string arg in args) psi.ArgumentList.Add(arg);

        var sb = new StringBuilder();
        using var p = Process.Start(psi)!;
        p.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (sb) sb.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (sb) sb.AppendLine(e.Data); };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        bool exited = p.WaitForExit(timeoutSeconds * 1000);
        if (!exited)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            p.WaitForExit();
        }
        p.WaitForExit();

        string logName = name + ".log";
        string text;
        lock (sb) text = sb.ToString();
        File.WriteAllText(Path.Combine(logDir, logName), text);

        int passes = Regex.Matches(text, @"^PASS\b", RegexOptions.Multiline).Count;
        string status = !exited ? "TIEMPO" : p.ExitCode == 0 ? "OK" : "FALLO";
        return new(name, category, status, passes, sw.Elapsed.TotalSeconds, exited ? $"Exit {p.ExitCode}" : $"Timeout {timeoutSeconds}s", logName);
    }

    static string? ResolvePython()
    {
        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string py = Path.Combine(dir.Trim('"'), "python.exe");
            if (File.Exists(py)) return py;
        }
        return null;
    }

    static void PrintFailureLogTail(string logDir, string logName)
    {
        if (string.IsNullOrWhiteSpace(logName)) return;
        string path = Path.Combine(logDir, logName);
        if (!File.Exists(path)) return;
        string[] lines = File.ReadAllLines(path);
        int start = Math.Max(0, lines.Length - 40);
        Console.Error.WriteLine($"--- {logName} (ultimas {lines.Length - start} de {lines.Length} lineas) ---");
        for (int i = start; i < lines.Length; i++)
        {
            Console.Error.WriteLine(lines[i]);
        }
        Console.Error.WriteLine($"--- fin {logName} ---");
    }

    static void WriteSummary(string logDir, string config, List<SuiteResult> results)
    {
        var payload = new { Configuration = config, GeneratedAtUtc = DateTimeOffset.UtcNow, Results = results };
        File.WriteAllText(
            Path.Combine(logDir, "summary.json"),
            JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Resumen guardado en: {Path.Combine(logDir, "summary.json")}");
    }
}
