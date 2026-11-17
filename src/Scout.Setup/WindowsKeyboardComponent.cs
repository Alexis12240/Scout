using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Scout.Shell;
namespace Scout.Setup;
internal static class WindowsKeyboardComponent
{
    internal static async Task<bool> PrepareAsync(string destination)
    {
        destination=WindowsIntegration.ValidateDestination(destination);
        string component=Path.Combine(destination,"keyboard","Scout.KeyBridge.exe");
        if(!File.Exists(component))throw new SetupIntegrationException("El paquete de Scout no incluye su componente de teclado. Repara con un paquete completo.","The Scout package is missing its keyboard component. Repair with a complete package.");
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
            if(process.ExitCode!=0)throw new SetupIntegrationException("Integracion de teclado pendiente ("+process.ExitCode+").","Keyboard integration pending ("+process.ExitCode+").");
        }
        return true;
    }
}
