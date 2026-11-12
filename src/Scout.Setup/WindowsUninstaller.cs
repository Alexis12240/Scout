using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;
using Scout.Setup.Core;
using Scout.Shell;

namespace Scout.Setup;

internal static class WindowsUninstaller
{
    const string Key=@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Scout";
    static bool Same(string a,string b)=>a is not null&&b is not null&&string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),StringComparison.OrdinalIgnoreCase);
    internal static void Register(string destination,string version)
    {
        destination=WindowsIntegration.ValidateDestination(destination);
        _=TransactionalInstaller.InstalledIdentity(destination);
        string executable=Path.Combine(destination,"uninstall","Scout.Setup.exe");
        NoLinks(executable);
        if(!File.Exists(executable))throw new IOException("El paquete no incluye el desinstalador. Repara con un paquete completo.");
        using var existing=Registry.CurrentUser.OpenSubKey(Key);
        if(existing is not null&&!Same(existing.GetValue("InstallLocation") as string,destination))
            throw new IOException("La entrada de desinstalación Scout pertenece a otra ubicación y se ha conservado.");
        using var registration=Registry.CurrentUser.CreateSubKey(Key);
        registration.SetValue("DisplayName","Scout");registration.SetValue("DisplayVersion",version);
        registration.SetValue("Publisher","Scout");registration.SetValue("InstallLocation",destination);
        registration.SetValue("DisplayIcon",Path.Combine(destination,"Scout.exe")+",0");
        registration.SetValue("UninstallString","\""+executable+"\" --uninstall \""+destination+"\"");
        registration.SetValue("NoModify",1,RegistryValueKind.DWord);registration.SetValue("NoRepair",1,RegistryValueKind.DWord);
    }

    internal static int Run(string[] args)
    {
        bool english=CultureInfo.CurrentUICulture.TwoLetterISOLanguageName=="en";
        string Tr(string es,string en)=>english?en:es;
        string title=Tr("Scout — Desinstalar","Scout — Uninstall");
        string outcome="NotCompleted";
        string recoveryDirectory=null;
        try
        {
            if(args.Length is not (2 or 4)||args[0]!="--uninstall"||(args.Length==4&&args[2]!="--detached"))throw new ArgumentException("Argumentos de desinstalación inválidos.");
            if(args.Length==4)
            {
                string current=Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),name=Path.GetFileName(current);
                if(!Same(Path.GetDirectoryName(current),Path.GetTempPath())||!name.StartsWith("Scout-Uninstall-",StringComparison.Ordinal)||!Guid.TryParseExact(name["Scout-Uninstall-".Length..],"N",out _))
                    throw new IOException("La copia temporal de recuperación no está en su ubicación esperada.");
                NoLinks(current);recoveryDirectory=current;
            }
            string destination=WindowsIntegration.ValidateDestination(args[1]);
            string identity=TransactionalInstaller.InstalledIdentity(destination);
            if(args.Length==2&&WindowsIntegration.Within(AppContext.BaseDirectory,destination))
            {
                // Run a verified copy outside the installation so Windows can
                // release its own executable and runtime before deleting them.
                string source=Path.Combine(destination,"uninstall");
                if(!Same(AppContext.BaseDirectory,source))throw new IOException("El desinstalador no está en su ubicación administrada.");
                string temporary=Path.Combine(Path.GetTempPath(),"Scout-Uninstall-"+Guid.NewGuid().ToString("N"));
                identity=TransactionalInstaller.CopyUninstallerAsync(destination,temporary).GetAwaiter().GetResult();
                var start=new ProcessStartInfo(Path.Combine(temporary,"Scout.Setup.exe")){UseShellExecute=false,WorkingDirectory=temporary};
                foreach(string value in new[]{"--uninstall",destination,"--detached",identity})start.ArgumentList.Add(value);
                using var detached=Process.Start(start)??throw new IOException("No se pudo abrir el desinstalador temporal.");
                return 0;
            }
            if(args.Length==4&&(args[3]!=identity||WindowsIntegration.Within(AppContext.BaseDirectory,destination)))throw new IOException("La instalación cambió; vuelve a abrir su desinstalador.");
            if(MessageBox.Show(Tr("¿Desinstalar Scout de esta ubicación?\n\n","Uninstall Scout from this location?\n\n")+destination+"\n\n"+
                Tr("Se conservarán tu configuración, índices y modelos personales en la carpeta de datos. Los documentos originales no se modifican. El componente NTFS instalado por separado se conserva. Cierra Scout desde su bandeja antes de continuar.",
                "Your settings, indexes and personal models in the data folder will be preserved. Original documents will not be changed. The separately installed NTFS component is preserved. Exit Scout from its tray before continuing."),title,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes){outcome="Canceled";return 0;}
            using var ownership=WindowsIntegration.AcquireApplicationOwnership();
            // Preserve a resumable Windows entry if removal is interrupted after
            // the installed copy of the uninstaller has already been deleted.
            if(args.Length==4)
            {
                using var entry=Registry.CurrentUser.OpenSubKey(Key,true);
                if(entry is not null&&Same(entry.GetValue("InstallLocation") as string,destination))
                    entry.SetValue("UninstallString","\""+Path.Combine(AppContext.BaseDirectory,"Scout.Setup.exe")+"\" --uninstall \""+destination+"\" --detached "+identity);
            }
            // The synchronous entry point stays on STA for COM shortcut cleanup;
            // the filesystem operation has no dependency on a UI dispatcher.
            new TransactionalInstaller(new WindowsInstallationHost()).UninstallAsync(destination,identity).GetAwaiter().GetResult();
            RemoveIntegration(destination);
            outcome="Completed";
            string retained=args.Length==4?"\n\n"+Tr("Copia temporal de recuperación conservada (limpieza pendiente):\n","Temporary recovery copy retained (cleanup pending):\n")+AppContext.BaseDirectory:"";
            MessageBox.Show(Tr("Scout se desinstaló. Tus datos y modelos personales se conservaron.","Scout was uninstalled. Your personal data and models were preserved.")+retained,title,MessageBoxButton.OK,MessageBoxImage.Information);
            return 0;
        }
        catch(Exception error)
        {
            MessageBox.Show(Tr("No se completó la desinstalación. Se conservaron los archivos que no se pudieron verificar.\n\n","Uninstall did not complete. Files that could not be verified were preserved.\n\n")+error.Message,title,MessageBoxButton.OK,MessageBoxImage.Error);
            return 1;
        }
        finally
        {
            // Windows cannot remove the currently executing self-contained host.
            // Keep its recovery location explicit rather than launching a broad
            // shell cleanup or claiming that all temporary bytes were removed.
            if(recoveryDirectory is not null)
                try{File.WriteAllText(Path.Combine(recoveryDirectory,"uninstall-result.json"),System.Text.Json.JsonSerializer.Serialize(new{Product="Scout",Outcome=outcome,Destination=args[1],CleanupDeferred=true,TemporaryDirectory=recoveryDirectory,RecordedUtc=DateTimeOffset.UtcNow}));}
                catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }

    static void RemoveIntegration(string destination)
    {
        string executable=Path.Combine(destination,"Scout.exe");
        using(var run=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run",true))
            if(run?.GetValue("Scout") is string command&&ScoutStartupRegistration.IsOwnedCommand(command,new[]{executable}))run.DeleteValue("Scout",false);
        foreach(string directory in new[]{Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),Environment.GetFolderPath(Environment.SpecialFolder.Programs)})
        {
            NoLinks(directory);if(!Directory.Exists(directory))continue;
            // Only conventional Scout shortcuts are considered; custom arguments,
            // other applications and alternate profiles are left untouched.
            foreach(string path in Directory.EnumerateFiles(directory,"Scout*.lnk",SearchOption.TopDirectoryOnly))
            {
                NoLinks(path);object shell=null,link=null;
                try
                {
                    shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));dynamic writer=shell;link=writer.CreateShortcut(path);dynamic shortcut=link;
                    string target=shortcut.TargetPath,arguments=shortcut.Arguments;
                    if(ScoutStartupRegistration.IsOwnedCommand("\""+target+"\" "+arguments,new[]{executable}))File.Delete(path);
                }
                finally{if(link is not null&&Marshal.IsComObject(link))Marshal.FinalReleaseComObject(link);if(shell is not null&&Marshal.IsComObject(shell))Marshal.FinalReleaseComObject(shell);}
            }
        }
        using(var entry=Registry.CurrentUser.OpenSubKey(Key))
            if(entry is null||!Same(entry.GetValue("InstallLocation") as string,destination))return;
        Registry.CurrentUser.DeleteSubKey(Key,false);
    }
    static void NoLinks(string path)
    {
        for(string current=Path.GetFullPath(path);current is not null;current=Path.GetDirectoryName(current))
            if(new FileInfo(current).LinkTarget is not null||(File.Exists(current)||Directory.Exists(current))&&(File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("No se admite desinstalación mediante enlaces o reparse points.");
    }
}
