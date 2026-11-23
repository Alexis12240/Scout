using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
namespace Scout;
internal static class PowerShellLauncher
{
    internal static string? Modern()
    {
        var candidates=new[]{
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"PowerShell","7","pwsh.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Microsoft","PowerShell","7","pwsh.exe")
        }.Concat((Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator).Where(p=>!string.IsNullOrWhiteSpace(p)&&Path.IsPathFullyQualified(p.Trim('"'))).Select(p=>Path.Combine(p.Trim('"'),"pwsh.exe")))
        .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Microsoft","WindowsApps","pwsh.exe"));
        return candidates.FirstOrDefault(p=>!p.Contains("preview",StringComparison.OrdinalIgnoreCase)&&File.Exists(p));
    }
    internal static void Open()
    {
        var exe=Modern()??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"WindowsPowerShell","v1.0","powershell.exe");
        Launcher.Open(exe);
    }
    /// <summary>Opens a terminal in a folder: Windows Terminal when it is installed,
    /// otherwise PowerShell started in that folder.</summary>
    internal static void OpenAt(string directory)
    {
        if(!Directory.Exists(directory))throw new DirectoryNotFoundException(directory);
        if(Scout.Core.WindowsSystemCommands.TryCreateLaunch("windows-terminal",Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),out var terminal)&&File.Exists(terminal!.FileName))
        {
            var info=Launcher.OpenInfo(terminal.FileName);info.ArgumentList.Add("-d");info.ArgumentList.Add(directory);
            Launcher.Start(info)?.Dispose();return;
        }
        var shell=Launcher.OpenInfo(Modern()??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"WindowsPowerShell","v1.0","powershell.exe"));
        shell.WorkingDirectory=directory;Launcher.Start(shell)?.Dispose();
    }
    internal static bool IsShell(string path)
    {
        var target=ShortcutMetadata.Read(path).Target;var file=Path.GetFileName(target);
        return file.Equals("pwsh.exe",StringComparison.OrdinalIgnoreCase)||file.Equals("powershell.exe",StringComparison.OrdinalIgnoreCase)||file.Equals("wt.exe",StringComparison.OrdinalIgnoreCase);
    }
}
