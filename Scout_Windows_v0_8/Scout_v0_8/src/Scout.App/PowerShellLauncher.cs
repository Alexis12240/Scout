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
        Process.Start(new ProcessStartInfo(exe){UseShellExecute=true,WorkingDirectory=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)});
    }
    internal static bool IsShell(string path)
    {
        var target=ShortcutMetadata.Read(path).Target;var file=Path.GetFileName(target);
        return file.Equals("pwsh.exe",StringComparison.OrdinalIgnoreCase)||file.Equals("powershell.exe",StringComparison.OrdinalIgnoreCase)||file.Equals("wt.exe",StringComparison.OrdinalIgnoreCase);
    }
}
