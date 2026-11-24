using System;
using System.Diagnostics;

/// <summary>Denies the current user read-data access to a file for the lifetime of the
/// scope. Access checks prove read permission from the security descriptor and never
/// open data, so an exclusive lock no longer simulates a read denial; this does.</summary>
static class ReadDenials
{
    internal static IDisposable? Apply(string path) => OperatingSystem.IsWindows() ? new ReadDenial(path) : null;
}
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
sealed class ReadDenial : IDisposable
{
    readonly string path, user;
    internal ReadDenial(string path)
    {
        this.path = path;
        user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
        Icacls("/deny", user + ":(RD)");
    }
    public void Dispose() => Icacls("/remove:d", user);
    void Icacls(params string[] arguments)
    {
        var start = new ProcessStartInfo("icacls.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(path);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var run = Process.Start(start)!;
        run.WaitForExit();
        if (run.ExitCode != 0) throw new InvalidOperationException("icacls " + string.Join(' ', arguments));
    }
}
