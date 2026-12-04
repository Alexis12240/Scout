using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
using Scout.Shell;
namespace Scout.Setup;
internal static class WindowsKeyboardComponent
{
    internal static bool IsInstalledFor(string destination)
    {
        try
        {
            string owner = Path.Combine(ScoutKeyBridgeProtocol.DirectoryPath, "owner.json");
            if (!File.Exists(owner) || !File.Exists(ScoutKeyBridgeProtocol.Executable))
            {
                return false;
            }

            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(owner));
            string expected = Path.Combine(WindowsIntegration.ValidateDestination(destination), "Scout.exe");
            return document.RootElement.TryGetProperty("Client", out var client)
                && string.Equals(client.GetString(), expected, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or SetupIntegrationException)
        {
            return false;
        }
    }
    internal static async Task<bool> PrepareAsync(string destination)
    {
        destination=WindowsIntegration.ValidateDestination(destination);
        string component=Path.Combine(destination,"keyboard","Scout.KeyBridge.exe");
        if(!File.Exists(component))throw new SetupIntegrationException(UiStrings.SetupKeyboardComponentMissing);
        return await RunAsync(component,"--install-client",Path.Combine(destination,"Scout.exe")).ConfigureAwait(false);
    }
    internal static async Task<bool> RemoveAsync(string destination)
    {
        string owner = Path.Combine(ScoutKeyBridgeProtocol.DirectoryPath, "owner.json");
        if (!File.Exists(owner))
        {
            return true;
        }

        using (var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(owner)))
        {
            string expected = Path.Combine(WindowsIntegration.ValidateDestination(destination), "Scout.exe");
            if (!string.Equals(document.RootElement.GetProperty("Client").GetString(), expected, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (!File.Exists(ScoutKeyBridgeProtocol.Executable))
        {
            return false;
        }

        // Return false when UAC is canceled (Win32 1223) so WindowsUninstaller
        // can complete the non-elevated app removal and report keyboard pending.
        return await RunAsync(ScoutKeyBridgeProtocol.Executable, "--remove", null).ConfigureAwait(false);
    }
    static async Task<bool> RunAsync(string executable,string operation,string client)
    {
        var start=new ProcessStartInfo(executable){UseShellExecute=true,Verb="runas",WorkingDirectory=Path.GetDirectoryName(executable),WindowStyle=ProcessWindowStyle.Normal};
        start.ArgumentList.Add(operation);if(client is not null)start.ArgumentList.Add(client);
        Process process;
        try{process=await Task.Run(()=>Process.Start(start)??throw new IOException("No se pudo preparar la integracion de teclado de Scout.")).ConfigureAwait(false);}
        catch(Win32Exception error)when(error.NativeErrorCode==1223){return false;}
        using(process)
        {
            // Never terminate an elevated transaction when the setup window closes.
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            if(process.ExitCode!=0)throw new SetupIntegrationException(UiStrings.SetupKeyboardPendingCode,process.ExitCode);
        }
        return true;
    }
}
