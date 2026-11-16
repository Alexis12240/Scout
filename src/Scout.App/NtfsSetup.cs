using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace Scout;

internal static class NtfsSetup
{
    internal static async Task<int> Run(bool remove,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string installer=Path.Combine(AppContext.BaseDirectory,"ntfs-service","Scout.Ntfs.Service.exe");
        if(!File.Exists(installer))throw new FileNotFoundException("Falta el componente NTFS del instalador.");
        // Owned Scout worker: Scout's own elevated NTFS component, drained below
        // before returning. Not routed through Launcher: it must keep runas.
        var start=new ProcessStartInfo(installer){UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden};
        start.ArgumentList.Add(remove?"--remove":"--install");start.ArgumentList.Add(WindowsIdentity.GetCurrent().User!.Value);
        using var process=await Task.Run(()=>Process.Start(start)??throw new IOException(UiText.TranslateLabel("No se pudo iniciar la preparación NTFS."))).ConfigureAwait(false);
        // An elevated child may finish changing SCM after its caller is cancelled.
        // Drain it physically; never kill it halfway through preparing the component.
        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();return process.ExitCode;
    }
    internal static int? TryRun(string[] args)
    {
        if(args is not ["--install-ntfs"] and not ["--remove-ntfs"])return null;
        try{return Task.Run(()=>Run(args[0]=="--remove-ntfs",CancellationToken.None)).GetAwaiter().GetResult();}
        catch(Win32Exception error) when(error.NativeErrorCode==1223){return 1223;}
        catch{return 1;}
    }
}
