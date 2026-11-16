using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Scout.Core;
using Microsoft.Win32;
namespace Scout;
internal static class Launcher
{
    internal static List<Hit> Apps()
    {
        var hits = new List<Hit>();
        foreach (var root in AppRoots())
        {
            if (!Directory.Exists(root)) continue;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            try { foreach (var path in Directory.EnumerateFiles(root, "*.lnk", options)) hits.Add(new(Path.GetFileNameWithoutExtension(path),path,"Apps","Acceso del menú Inicio",HitKinds.App)); }
            catch (IOException) { }catch(UnauthorizedAccessException){}
        }
        // AppsFolder is Windows' own application catalogue, including Store apps.
        // Shell automation is isolated on an STA, never on the UI thread.
        var thread=new Thread(()=>ReadShellApps(hits)){IsBackground=true};thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
        ReadRegisteredApps(hits);
        var modern=PowerShellLauncher.Modern();
        if(modern is not null)
        {
            hits.RemoveAll(h=>h.Title.Contains("PowerShell",StringComparison.OrdinalIgnoreCase)&&ShortcutMetadata.Read(h.Path).Target.Equals(modern,StringComparison.OrdinalIgnoreCase));
            hits.Add(new("PowerShell 7",modern,"Apps","PowerShell moderno · carpeta personal",HitKinds.App));
        }
        return hits.OrderBy(h=>Path.GetExtension(h.Path).Equals(".lnk",StringComparison.OrdinalIgnoreCase)?0:1).ThenBy(h=>h.Path.Length).DistinctBy(h => h.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }
    internal static string[] AppRoots()=>new[]{Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)}.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    static void ReadRegisteredApps(List<Hit> hits)
    {
        // App Paths also covers installations without Start-menu shortcuts. Read both
        // registry views: an x64 launcher must not miss a 32-bit registered program.
        foreach(var hive in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine})
        foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
        {
            try
            {
                using var registry=RegistryKey.OpenBaseKey(hive,view);
                using var paths=registry.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
                if(paths is null)continue;
                foreach(var name in paths.GetSubKeyNames())
                {
                    try
                    {
                        using var entry=paths.OpenSubKey(name);
                        var target=Environment.ExpandEnvironmentVariables((entry?.GetValue(null) as string??"").Trim().Trim('"'));
                        if(!File.Exists(target)||!Path.GetExtension(target).Equals(".exe",StringComparison.OrdinalIgnoreCase))continue;
                        if(hits.Any(h=>h.Path.Equals(target,StringComparison.OrdinalIgnoreCase)))continue;
                        var title=FileVersionInfo.GetVersionInfo(target).FileDescription;
                        if(string.IsNullOrWhiteSpace(title))title=Path.GetFileNameWithoutExtension(target);
                        hits.Add(new(title,target,"Apps","Aplicación registrada en Windows",HitKinds.App));
                    }
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException){}
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
        }
    }
    static void ReadShellApps(List<Hit> hits)
    {
        object? shell=null,folder=null,items=null;
        try
        {
            shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!);
            folder=((dynamic)shell!).NameSpace("shell:AppsFolder");if(folder is null)return;
            items=((dynamic)folder).Items();int count=((dynamic)items).Count;
            for(int i=0;i<count;i++)
            {
                object? item=null;
                try
                {
                    item=((dynamic)items).Item(i);string name=((dynamic)item!).Name;
                    string path=((dynamic)item).Path;
                    if(string.IsNullOrWhiteSpace(name)||string.IsNullOrWhiteSpace(path))continue;
                    if(!File.Exists(path)&&!path.StartsWith("shell:",StringComparison.OrdinalIgnoreCase))path="shell:AppsFolder\\"+path;
                    hits.Add(new(name,path,"Apps","Catálogo de aplicaciones de Windows",HitKinds.App));
                }
                catch(Exception)
                {
                    // Skip one unreadable AppsFolder entry (late-bound COM can raise
                    // any type); the rest of the catalogue is still published.
                }
                finally{if(item is not null&&Marshal.IsComObject(item))Marshal.ReleaseComObject(item);}
            }
        }
        catch(Exception)
        {
            // AppsFolder is an optional source; Start-menu and App Paths entries
            // remain available when shell automation is missing or broken.
        }
        finally{foreach(var value in new[]{items,folder,shell})if(value is not null&&Marshal.IsComObject(value))Marshal.ReleaseComObject(value);}
    }
    // Child applications must not inherit Scout's replaceable installation as
    // their current directory; a long-lived child can otherwise lock upgrades.
    internal static ProcessStartInfo OpenInfo(string path)=>new(path)
        {UseShellExecute=true,WorkingDirectory=NeutralWorkingDirectory()};
    internal static void Open(string path)=>Start(OpenInfo(path))?.Dispose();
    internal static void Reveal(string path)
    {
        if (Directory.Exists(path)) { Open(path); return; }
        if (!File.Exists(path)) throw new FileNotFoundException("El archivo ya no existe. Actualiza el índice.",path);
        var info = OpenInfo("explorer.exe");
        info.Arguments = "/select,\"" + path + "\"";
        Start(info)?.Dispose();
    }

    /// <summary>
    /// Single start point for external programs, documents, folders and URIs.
    /// Scout's own workers are started by their owners and documented there.
    /// </summary>
    internal static Process? Start(ProcessStartInfo info)
    {
        info.WorkingDirectory = ExternalWorkingDirectory(info.WorkingDirectory);
        return Process.Start(info);
    }

    /// <summary>
    /// Keeps a caller's explicit directory unless it is empty, relative or inside
    /// the installation folder, which an update must be able to replace.
    /// </summary>
    internal static string ExternalWorkingDirectory(string? requested)
    {
        bool usable = !string.IsNullOrWhiteSpace(requested)
            && Path.IsPathFullyQualified(requested)
            && !IsInside(requested, AppContext.BaseDirectory);
        return usable ? requested! : NeutralWorkingDirectory();
    }

    internal static string NeutralWorkingDirectory()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrEmpty(profile) ? Environment.SystemDirectory : profile;
    }

    static bool IsInside(string path, string folder)
    {
        string candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar;
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}
