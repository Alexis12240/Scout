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
    internal static async Task RemoveAsync(string destination)
    {
        string owner=Path.Combine(ScoutKeyBridgeProtocol.DirectoryPath,"owner.json");
        if(!File.Exists(owner))return;
        using(var document=System.Text.Json.JsonDocument.Parse(File.ReadAllText(owner)))
        {
            string expected=Path.Combine(WindowsIntegration.ValidateDestination(destination),"Scout.exe");
            if(!string.Equals(document.RootElement.GetProperty("Client").GetString(),expected,StringComparison.OrdinalIgnoreCase))return;
        }
        if(!await RunAsync(ScoutKeyBridgeProtocol.Executable,"--remove",null).ConfigureAwait(false))throw new SetupIntegrationException("No se autorizo retirar la integracion de teclado; Scout se conserva.","Keyboard integration removal was not authorized; Scout is preserved.");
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
