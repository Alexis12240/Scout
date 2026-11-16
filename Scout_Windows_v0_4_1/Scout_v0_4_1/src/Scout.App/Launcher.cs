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
        return hits.OrderBy(h=>h.Path.Length).DistinctBy(h => h.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }
    internal static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    internal static void Reveal(string path)
    {
        if (Directory.Exists(path)) { Open(path); return; }
        if (!File.Exists(path)) throw new FileNotFoundException("El archivo ya no existe. Actualiza el índice.",path);
        var info = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
        info.Arguments = "/select,\"" + path + "\"";
        Process.Start(info);
    }
}
