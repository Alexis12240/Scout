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
        string installer=Path.Combine(AppContext.BaseDirectory,"ntfs-service","Scout.Ntfs.Service.exe");
        if(!File.Exists(installer))throw new FileNotFoundException("Falta el componente NTFS del instalador.");
        var start=new ProcessStartInfo(installer){UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden};
        start.ArgumentList.Add(remove?"--remove":"--install");start.ArgumentList.Add(WindowsIdentity.GetCurrent().User!.Value);
        using var process=Process.Start(start)??throw new IOException("No se pudo iniciar la instalación NTFS.");
        await process.WaitForExitAsync(token).ConfigureAwait(false);return process.ExitCode;
    }
    internal static int? TryRun(string[] args)
    {
        if(args is not ["--install-ntfs"] and not ["--remove-ntfs"])return null;
        try{return Task.Run(()=>Run(args[0]=="--remove-ntfs",CancellationToken.None)).GetAwaiter().GetResult();}
        catch(Win32Exception error) when(error.NativeErrorCode==1223){return 1223;}
        catch{return 1;}
    }
}
