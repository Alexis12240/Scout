#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
#if !SCOUT_SETUP_PORTABLE_TESTS
using System.Windows;
using Microsoft.Win32;
using Scout.Setup.Core;
using Scout.Shell;
#endif

namespace Scout.Setup;

internal static class WindowsUninstaller
{
    internal const string TempDirectoryPrefix = "Scout-Uninstall-";
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout";
    const string OwnerFileName = "uninstall-owner.json";
    const string ResultFileName = "uninstall-result.json";

    internal sealed record UninstallStepOutcome(
        bool KeyboardPending,
        bool NtfsPending,
        string? KeyboardDetail = null,
        string? NtfsDetail = null);

    internal static bool Same(string? a, string? b)
    {
        if (a is null || b is null)
        {
            return false;
        }

        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            comparison);
    }

    internal static UninstallStepOutcome ExecuteUninstallSteps(
        Func<bool> removeKeyboard,
        Func<bool> removeNtfsService,
        Action uninstallApplication,
        Action removeLocalIntegration)
    {
        // UAC cancellation (Win32 1223) or SetupIntegrationException on an elevated
        // helper must never abort removal of the unprivileged app, shortcuts, or Run key.
        (bool keyboardPending, string? keyboardDetail) = TryRemoveElevatedComponent(removeKeyboard);
        (bool ntfsPending, string? ntfsDetail) = TryRemoveElevatedComponent(removeNtfsService);

        uninstallApplication();
        removeLocalIntegration();

        return new UninstallStepOutcome(keyboardPending, ntfsPending, keyboardDetail, ntfsDetail);
    }

    static (bool Pending, string? Detail) TryRemoveElevatedComponent(Func<bool> removeAction)
    {
        try
        {
            return removeAction() ? (false, null) : (true, null);
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            return (true, error.Message);
        }
        catch (SetupIntegrationException error)
        {
            return (true, error.Message);
        }
    }

    internal static bool IsValidTempRecoveryDirectory(string tempRoot, string candidateDirectory)
    {
        if (string.IsNullOrWhiteSpace(tempRoot) || string.IsNullOrWhiteSpace(candidateDirectory))
        {
            return false;
        }

        string normalizedTempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(tempRoot));
        string normalizedCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidateDirectory));
        string? parent = Path.GetDirectoryName(normalizedCandidate);
        string name = Path.GetFileName(normalizedCandidate);

        if (!Same(parent, normalizedTempRoot)
            || !name.StartsWith(TempDirectoryPrefix, StringComparison.Ordinal)
            || !Guid.TryParseExact(name[TempDirectoryPrefix.Length..], "N", out _))
        {
            return false;
        }

        try
        {
            NoLinks(normalizedTempRoot);
            NoLinks(normalizedCandidate);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    internal static int CleanupVerifiedTempDirectories(
        string tempRoot,
        Func<int, bool> isProcessRunning,
        Func<string, bool>? isReferenced = null,
        string? excludeDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(tempRoot) || !Directory.Exists(tempRoot))
        {
            return 0;
        }

        string normalizedTempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(tempRoot));
        try
        {
            NoLinks(normalizedTempRoot);
        }
        catch (IOException)
        {
            return 0;
        }

        int cleaned = 0;
        foreach (string candidate in Directory.EnumerateDirectories(normalizedTempRoot, TempDirectoryPrefix + "*", SearchOption.TopDirectoryOnly))
        {
            if (excludeDirectory is not null && Same(candidate, excludeDirectory))
            {
                continue;
            }

            if (!IsValidTempRecoveryDirectory(normalizedTempRoot, candidate))
            {
                continue;
            }

            if (isReferenced is not null && isReferenced(candidate))
            {
                continue;
            }

            if (TryReadOwnerPid(candidate, out int ownerPid) && isProcessRunning(ownerPid))
            {
                continue;
            }

            if (TryDeleteVerifiedTree(candidate))
            {
                cleaned++;
            }
        }

        return cleaned;
    }

    internal static bool CleanupVerifiedTempDirectoryAfterOwnerExit(
        string tempRoot,
        string candidateDirectory,
        int ownerPid,
        Func<int, TimeSpan, bool> waitForOwnerExit,
        Func<string, bool>? isReferenced = null)
    {
        if (!IsValidTempRecoveryDirectory(tempRoot, candidateDirectory))
        {
            return false;
        }

        if (isReferenced is not null && isReferenced(candidateDirectory))
        {
            return false;
        }

        if (ownerPid > 0 && !waitForOwnerExit(ownerPid, TimeSpan.FromSeconds(30)))
        {
            return false;
        }

        return TryDeleteVerifiedTree(candidateDirectory);
    }

    static bool TryReadOwnerPid(string directory, out int pid)
    {
        pid = 0;
        foreach (string name in new[] { OwnerFileName, ResultFileName })
        {
            string metadataPath = Path.Combine(directory, name);
            if (!File.Exists(metadataPath))
            {
                continue;
            }

            try
            {
                NoLinks(metadataPath);
                var info = new FileInfo(metadataPath);
                if (info.Length > 65536)
                {
                    continue;
                }

                using var document = JsonDocument.Parse(File.ReadAllBytes(metadataPath));
                if (document.RootElement.TryGetProperty("OwnerPid", out var ownerPid)
                    && ownerPid.TryGetInt32(out int value)
                    && value > 0)
                {
                    pid = value;
                    return true;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                // Treat unreadable metadata conservatively as no readable PID;
                // directory name/prefix and NoLinks still fence deletion.
            }
        }

        return false;
    }

    static bool TryDeleteVerifiedTree(string root)
    {
        try
        {
            NoLinks(root);
            if (!Directory.Exists(root))
            {
                return false;
            }

            var files = new List<string>();
            var directories = new List<string>();
            var pending = new Stack<string>();
            pending.Push(root);

            // Validate every descendant before deleting anything so a nested
            // junction or symlink can never redirect recursive removal outside root.
            while (pending.TryPop(out string? current))
            {
                NoLinks(current);
                directories.Add(current);
                foreach (string entry in Directory.EnumerateFileSystemEntries(current))
                {
                    NoLinks(entry);
                    if (Directory.Exists(entry))
                    {
                        pending.Push(entry);
                    }
                    else
                    {
                        files.Add(entry);
                    }
                }
            }

            foreach (string file in files)
            {
                File.Delete(file);
            }

            foreach (string directory in directories.OrderByDescending(d => d.Length))
            {
                Directory.Delete(directory);
            }

            return !Directory.Exists(root);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static void NoLinks(string path)
    {
        for (string? current = Path.GetFullPath(path); !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            bool linked;
            try
            {
                linked = new FileInfo(current).LinkTarget is not null || new DirectoryInfo(current).LinkTarget is not null;
            }
            catch (FileNotFoundException)
            {
                linked = false;
            }
            catch (DirectoryNotFoundException)
            {
                linked = false;
            }

            if (linked || ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0))
            {
                throw new IOException("No se admite desinstalación mediante enlaces o reparse points.");
            }
        }
    }

#if !SCOUT_SETUP_PORTABLE_TESTS
    internal static void Register(string destination, string version)
    {
        destination = WindowsIntegration.ValidateDestination(destination);
        _ = TransactionalInstaller.InstalledIdentity(destination);
        string executable = Path.Combine(destination, "uninstall", "Scout.Setup.exe");
        NoLinks(executable);
        if (!File.Exists(executable))
        {
            throw new IOException("El paquete no incluye el desinstalador. Repara con un paquete completo.");
        }

        using var existing = Registry.CurrentUser.OpenSubKey(Key);
        if (existing is not null && !Same(existing.GetValue("InstallLocation") as string, destination))
        {
            throw new IOException("La entrada de desinstalación Scout pertenece a otra ubicación y se ha conservado.");
        }

        using var registration = Registry.CurrentUser.CreateSubKey(Key);
        registration.SetValue("DisplayName", "Scout");
        registration.SetValue("DisplayVersion", version);
        registration.SetValue("Publisher", "Scout");
        registration.SetValue("InstallLocation", destination);
        registration.SetValue("DisplayIcon", Path.Combine(destination, "Scout.exe") + ",0");
        registration.SetValue("UninstallString", "\"" + executable + "\" --uninstall \"" + destination + "\"");
        registration.SetValue("NoModify", 1, RegistryValueKind.DWord);
        registration.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    static string InstalledVersion(string destination)
    {
        try
        {
            string? version = FileVersionInfo.GetVersionInfo(Path.Combine(destination, "Scout.exe")).ProductVersion;
            return string.IsNullOrWhiteSpace(version) ? "0.0.0" : version.Split('+')[0];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return "0.0.0"; }
    }

    static bool NtfsAttempted()
    {
        try
        {
            if (!File.Exists(WindowsIntegration.SettingsPath)) return false;
            return System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(WindowsIntegration.SettingsPath))?["NtfsRuntimeAuthorizationAttempted"]?.GetValue<bool>() == true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException) { return false; }
    }

    // Ask the running app for its normal, drained exit (Scout.exe --exit) instead
    // of telling the user to quit from the tray; removal still refuses a busy tree.
    static async Task RequestScoutExitAsync(string destination)
    {
        string exe = Path.Combine(destination, "Scout.exe");
        if (!File.Exists(exe)) return;
        var host = new WindowsInstallationHost();
        if (!await host.IsInstallationInUseAsync(destination, CancellationToken.None).ConfigureAwait(false)) return;
        try { using var exit = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, ArgumentList = { "--exit" } }); }
        catch (Exception error) when (error is Win32Exception or IOException) { return; }
        for (int i = 0; i < 90 && await host.IsInstallationInUseAsync(destination, CancellationToken.None).ConfigureAwait(false); i++)
            await Task.Delay(1000).ConfigureAwait(false);
    }

    static Task<T> RunSta<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => { try { done.SetResult(work()); } catch (Exception error) { done.SetException(error); } }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    internal static int Run(string[] args)
    {
        string language = WindowsIntegration.ExistingLanguage();
        bool english = language is not null ? language == "en-US" : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en";
        string Tr(string es, string en) => english ? en : es;
        string title = Tr("Scout — Desinstalar", "Scout — Uninstall");
        string outcome = "NotCompleted";
        string? recoveryDirectory = null;
        bool keyboardPending = false;
        bool ntfsPending = false;
        bool cleanupScheduled = false;

        try
        {
            if (args.Length is not (2 or 4) || args[0] != "--uninstall" || (args.Length == 4 && args[2] != "--detached"))
            {
                throw new ArgumentException("Argumentos de desinstalación inválidos.");
            }

            if (args.Length == 4)
            {
                string current = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
                if (!IsValidTempRecoveryDirectory(Path.GetTempPath(), current))
                {
                    throw new IOException("La copia temporal de recuperación no está en su ubicación esperada.");
                }

                recoveryDirectory = current;
            }

            // Reclaim any finished or orphaned Scout-Uninstall-* temp directories whose
            // owner PID has already exited and that are not referenced for resume.
            CleanupVerifiedTempDirectories(
                Path.GetTempPath(),
                IsProcessRunning,
                IsReferencedByUninstallRegistry,
                recoveryDirectory);

            string destination = WindowsIntegration.ValidateDestination(args[1]);
            string identity = TransactionalInstaller.InstalledIdentity(destination);
            if (args.Length == 2 && WindowsIntegration.Within(AppContext.BaseDirectory, destination))
            {
                // Run a verified copy outside the installation so Windows can
                // release its own executable and runtime before deleting them.
                string source = Path.Combine(destination, "uninstall");
                if (!Same(AppContext.BaseDirectory, source))
                {
                    throw new IOException("El desinstalador no está en su ubicación administrada.");
                }

                string temporary = Path.Combine(Path.GetTempPath(), TempDirectoryPrefix + Guid.NewGuid().ToString("N"));
                identity = TransactionalInstaller.CopyUninstallerAsync(destination, temporary).GetAwaiter().GetResult();
                var start = new ProcessStartInfo(Path.Combine(temporary, "Scout.Setup.exe"))
                {
                    UseShellExecute = false,
                    WorkingDirectory = temporary
                };
                foreach (string value in new[] { "--uninstall", destination, "--detached", identity })
                {
                    start.ArgumentList.Add(value);
                }

                using var detached = Process.Start(start) ?? throw new IOException("No se pudo abrir el desinstalador temporal.");
                WriteOwnerMetadata(temporary, detached.Id, destination);
                return 0;
            }

            if (args.Length == 4 && (args[3] != identity || WindowsIntegration.Within(AppContext.BaseDirectory, destination)))
            {
                throw new IOException("La instalación cambió; vuelve a abrir su desinstalador.");
            }

            if (recoveryDirectory is not null)
            {
                WriteOwnerMetadata(recoveryDirectory, Environment.ProcessId, destination);
            }

            // The panel offers repair, uninstall (data kept) or uninstall and erase.
            // The operations below keep every safety step of the previous flow.
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            ScoutTheme.RefreshFromWindows();
            using var assets = new AssetLifetime();
            assets.Prepare();
            Window window = Program.LoadWindow("ScoutUninstaller.xaml");
            window.FontFamily = assets.LoadInter();
            string installedVersion = InstalledVersion(destination);
            bool resumableEntry = args.Length == 4;
            string capturedIdentity = identity;

            UninstallerController.Operation Repair = async progress =>
            {
                progress.Report((Tr("Comprobando archivos", "Checking files"), 0.02));
                var verification = new Progress<InstallationProgress>(p => progress.Report((Tr("Comprobando archivos", "Checking files"), 0.02 + 0.68 * p.Percent / 90.0)));
                IReadOnlyList<string> damaged = await Task.Run(() => new TransactionalInstaller(new WindowsInstallationHost()).VerifyInstalledAsync(destination, verification));
                progress.Report((Tr("Registrando Scout en Windows", "Registering Scout with Windows"), 0.72));
                string language = WindowsIntegration.ExistingLanguage() ?? (english ? "en-US" : "es-MX");
                var notes = new List<string>();
                try
                {
                    await WindowsIntegration.ConfigureAsync(destination, WindowsIntegration.ExistingColor(), false, WindowsIntegration.ExistingStartup(), NtfsAttempted(), language);
                    await Task.Run(() => Register(destination, installedVersion));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { notes.Add(Tr("Registro en Windows pendiente: ", "Windows registration pending: ") + error.Message); }
                progress.Report((Tr("Preparando teclado y NTFS", "Preparing keyboard and NTFS"), 0.82));
                bool keyboard = false, ntfs = false;
                try { keyboard = await WindowsKeyboardComponent.PrepareAsync(destination); } catch (Exception error) { notes.Add(Tr("Teclado: ", "Keyboard: ") + error.Message); }
                try { ntfs = await WindowsIntegration.PrepareNtfsAsync(destination); } catch (Exception error) { notes.Add("NTFS: " + error.Message); }
                if (!keyboard) notes.Add(Tr("La integración de teclado queda pendiente (requiere autorización).", "Keyboard integration is pending (needs authorization)."));
                if (!ntfs) notes.Add(Tr("El componente NTFS queda pendiente (requiere autorización).", "The NTFS component is pending (needs authorization)."));
                progress.Report((Tr("Listo", "Done"), 1));
                string files = damaged.Count == 0
                    ? Tr("Los archivos de Scout están completos.", "Scout's files are complete.")
                    : Tr($"{damaged.Count} archivos están dañados o faltan. Ejecuta el instalador de Scout para restaurarlos.", $"{damaged.Count} files are damaged or missing. Run the Scout installer to restore them.");
                return string.Join("\n\n", new[] { files }.Concat(notes));
            };

            Func<bool, UninstallerController.Operation> Uninstall = erase => async progress =>
            {
                progress.Report((Tr("Cerrando Scout", "Closing Scout"), 0.04));
                await RequestScoutExitAsync(destination);
                using var ownership = WindowsIntegration.AcquireApplicationOwnership();
                // Preserve a resumable Windows entry if removal is interrupted after
                // the installed copy of the uninstaller has already been deleted.
                if (resumableEntry)
                {
                    using var entry = Registry.CurrentUser.OpenSubKey(Key, true);
                    if (entry is not null && Same(entry.GetValue("InstallLocation") as string, destination))
                    {
                        entry.SetValue("UninstallString", "\"" + Path.Combine(AppContext.BaseDirectory, "Scout.Setup.exe") + "\" --uninstall \"" + destination + "\" --detached " + capturedIdentity);
                    }
                }

                progress.Report((Tr("Retirando Scout", "Removing Scout"), 0.2));
                // The steps stay on an STA thread for COM shortcut cleanup, off the
                // panel's dispatcher so it keeps animating.
                UninstallStepOutcome steps = await RunSta(() => ExecuteUninstallSteps(
                    () => WindowsKeyboardComponent.RemoveAsync(destination).GetAwaiter().GetResult(),
                    () => RemoveNtfsServiceAsync(destination).GetAwaiter().GetResult(),
                    () => new TransactionalInstaller(new WindowsInstallationHost()).UninstallAsync(destination, capturedIdentity).GetAwaiter().GetResult(),
                    () => RemoveIntegration(destination)));
                keyboardPending = steps.KeyboardPending;
                ntfsPending = steps.NtfsPending;
                outcome = "Completed";

                var message = new StringBuilder();
                if (erase)
                {
                    progress.Report((Tr("Borrando tus datos de Scout", "Erasing your Scout data"), 0.7));
                    var erasing = new Progress<double>(f => progress.Report((Tr("Borrando tus datos de Scout", "Erasing your Scout data"), 0.7 + 0.28 * f)));
                    IReadOnlyList<string> left = await Task.Run(() => ScoutDataEraser.Erase(ScoutDataEraser.DefaultDataDirectory, ScoutDataEraser.DefaultDataDirectory, erasing));
                    message.Append(left.Count == 0
                        ? Tr("Scout se desinstaló y sus datos se borraron.", "Scout was uninstalled and its data was erased.")
                        : Tr($"Scout se desinstaló. {left.Count} elementos de datos estaban en uso y quedaron en {ScoutDataEraser.DefaultDataDirectory}.", $"Scout was uninstalled. {left.Count} data items were in use and remain in {ScoutDataEraser.DefaultDataDirectory}."));
                }
                else
                {
                    message.Append(Tr("Tus índices, modelos y preferencias se conservaron.", "Your indexes, models and preferences were kept."));
                }

                if (keyboardPending)
                {
                    message.Append("\n\n").Append(Tr(
                        "Integración de teclado pendiente de retirar: no se autorizó o no pudo completarse la elevación.",
                        "Keyboard integration removal pending: elevation was canceled or could not complete."));
                }

                if (ntfsPending)
                {
                    message.Append("\n\n").Append(Tr(
                        "Servicio NTFS pendiente de retirar: requiere autorización administrativa para completar su retiro.",
                        "NTFS service removal pending: administrative authorization is required to complete removal."));
                }

                if (recoveryDirectory is not null)
                {
                    cleanupScheduled = ScheduleVerifiedSelfCleanup(Path.GetTempPath(), recoveryDirectory, Environment.ProcessId);
                    if (!cleanupScheduled)
                    {
                        message.Append("\n\n")
                            .Append(Tr("Copia temporal de recuperación conservada (limpieza pendiente):\n", "Temporary recovery copy retained (cleanup pending):\n"))
                            .Append(AppContext.BaseDirectory);
                    }
                }

                progress.Report((Tr("Listo", "Done"), 1));
                return message.ToString();
            };

            using (var panel = new UninstallerController(window, english, destination, Repair, Uninstall, () => ScoutDataEraser.Measure(ScoutDataEraser.DefaultDataDirectory)))
            {
                app.Run(window);
                if (outcome != "Completed" && panel.Outcome == "Completed") outcome = "Repaired";
                else if (outcome != "Completed") outcome = panel.Outcome;
            }

            return 0;
        }
        catch (Exception error)
        {
            MessageBox.Show(
                Tr("No se completó la desinstalación. Se conservaron los archivos que no se pudieron verificar.\n\n", "Uninstall did not complete. Files that could not be verified were preserved.\n\n") + error.Message,
                title,
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return 1;
        }
        finally
        {
            // Windows cannot remove the currently executing self-contained host directly.
            // Record the explicit result metadata and owner PID so either the scheduled
            // PID-wait helper or a subsequent validated cleanup removes only this folder.
            if (recoveryDirectory is not null)
            {
                try
                {
                    File.WriteAllText(
                        Path.Combine(recoveryDirectory, ResultFileName),
                        JsonSerializer.Serialize(new
                        {
                            Product = "Scout",
                            Outcome = outcome,
                            Destination = args.Length > 1 ? args[1] : "",
                            OwnerPid = Environment.ProcessId,
                            KeyboardPending = keyboardPending,
                            NtfsPending = ntfsPending,
                            CleanupDeferred = !cleanupScheduled,
                            TemporaryDirectory = recoveryDirectory,
                            RecordedUtc = DateTimeOffset.UtcNow
                        }));
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    static void WriteOwnerMetadata(string directory, int pid, string destination)
    {
        try
        {
            string path = Path.Combine(directory, OwnerFileName);
            NoLinks(path);
            File.WriteAllText(path, JsonSerializer.Serialize(new
            {
                Product = "Scout",
                OwnerPid = pid,
                Destination = destination,
                RecordedUtc = DateTimeOffset.UtcNow
            }));
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    static bool IsProcessRunning(int pid)
    {
        if (pid <= 0)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    static bool IsReferencedByUninstallRegistry(string candidateDirectory)
    {
        try
        {
            using var entry = Registry.CurrentUser.OpenSubKey(Key);
            string? command = entry?.GetValue("UninstallString") as string;
            if (string.IsNullOrWhiteSpace(command))
            {
                return false;
            }

            string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidateDirectory)) + Path.DirectorySeparatorChar;
            return command.Contains(normalized, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    static bool ScheduleVerifiedSelfCleanup(string tempRoot, string recoveryDirectory, int ownerPid)
    {
        if (!IsValidTempRecoveryDirectory(tempRoot, recoveryDirectory))
        {
            return false;
        }

        string powershell = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");
        if (!File.Exists(powershell))
        {
            return false;
        }

        // Fixed script with zero string interpolation: reads target/root/pid from
        // environment variables, re-validates Scout-Uninstall-<32hex> directly under
        // TEMP, waits for the exact owner PID, rejects reparse points, and deletes
        // only that validated directory.
        const string script =
            "$root = [System.IO.Path]::TrimEndingDirectorySeparator([System.IO.Path]::GetFullPath($env:SCOUT_UNINSTALL_TEMP_ROOT)); " +
            "$target = [System.IO.Path]::TrimEndingDirectorySeparator([System.IO.Path]::GetFullPath($env:SCOUT_UNINSTALL_TARGET)); " +
            "$leaf = [System.IO.Path]::GetFileName($target); " +
            "$parent = [System.IO.Path]::GetDirectoryName($target); " +
            "$guid = [System.Guid]::Empty; " +
            "if ([string]::IsNullOrWhiteSpace($root) -or -not [string]::Equals($parent, $root, [System.StringComparison]::OrdinalIgnoreCase)) { exit 1 } " +
            "if (-not $leaf.StartsWith('Scout-Uninstall-', [System.StringComparison]::Ordinal) -or -not [System.Guid]::TryParseExact($leaf.Substring(16), 'N', [ref]$guid)) { exit 1 } " +
            "$ownerPid = 0; " +
            "if ([int]::TryParse($env:SCOUT_UNINSTALL_PID, [ref]$ownerPid) -and $ownerPid -gt 0) { " +
            "  $p = Get-Process -Id $ownerPid -ErrorAction SilentlyContinue; " +
            "  if ($p) { $null = $p.WaitForExit(30000) } " +
            "} " +
            "for ($i = 0; $i -lt 20 -and [System.IO.Directory]::Exists($target); $i++) { " +
            "  try { " +
            "    if (([System.IO.File]::GetAttributes($target) -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) { exit 1 } " +
            "    $hasLink = $false; " +
            "    foreach ($entry in [System.IO.Directory]::EnumerateFileSystemEntries($target, '*', [System.IO.SearchOption]::AllDirectories)) { " +
            "      if (([System.IO.File]::GetAttributes($entry) -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) { $hasLink = $true; break } " +
            "    } " +
            "    if ($hasLink) { exit 1 } " +
            "    [System.IO.Directory]::Delete($target, $true); break " +
            "  } catch { Start-Sleep -Milliseconds 150 } " +
            "}";

        try
        {
            var start = new ProcessStartInfo(powershell)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-WindowStyle");
            start.ArgumentList.Add("Hidden");
            start.ArgumentList.Add("-ExecutionPolicy");
            start.ArgumentList.Add("Bypass");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add(script);
            start.Environment["SCOUT_UNINSTALL_TEMP_ROOT"] = Path.GetFullPath(tempRoot);
            start.Environment["SCOUT_UNINSTALL_TARGET"] = Path.GetFullPath(recoveryDirectory);
            start.Environment["SCOUT_UNINSTALL_PID"] = ownerPid.ToString(CultureInfo.InvariantCulture);

            using var helper = Process.Start(start);
            return helper is not null;
        }
        catch (Exception error) when (error is IOException or Win32Exception)
        {
            return false;
        }
    }

    static async Task<bool> RemoveNtfsServiceAsync(string destination)
    {
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User!.Value;
        string serviceName = "ScoutNtfs-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sid)))[..16];
        bool serviceRegistered = IsNtfsServiceRegistered(serviceName);
        string programFilesServiceRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Scout NTFS",
            serviceName);
        bool protectedFilesPresent = Directory.Exists(programFilesServiceRoot);

        if (!serviceRegistered && !protectedFilesPresent)
        {
            return true;
        }

        bool removed = true;
        if (serviceRegistered)
        {
            string? helper = ResolveNtfsServiceExecutable(destination, programFilesServiceRoot, serviceName);
            if (helper is null)
            {
                return false;
            }

            var start = new ProcessStartInfo(helper)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(helper)!,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            start.ArgumentList.Add("--remove");
            start.ArgumentList.Add(sid);

            Process process;
            try
            {
                process = await Task.Run(() => Process.Start(start) ?? throw new IOException("No se pudo retirar el servicio NTFS.")).ConfigureAwait(false);
            }
            catch (Win32Exception error) when (error.NativeErrorCode == 1223)
            {
                return false;
            }

            using (process)
            {
                // Never kill an elevated SCM transaction mid-way.
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                if (process.ExitCode != 0)
                {
                    removed = false;
                }
            }
        }

        // If the uninstaller is already running elevated, also remove the protected
        // per-user payload folder under Program Files after verifying owner.sid.
        if (removed && protectedFilesPresent && IsAdministrator())
        {
            TryDeleteOwnedProtectedNtfsDirectory(programFilesServiceRoot, sid);
        }

        return removed;
    }

    static string? ResolveNtfsServiceExecutable(string destination, string programFilesServiceRoot, string serviceName)
    {
        string localCandidate = Path.Combine(destination, "ntfs-service", "Scout.Ntfs.Service.exe");
        if (File.Exists(localCandidate))
        {
            NoLinks(localCandidate);
            return localCandidate;
        }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + serviceName);
            string? imagePath = key?.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            if (!string.IsNullOrWhiteSpace(imagePath))
            {
                string trimmed = imagePath.Trim().Trim('"');
                if (File.Exists(trimmed) && WindowsIntegration.Within(trimmed, programFilesServiceRoot))
                {
                    NoLinks(trimmed);
                    return trimmed;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
        }

        if (Directory.Exists(programFilesServiceRoot))
        {
            foreach (string payloadDir in Directory.EnumerateDirectories(programFilesServiceRoot, "payload-*", SearchOption.TopDirectoryOnly))
            {
                string exe = Path.Combine(payloadDir, "Scout.Ntfs.Service.exe");
                if (File.Exists(exe))
                {
                    NoLinks(exe);
                    return exe;
                }
            }
        }

        return null;
    }

    static bool IsNtfsServiceRegistered(string serviceName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        IntPtr manager = OpenSCManager(null, null, 1);
        if (manager == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            IntPtr service = OpenService(manager, serviceName, 4);
            if (service == IntPtr.Zero)
            {
                return Marshal.GetLastWin32Error() != 1060;
            }

            CloseServiceHandle(service);
            return true;
        }
        finally
        {
            CloseServiceHandle(manager);
        }
    }

    static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    static void TryDeleteOwnedProtectedNtfsDirectory(string serviceRoot, string expectedSid)
    {
        try
        {
            NoLinks(serviceRoot);
            foreach (string child in Directory.EnumerateDirectories(serviceRoot, "payload-*", SearchOption.TopDirectoryOnly))
            {
                string ownerFile = Path.Combine(child, "owner.sid");
                if (!File.Exists(ownerFile))
                {
                    return;
                }

                NoLinks(ownerFile);
                if (!string.Equals(File.ReadAllText(ownerFile).Trim(), expectedSid, StringComparison.Ordinal))
                {
                    return;
                }
            }

            TryDeleteVerifiedTree(serviceRoot);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    static void RemoveIntegration(string destination)
    {
        string executable = Path.Combine(destination, "Scout.exe");
        ScoutWindowsStartup.RemoveOwned(executable);
        foreach (string directory in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs)
        })
        {
            NoLinks(directory);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            // Only conventional Scout shortcuts are considered; custom arguments,
            // other applications and alternate profiles are left untouched.
            foreach (string path in Directory.EnumerateFiles(directory, "Scout*.lnk", SearchOption.TopDirectoryOnly))
            {
                NoLinks(path);
                object? shell = null;
                object? link = null;
                try
                {
                    shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
                    dynamic writer = shell!;
                    link = writer.CreateShortcut(path);
                    dynamic shortcut = link;
                    string target = shortcut.TargetPath;
                    string arguments = shortcut.Arguments;
                    if (ScoutStartupRegistration.IsOwnedCommand("\"" + target + "\" " + arguments, new[] { executable }))
                    {
                        File.Delete(path);
                    }
                    // A Start entry Windows synthesized without a target is broken and
                    // belongs to no other app; remove it with Scout.
                    else if (string.IsNullOrEmpty(target) && Path.GetFileName(path).Equals("Scout.lnk", StringComparison.OrdinalIgnoreCase)
                        && Same(directory, Environment.GetFolderPath(Environment.SpecialFolder.Programs)))
                    {
                        File.Delete(path);
                    }
                }
                finally
                {
                    if (link is not null && Marshal.IsComObject(link))
                    {
                        Marshal.FinalReleaseComObject(link);
                    }

                    if (shell is not null && Marshal.IsComObject(shell))
                    {
                        Marshal.FinalReleaseComObject(shell);
                    }
                }
            }
        }

        using (var entry = Registry.CurrentUser.OpenSubKey(Key))
        {
            if (entry is null || !Same(entry.GetValue("InstallLocation") as string, destination))
            {
                return;
            }
        }

        Registry.CurrentUser.DeleteSubKey(Key, false);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr OpenSCManager(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr OpenService(IntPtr manager, string name, uint access);

    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CloseServiceHandle(IntPtr handle);
#endif
}
