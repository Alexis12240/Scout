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
using Scout.Shell;

namespace Scout.Setup;

internal sealed class WindowsInstallationHost : IInstallationHost
{
    public Task<bool> IsInstallationInUseAsync(string destination, CancellationToken token)
    {
        // Delegate to LocalInstallationHost so every Process handle is disposed,
        // QueryFullProcessImageName filters by destination, session auxiliaries are
        // checked, and Restart Manager (RmGetList) catches any locked binary handles.
        return new LocalInstallationHost().IsInstallationInUseAsync(destination, token);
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
    internal sealed record ExistingPreferences(string Language, string Color, bool HasStartup, bool StartWithWindows);

    internal static ExistingPreferences ReadExistingPreferences()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                return new(null, "Violet", false, false);
            }

            NoLinks(SettingsPath);
            var root = JsonNode.Parse(File.ReadAllText(SettingsPath));
            string language = root?["UILanguage"]?.GetValue<string>();
            if (language is not ("es-MX" or "en-US"))
            {
                language = null;
            }

            string color = root?["BrandColor"]?.GetValue<string>()?.Replace("Shell", "", StringComparison.Ordinal) ?? "Violet";
            bool startWithWindows = root?["StartWithWindows"]?.GetValue<bool>() == true;
            return new(language, color, true, startWithWindows);
        }
        catch
        {
            return new(null, "Violet", false, false);
        }
    }

    internal static string ExistingColor()
    {
        try{NoLinks(SettingsPath);string value=JsonNode.Parse(File.ReadAllText(SettingsPath))?["BrandColor"]?.GetValue<string>();return value?.Replace("Shell","",StringComparison.Ordinal)??"Violet";}catch{return "Violet";}
    }
    internal static bool ExistingStartup()
    {try{NoLinks(SettingsPath);return JsonNode.Parse(File.ReadAllText(SettingsPath))?["StartWithWindows"]?.GetValue<bool>()==true;}catch{return false;}}
    internal static string ExistingLanguage()
    {try{NoLinks(SettingsPath);string language=JsonNode.Parse(File.ReadAllText(SettingsPath))?["UILanguage"]?.GetValue<string>();return language is "es-MX" or "en-US"?language:null;}catch{return null;}}
    internal static async Task ConfigureAsync(string destination,string color,bool shortcut,bool startWithWindows,bool ntfsAttempted,string uiLanguage="es-MX",bool languageChosen=false)
    {
        await SetupIntegrationOperations.RunAsync(()=>Task.Run(()=>
        {
            var known=new[]{Path.Combine(destination,"Scout.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Scout","Scout.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Scout.Native","Scout.exe")};
            ScoutWindowsStartup.Apply(startWithWindows,Path.Combine(destination,"Scout.exe"),
                ntfsAttempted:ntfsAttempted,recognizedExecutables:known,
                persist:()=>SetupPreferences.SaveSelection(SettingsPath,color,startWithWindows,ntfsAttempted,uiLanguage,languageChosen));
        }),shortcut?()=>CreateShortcutAsync(destination,ntfsAttempted):null);
        // Scout's own Start menu entry, independent of the desktop-shortcut choice.
        await StartMenuShortcut.CreateAsync(destination,ntfsAttempted);
    }
    internal static Task CreateShortcutAsync(string destination,bool ntfsAttempted,string desktopOverride=null)
    {
        // WScript.Shell's COM shortcut writer is hosted on an explicit STA. No
        // shell script, PowerShell, download or elevated process is involved.
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>
        {
            object shell=null,link=null;string temporary=null;Exception failure=null;
            try
            {
                string desktop=desktopOverride??Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),path=Path.Combine(desktop,"Scout.lnk");NoLinks(path);
                var type=Type.GetTypeFromProgID("WScript.Shell")??throw new SetupIntegrationException("Windows no ofrece el creador de accesos directos.","The Windows shortcut creator is unavailable.");
                shell=Activator.CreateInstance(type);dynamic writer=shell;bool existingOwned=false;
                // Reuse an equivalent shortcut. Preserve customized/unrelated
                // links and choose a free name only when no owned link exists.
                for(int attempt=1;File.Exists(path);attempt++)
                {
                    link=writer.CreateShortcut(path);dynamic previous=link;
                    existingOwned=ScoutStartupRegistration.IsOwnedCommand("\""+(string)previous.TargetPath+"\" "+(string)previous.Arguments,new[]{Path.Combine(destination,"Scout.exe")});
                    Marshal.FinalReleaseComObject(link);link=null;
                    if(existingOwned)break;
                    if(attempt>99)throw new SetupIntegrationException("No hay un nombre libre para el acceso directo.","No unused shortcut name is available.");path=Path.Combine(desktop,"Scout ("+(attempt+1)+").lnk");NoLinks(path);
                }
                if(!existingOwned)
                {
                temporary=Path.Combine(desktop,".scout-shortcut-"+Guid.NewGuid().ToString("N")+".lnk");NoLinks(temporary);
                link=writer.CreateShortcut(temporary);dynamic shortcut=link;
                shortcut.TargetPath=Path.Combine(destination,"Scout.exe");shortcut.Arguments=ntfsAttempted?"--ntfs-preparation-attempted":"";shortcut.WorkingDirectory=destination;shortcut.Description="Scout — búsqueda local";shortcut.IconLocation=Path.Combine(destination,"Scout.exe")+",0";shortcut.Save();File.Move(temporary,path,false);
                }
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
