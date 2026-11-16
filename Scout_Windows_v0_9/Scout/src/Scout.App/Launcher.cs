using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Scout.Core;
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
            try { foreach (var path in Directory.EnumerateFiles(root, "*.lnk", options)) hits.Add(new(Path.GetFileNameWithoutExtension(path),path,"Apps","Acceso del menú Inicio","App")); }
            catch (IOException) { }catch(UnauthorizedAccessException){}
        }
        // AppsFolder is Windows' own application catalogue, including Store apps.
        // Shell automation is isolated on an STA, never on the UI thread.
        var thread=new Thread(()=>ReadShellApps(hits)){IsBackground=true};thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
        var modern=PowerShellLauncher.Modern();
        if(modern is not null)
        {
            hits.RemoveAll(h=>h.Title.Contains("PowerShell",StringComparison.OrdinalIgnoreCase)&&ShortcutMetadata.Read(h.Path).Target.Equals(modern,StringComparison.OrdinalIgnoreCase));
            hits.Add(new("PowerShell 7",modern,"Apps","PowerShell moderno · carpeta personal","App"));
        }
        return hits.OrderBy(h=>Path.GetExtension(h.Path).Equals(".lnk",StringComparison.OrdinalIgnoreCase)?0:1).ThenBy(h=>h.Path.Length).DistinctBy(h => h.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }
    internal static string[] AppRoots()=>new[]{Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)}.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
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
                    hits.Add(new(name,path,"Apps","Catálogo de aplicaciones de Windows","App"));
                }
                catch(Exception){}
                finally{if(item is not null&&Marshal.IsComObject(item))Marshal.ReleaseComObject(item);}
            }
        }
        catch(Exception){}
        finally{foreach(var value in new[]{items,folder,shell})if(value is not null&&Marshal.IsComObject(value))Marshal.ReleaseComObject(value);}
    }
    internal static void Open(string path)
    {
        var info=new ProcessStartInfo(path){UseShellExecute=true};
        if(!Queries.IsWeb(path)&&PowerShellLauncher.IsShell(path))info.WorkingDirectory=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Process.Start(info);
    }
    internal static void Reveal(string path)
    {
        if (Directory.Exists(path)) { Open(path); return; }
        if (!File.Exists(path)) throw new FileNotFoundException("El archivo ya no existe. Actualiza el índice.",path);
        var info = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
        info.Arguments = "/select,\"" + path + "\"";
        Process.Start(info);
    }
}
