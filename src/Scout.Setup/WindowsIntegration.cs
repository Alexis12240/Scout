using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Scout.Setup.Core;

namespace Scout.Setup;

internal sealed class WindowsInstallationHost:IInstallationHost
{
    public async Task<bool> IsInstallationInUseAsync(string destination,CancellationToken token)
    {
        if(await Task.Run(()=>
        {
            foreach(var process in Process.GetProcessesByName("Scout"))
            using(process){token.ThrowIfCancellationRequested();return true;}
            return false;
        },token))return true;
        // Keep the core guard for every executable under the destination,
        // including model and media workers that may outlive Scout's UI.
        return await new LocalInstallationHost().IsInstallationInUseAsync(destination,token);
    }

}

internal static class WindowsIntegration
{
    internal static IDisposable AcquireApplicationOwnership()
    {
        var mutex=new Mutex(true,@"Local\Scout.Desktop.v01",out bool created);bool owned=created;
        try
        {
            if(!owned)try{owned=mutex.WaitOne(0);}catch(AbandonedMutexException){owned=true;}
            if(!owned)throw new SetupIntegrationException("Cierra Scout desde su bandeja antes de instalar o reparar. No se cerrará automáticamente ni se borrarán sus datos.","Exit Scout from its tray before installing or repairing. Scout will not be closed automatically and its data will not be deleted.");
            return new Ownership(mutex);
        }
        catch{mutex.Dispose();throw;}
    }
    sealed class Ownership(Mutex mutex):IDisposable
    {public void Dispose(){mutex.ReleaseMutex();mutex.Dispose();}}
    internal static string SettingsPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Scout","settings.json");
    internal static bool Within(string path,string root)
    {string full=Path.GetFullPath(path),prefix=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));return full.Equals(prefix,StringComparison.OrdinalIgnoreCase)||full.StartsWith(prefix+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);}
    internal static string ValidateDestination(string path)
    {
        string full=Path.GetFullPath(path);
        if(full.StartsWith(@"\\",StringComparison.Ordinal)||!Within(full,Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
            throw new SetupIntegrationException("Elige una carpeta local dedicada a Scout dentro de tu perfil de usuario. La interfaz no solicita privilegios de administrador para copiar la aplicación.","Choose a dedicated local Scout folder within your user profile. The interface does not request administrator privileges to copy the application.");
        if(Within(full,Path.GetDirectoryName(SettingsPath))||Within(SettingsPath,full))
            throw new SetupIntegrationException("La aplicación debe instalarse separada de la carpeta de datos de Scout.","Install the application separately from Scout's data folder.");
        return full;
    }
    internal static string ExistingColor()
    {
        try{NoLinks(SettingsPath);string value=JsonNode.Parse(File.ReadAllText(SettingsPath))?["BrandColor"]?.GetValue<string>();return value?.Replace("Shell","",StringComparison.Ordinal)??"Violet";}catch{return "Violet";}
    }
    internal static bool ExistingStartup()
    {try{NoLinks(SettingsPath);return JsonNode.Parse(File.ReadAllText(SettingsPath))?["StartWithWindows"]?.GetValue<bool>()==true;}catch{return false;}}
    static bool OwnedRunEntry(object value,string destination)
    {
        if(value is not string entry)return false;
        string executable;
        if(entry.StartsWith('"')){int close=entry.IndexOf('"',1);if(close<0)return false;executable=entry[1..close];}
        else executable=entry.Split(' ',2)[0];
        try
        {
            var candidates=new[]{destination,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Scout"),Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Scout.Native")};
            return candidates.Any(folder=>Path.GetFullPath(executable).Equals(Path.Combine(folder,"Scout.exe"),StringComparison.OrdinalIgnoreCase));
        }
        catch(ArgumentException){return false;}
    }
    internal static async Task ConfigureAsync(string destination,string color,bool shortcut,bool startWithWindows,bool ntfsAttempted)
    {
        bool created=false;
        await Task.Run(()=>
        {
            string data=Path.GetDirectoryName(SettingsPath);NoLinks(data);Directory.CreateDirectory(data);NoLinks(SettingsPath);
            if(!File.Exists(SettingsPath))
            {
                var settings=new JsonObject{["SemanticBackend"]="LlamaCpp",["IdentityVersion"]=1,["BrandShape"]="Scout",["BrandColor"]=color,["StartWithWindows"]=startWithWindows,["NtfsRuntimeAuthorizationAttempted"]=ntfsAttempted};
                string temporary=SettingsPath+".setup-"+Guid.NewGuid().ToString("N");
                try
                {
                    using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {JsonSerializer.Serialize(stream,settings);stream.Flush(true);}
                    // Never overwrite settings created by another Scout process.
                    File.Move(temporary,SettingsPath,false);created=true;
                }
                finally{if(File.Exists(temporary))File.Delete(temporary);}
            }
            bool auto=created&&startWithWindows;
            if(!created)
            {
                // Existing preferences are read, never replaced with installer choices.
                var saved=JsonNode.Parse(File.ReadAllText(SettingsPath));auto=saved?["StartWithWindows"]?.GetValue<bool>()==true;
            }
            using var run=Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            object previous=run.GetValue("Scout");
            if(auto)
            {
                if(previous is not null&&!OwnedRunEntry(previous,destination))throw new SetupIntegrationException("Se conservó una entrada de inicio personalizada llamada Scout. Configura el inicio automático desde Scout para cambiarla explícitamente.","A custom startup entry named Scout was preserved. Change startup explicitly from Scout to replace it.");
                run.SetValue("Scout","\""+Path.Combine(destination,"Scout.exe")+"\""+(ntfsAttempted?" --ntfs-preparation-attempted":""),RegistryValueKind.String);
            }
            else if(previous is not null&&OwnedRunEntry(previous,destination))run.DeleteValue("Scout",false);
        });
        if(shortcut)await CreateShortcutAsync(destination,ntfsAttempted);
    }
    static Task CreateShortcutAsync(string destination,bool ntfsAttempted)
    {
        // WScript.Shell's COM shortcut writer is hosted on an explicit STA. No
        // shell script, PowerShell, download or elevated process is involved.
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>
        {
            object shell=null,link=null;string temporary=null;Exception failure=null;
            try
            {
                string desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),path=Path.Combine(desktop,"Scout.lnk");NoLinks(path);
                // Never overwrite an existing shortcut, including a customized
                // or unrelated link named Scout. Publish a unique new link.
                for(int attempt=1;File.Exists(path);attempt++)
                {if(attempt>99)throw new SetupIntegrationException("No hay un nombre libre para el acceso directo.","No unused shortcut name is available.");path=Path.Combine(desktop,"Scout ("+(attempt+1)+").lnk");NoLinks(path);}
                temporary=Path.Combine(desktop,".scout-shortcut-"+Guid.NewGuid().ToString("N")+".lnk");NoLinks(temporary);
                var type=Type.GetTypeFromProgID("WScript.Shell")??throw new SetupIntegrationException("Windows no ofrece el creador de accesos directos.","The Windows shortcut creator is unavailable.");
                shell=Activator.CreateInstance(type);dynamic writer=shell;link=writer.CreateShortcut(temporary);dynamic shortcut=link;
                shortcut.TargetPath=Path.Combine(destination,"Scout.exe");shortcut.Arguments=ntfsAttempted?"--ntfs-preparation-attempted":"";shortcut.WorkingDirectory=destination;shortcut.Description="Scout — búsqueda local";shortcut.IconLocation=Path.Combine(destination,"Scout.exe")+",0";shortcut.Save();File.Move(temporary,path,false);
            }
            catch(Exception error){failure=error;}
            finally
            {
                try{if(link is not null&&Marshal.IsComObject(link))Marshal.FinalReleaseComObject(link);if(shell is not null&&Marshal.IsComObject(shell))Marshal.FinalReleaseComObject(shell);if(temporary is not null&&File.Exists(temporary))File.Delete(temporary);}
                catch(Exception error){failure??=error;}
            }
            if(failure is null)done.SetResult();else done.SetException(failure);
        }){IsBackground=true,Name="Scout shortcut setup"};thread.SetApartmentState(ApartmentState.STA);thread.Start();return done.Task;
    }
    internal static bool NtfsAuthorizationAttempted {get;private set;}
    internal static async Task<bool> PrepareNtfsAsync(string destination)
    {
        NtfsAuthorizationAttempted=false;
        string executable=Path.Combine(destination,"Scout.exe"),component=Path.Combine(destination,"ntfs-service","Scout.Ntfs.Service.exe");
        if(!File.Exists(executable)||!File.Exists(component))throw new SetupIntegrationException("Falta el componente NTFS en el paquete. Los archivos instalados se conservan; prepara un paquete completo para reparar esta parte.","The package is missing the NTFS component. Installed files are preserved; use a complete package to repair this component.");
        // Existing preferences belong to Scout. The setup does not read/modify/
        // replace them to record authorization, avoiding lost concurrent settings.
        var start=new ProcessStartInfo(executable){UseShellExecute=false,WorkingDirectory=destination,CreateNoWindow=true};start.ArgumentList.Add("--install-ntfs");
        using var process=await Task.Run(()=>Process.Start(start)??throw new SetupIntegrationException("No se pudo preparar el núcleo NTFS.","The NTFS component could not be prepared."));
        // Child Scout invokes UAC only for its service preparer. Never kill a
        // privileged transaction in the middle; closing the panel drains it.
        await process.WaitForExitAsync(CancellationToken.None);
        NtfsAuthorizationAttempted=process.ExitCode is 0 or 1223;
        if(NtfsAuthorizationAttempted)await WriteNtfsReceiptAsync(process.ExitCode==0);
        if(process.ExitCode==1223)return false;
        if(process.ExitCode!=0)throw new SetupIntegrationException("Preparación NTFS pendiente ("+process.ExitCode+").","NTFS preparation pending ("+process.ExitCode+").");
        return true;
    }
    static Task WriteNtfsReceiptAsync(bool prepared)=>Task.Run(()=>
    {
        string directory=Path.GetDirectoryName(SettingsPath),receipt=Path.Combine(directory,"ntfs-preparation.json");
        NoLinks(directory);Directory.CreateDirectory(directory);NoLinks(receipt);
        var value=new JsonObject{["SchemaVersion"]=1,["Product"]="Scout",["AuthorizationAttempted"]=true,["Outcome"]=prepared?"Prepared":"Declined"};
        string temporary=receipt+".setup-"+Guid.NewGuid().ToString("N");
        try
        {using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(stream,value);stream.Flush(true);}File.Move(temporary,receipt,true);}
        finally{if(File.Exists(temporary))File.Delete(temporary);}
    });
    internal static IReadOnlyList<SetupNotice> Requirements(string destination)
    {
        var result=new List<SetupNotice>();
        try
        {
            using var config=JsonDocument.Parse(File.ReadAllText(Path.Combine(destination,"Scout.runtimeconfig.json")));
            var options=config.RootElement.GetProperty("runtimeOptions");
            bool dependent=options.TryGetProperty("framework",out _)||options.TryGetProperty("frameworks",out _);
            if(dependent)
            {
                using var registry=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
                using var desktop=registry.OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App");
                if(desktop is null||!desktop.GetValueNames().Any(v=>v.StartsWith("10.",StringComparison.Ordinal)))result.Add(new("Falta .NET 10 Desktop Runtime x64: https://dotnet.microsoft.com/download/dotnet/10.0",".NET 10 Desktop Runtime x64 is missing: https://dotnet.microsoft.com/download/dotnet/10.0",true));
            }
        }
        catch(Exception error){result.Add(new("No se pudo comprobar el runtime de Scout: "+error.GetType().Name,"Scout runtime could not be checked: "+error.GetType().Name,true));}
        bool webview=false;
        foreach(var hive in new[]{RegistryHive.LocalMachine,RegistryHive.CurrentUser})
        foreach(var view in new[]{RegistryView.Registry32,RegistryView.Registry64})
        {
            using var registry=RegistryKey.OpenBaseKey(hive,view);
            using var clients=registry.OpenSubKey(@"SOFTWARE\Microsoft\EdgeUpdate\Clients");
            if(clients is null)continue;
            foreach(string name in clients.GetSubKeyNames())
            {using var client=clients.OpenSubKey(name);if((client?.GetValue("name") as string)?.Contains("WebView2",StringComparison.OrdinalIgnoreCase)==true&&Version.TryParse(client.GetValue("pv") as string,out var version)&&version.Major>0)webview=true;}
        }
        if(!webview)result.Add(new("WebView2 no detectado; el navegador integrado puede requerir preparación: https://developer.microsoft.com/microsoft-edge/webview2/","WebView2 was not detected; the integrated browser may require preparation: https://developer.microsoft.com/microsoft-edge/webview2/"));
        return result;
    }
    static void NoLinks(string path)
    {
        for(string current=Path.GetFullPath(path);!string.IsNullOrEmpty(current);current=Path.GetDirectoryName(current))
            {
                bool linked;
                try{linked=new FileInfo(current).LinkTarget is not null||new DirectoryInfo(current).LinkTarget is not null;}
                catch(FileNotFoundException){linked=false;}catch(DirectoryNotFoundException){linked=false;}
                if(linked||((File.Exists(current)||Directory.Exists(current))&&(File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0))throw new SetupIntegrationException("No se escriben preferencias o accesos directos a través de enlaces.","Preferences and shortcuts cannot be written through links.");
            }
    }
}
