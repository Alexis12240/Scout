using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Scout.Core;
namespace Scout;
internal static class Launcher
{
    internal static List<Hit> Apps()
    {
        var hits = new List<Hit>();
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu) })
        {
            if (!Directory.Exists(root)) continue;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            try { foreach (var path in Directory.EnumerateFiles(root, "*.lnk", options)) hits.Add(new(Path.GetFileNameWithoutExtension(path),path,"Apps","Acceso del menú Inicio","App")); }
            catch (IOException) { }
        }
        var modern=PowerShellLauncher.Modern();
        if(modern is not null)
        {
            hits.RemoveAll(h=>h.Title.Contains("PowerShell",StringComparison.OrdinalIgnoreCase)&&ShortcutMetadata.Read(h.Path).Target.Equals(modern,StringComparison.OrdinalIgnoreCase));
            hits.Add(new("PowerShell 7",modern,"Apps","PowerShell moderno · carpeta personal","App"));
        }
        return hits.OrderBy(h=>h.Path.Length).DistinctBy(h => h.Title, StringComparer.OrdinalIgnoreCase).ToList();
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
