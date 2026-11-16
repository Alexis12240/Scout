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
        return hits.DistinctBy(h => h.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }
    internal static List<Hit> Commands() => [
        new("Bloquear equipo","lock","Sistema","Bloquea tu sesión de Windows.","Sistema"),
        new("Apagar equipo","shutdown","Sistema","Solicita confirmación antes de apagar.","Sistema"),
        new("Reiniciar equipo","restart","Sistema","Solicita confirmación antes de reiniciar.","Sistema"),
        new("Abrir configuración","ms-settings:","Sistema","Configuración de Windows.","Sistema"),
        new("Administrador de tareas","taskmgr.exe","Sistema","Procesos y rendimiento.","Sistema"),
        new("Descargas",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads"),"Sistema","Abrir carpeta.","Carpeta"),
        new("Documentos",Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"Sistema","Abrir carpeta.","Carpeta")
    ];
    internal static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    internal static void Power(bool restart)
    {
        // No force-close flag and no positive timeout (which would imply force-closing).
        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe")) { UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add(restart ? "/r" : "/s"); info.ArgumentList.Add("/t"); info.ArgumentList.Add("0");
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
