using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Scout.Core;

namespace Scout;

internal static class Launcher
{
    static readonly TimeSpan ShellAppsTimeout = TimeSpan.FromSeconds(15);

    internal static List<Hit> Apps()
    {
        var candidates = new List<AppCatalogCandidate>();
        foreach (string root in AppRoots())
        {
            if (!Directory.Exists(root))
            {
                continue;
            }
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            try
            {
                foreach (string path in Directory.EnumerateFiles(root, "*.lnk", options))
                {
                    var metadata = ShortcutMetadata.Read(path);
                    var hit = new Hit(Path.GetFileNameWithoutExtension(path), path, "Apps", AppPreviews.StartMenu, HitKinds.App);
                    candidates.Add(new AppCatalogCandidate(
                        hit,
                        AppCandidateSource.Shortcut,
                        metadata.Target,
                        metadata.HasDarwinId,
                        metadata.HasAppUserModelId,
                        metadata.HasIdListOnly));
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
        // AppsFolder is Windows' own application catalogue, including Store apps.
        // Shell automation is isolated on an STA, never on the UI thread.
        var shellCandidates = new List<AppCatalogCandidate>();
        var thread = new Thread(() => ReadShellApps(shellCandidates))
        {
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (thread.Join(ShellAppsTimeout))
        {
            candidates.AddRange(shellCandidates);
        }
        ReadRegisteredApps(candidates);
        string? modern = PowerShellLauncher.Modern();
        if (modern is not null)
        {
            candidates.RemoveAll(c =>
                c.Source == AppCandidateSource.Shortcut
                && c.Hit.Title.Contains("PowerShell", StringComparison.OrdinalIgnoreCase)
                && string.Equals(c.TargetPath, modern, StringComparison.OrdinalIgnoreCase));
            candidates.Add(new AppCatalogCandidate(
                new Hit("PowerShell 7", modern, "Apps", AppPreviews.PowerShell, HitKinds.App),
                AppCandidateSource.PowerShell,
                modern));
        }
        return BuildCatalog(candidates).ToList();
    }

    internal static IReadOnlyList<Hit> BuildCatalog(
        IEnumerable<AppCatalogCandidate> candidates,
        Func<string, bool>? pathExists = null,
        Func<string, bool>? isReadyFixedDrive = null)
        => LauncherSelection.SelectHealthyCatalog(candidates, pathExists, isReadyFixedDrive);

    internal static bool TryParseAppPathEntry(
        string? rawValue,
        string? searchPaths,
        out string resolvedPath,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? isReadyFixedDrive = null)
        => LauncherSelection.TryParseRegisteredAppTarget(rawValue, searchPaths, out resolvedPath, fileExists, isReadyFixedDrive);

    internal static bool IsAuxiliaryAppPath(string? subKeyName, string? targetPath, string? title)
        => LauncherSelection.IsAuxiliaryRegisteredApp(subKeyName, targetPath, title);

    internal static bool IsShortcutBroken(
        string path,
        ShortcutInfo metadata,
        Func<string, bool>? pathExists = null,
        Func<string, bool>? isReadyFixedDrive = null)
    {
        if (LauncherSelection.IsLocalPathBroken(path, pathExists: pathExists, isReadyFixedDrive: isReadyFixedDrive))
        {
            return true;
        }
        return LauncherSelection.IsLocalPathBroken(
            metadata.Target,
            metadata.HasDarwinId,
            metadata.HasAppUserModelId,
            pathExists,
            isReadyFixedDrive);
    }

    internal static string[] AppRoots()
        => new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
        }
        .Where(Directory.Exists)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    static void ReadRegisteredApps(List<AppCatalogCandidate> candidates)
    {
        var knownTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var existing in candidates)
        {
            if (existing.Source == AppCandidateSource.Shortcut
                && !LauncherSelection.IsLocalPathBroken(existing.TargetPath, existing.HasDarwinId, existing.HasAppUserModelId)
                && !string.IsNullOrWhiteSpace(existing.TargetPath))
            {
                knownTargets.Add(existing.TargetPath);
            }
            else if (existing.Source != AppCandidateSource.Shortcut && !string.IsNullOrWhiteSpace(existing.Hit.Path))
            {
                knownTargets.Add(existing.Hit.Path);
            }
        }
        // App Paths also covers installations without Start-menu shortcuts. Read both
        // registry views: an x64 launcher must not miss a 32-bit registered program.
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var registry = RegistryKey.OpenBaseKey(hive, view);
                    using var paths = registry.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
                    if (paths is null)
                    {
                        continue;
                    }
                    foreach (string name in paths.GetSubKeyNames())
                    {
                        try
                        {
                            using var entry = paths.OpenSubKey(name);
                            string? rawTarget = entry?.GetValue(null) as string;
                            string? searchPaths = entry?.GetValue("Path") as string;
                            if (!TryParseAppPathEntry(rawTarget, searchPaths, out string target))
                            {
                                continue;
                            }
                            if (!knownTargets.Add(target))
                            {
                                continue;
                            }
                            string? title = FileVersionInfo.GetVersionInfo(target).FileDescription;
                            if (string.IsNullOrWhiteSpace(title))
                            {
                                title = Path.GetFileNameWithoutExtension(target);
                            }
                            title = title.Trim();
                            if (IsAuxiliaryAppPath(name, target, title))
                            {
                                continue;
                            }
                            candidates.Add(new AppCatalogCandidate(
                                new Hit(title, target, "Apps", AppPreviews.Registered, HitKinds.App),
                                AppCandidateSource.Registered,
                                target));
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
                        {
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                }
            }
        }
    }

    static void ReadShellApps(List<AppCatalogCandidate> candidates)
    {
        object? shell = null;
        object? folder = null;
        object? items = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!);
            folder = ((dynamic)shell!).NameSpace("shell:AppsFolder");
            if (folder is null)
            {
                return;
            }
            items = ((dynamic)folder).Items();
            int count = ((dynamic)items).Count;
            for (int i = 0; i < count; i++)
            {
                object? item = null;
                try
                {
                    item = ((dynamic)items).Item(i);
                    string name = ((dynamic)item!).Name;
                    string path = ((dynamic)item).Path;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path))
                    {
                        continue;
                    }
                    path = path.Trim();
                    if (LauncherSelection.IsShellAppsFolderSpecialPath(path))
                    {
                        if (!path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                        {
                            path = "shell:AppsFolder\\" + path;
                        }
                    }
                    else
                    {
                        string normalized = LauncherSelection.NormalizeExecutablePath(path) ?? path;
                        if (LauncherSelection.IsLocalPathBroken(normalized))
                        {
                            continue;
                        }
                        path = normalized;
                    }
                    candidates.Add(new AppCatalogCandidate(
                        new Hit(name, path, "Apps", AppPreviews.Store, HitKinds.App),
                        AppCandidateSource.Shell,
                        path));
                }
                catch (Exception)
                {
                    // Skip one unreadable AppsFolder entry (late-bound COM can raise
                    // any type); the rest of the catalogue is still published.
                }
                finally
                {
                    if (item is not null && Marshal.IsComObject(item))
                    {
                        Marshal.ReleaseComObject(item);
                    }
                }
            }
        }
        catch (Exception)
        {
            // AppsFolder is an optional source; Start-menu and App Paths entries
            // remain available when shell automation is missing or broken.
        }
        finally
        {
            foreach (object? value in new[] { items, folder, shell })
            {
                if (value is not null && Marshal.IsComObject(value))
                {
                    Marshal.ReleaseComObject(value);
                }
            }
        }
    }

    // Child applications must not inherit Scout's replaceable installation as
    // their current directory; a long-lived child can otherwise lock upgrades.
    internal static ProcessStartInfo OpenInfo(string path)
        => new(path)
        {
            UseShellExecute = true,
            WorkingDirectory = NeutralWorkingDirectory()
        };

    internal static void Open(string path) => Start(OpenInfo(path))?.Dispose();

    /// <summary>Selects a file or folder in its parent folder. A drive root has no
    /// parent, so it is opened instead.</summary>
    internal static void Reveal(string path)
    {
        bool folder = Directory.Exists(path);
        if (folder && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) is null)
        {
            Open(path);
            return;
        }
        if (!folder && !File.Exists(path))
        {
            throw new FileNotFoundException(UiText.Get(UiStrings.FileGoneUpdateIndex), path);
        }
        var info = OpenInfo("explorer.exe");
        info.Arguments = "/select,\"" + path + "\"";
        Start(info)?.Dispose();
    }

    /// <summary>Starts a program or shortcut with the elevation prompt. Declining the
    /// prompt is the user's answer, not an error: returns false.</summary>
    internal static bool RunAsAdministrator(string path)
    {
        var info = OpenInfo(path);
        info.Verb = "runas";
        try
        {
            Start(info)?.Dispose();
            return true;
        }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            return false;
        }
    }

    /// <summary>True for a program Windows can start elevated: an .exe, or a shortcut to one.
    /// Store apps and shortcuts to documents or URIs have no elevated form.</summary>
    internal static bool CanRunAsAdministrator(string path)
    {
        string extension = Path.GetExtension(path);
        if (extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return File.Exists(path);
        }
        return extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
            && ShortcutMetadata.CachedTarget(path) is { Length: > 0 } target
            && Path.GetExtension(target).Equals(".exe", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Windows' own "Open with" chooser. It is modal for the calling thread, so it
    /// runs on its own STA thread and Scout's window stays responsive.</summary>
    internal static void OpenWith(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(UiText.Get(UiStrings.FileGoneUpdateIndex), path);
        }
        var thread = new Thread(() =>
        {
            var info = new OpenAsInfo { File = path, Flags = OpenAsAllowRegistration | OpenAsRegisterExtension | OpenAsExecute };
            _ = SHOpenWithDialog(IntPtr.Zero, ref info);
        }) { IsBackground = true, Name = "Scout open with" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>Windows' property sheet for a file or folder. The shell shows it modelessly on its own thread.</summary>
    internal static void ShowProperties(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            throw new FileNotFoundException(UiText.Get(UiStrings.FileGoneUpdateIndex), path);
        }
        if (!SHObjectProperties(IntPtr.Zero, ObjectPropertiesFilePath, path, null))
        {
            throw new InvalidOperationException(UiText.Get(UiStrings.PropertiesUnavailable));
        }
    }

    const int OpenAsAllowRegistration = 0x1, OpenAsRegisterExtension = 0x2, OpenAsExecute = 0x4;
    const uint ObjectPropertiesFilePath = 0x2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct OpenAsInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string File;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Class;
        public int Flags;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHOpenWithDialog(IntPtr owner, ref OpenAsInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SHObjectProperties(IntPtr owner, uint type, string name, string? page);

    /// <summary>
    /// Single start point for external programs, documents, folders and URIs.
    /// Scout's own workers are started by their owners and documented there.
    /// </summary>
    internal static Process? Start(ProcessStartInfo info)
    {
        info.WorkingDirectory = ExternalWorkingDirectory(info.WorkingDirectory);
        return Process.Start(info);
    }

    /// <summary>
    /// Keeps a caller's explicit directory unless it is empty, relative or inside
    /// the installation folder, which an update must be able to replace.
    /// </summary>
    internal static string ExternalWorkingDirectory(string? requested)
    {
        bool usable = !string.IsNullOrWhiteSpace(requested)
            && Path.IsPathFullyQualified(requested)
            && !IsInside(requested, AppContext.BaseDirectory);
        return usable ? requested! : NeutralWorkingDirectory();
    }

    internal static string NeutralWorkingDirectory()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrEmpty(profile) ? Environment.SystemDirectory : profile;
    }

    static bool IsInside(string path, string folder)
    {
        string candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar;
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}
