#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Scout.Setup;

/// <summary>Erases Scout's own data folder for "uninstall and erase my data".
/// Only the exact expected folder is accepted; links and junctions are removed as
/// links and never followed, so nothing outside the folder can be reached. Files
/// that cannot be deleted are reported and left in place.</summary>
internal static class ScoutDataEraser
{
    internal static string DefaultDataDirectory=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Scout");

    internal static long? Measure(string folder)
    {
        try
        {
            if(!Directory.Exists(folder)||IsLink(folder))return null;
            long total=0;var pending=new Stack<string>();pending.Push(folder);
            while(pending.Count>0)
            {
                string current=pending.Pop();
                foreach(string entry in Directory.EnumerateFileSystemEntries(current))
                {
                    if(IsLink(entry))continue;
                    if(Directory.Exists(entry))pending.Push(entry);else total+=new FileInfo(entry).Length;
                }
            }
            return total;
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){return null;}
    }

    /// <returns>Paths that could not be deleted (empty when everything was removed).</returns>
    internal static IReadOnlyList<string> Erase(string folder,string expected,IProgress<double>? progress=null)
    {
        string full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if(!string.Equals(full,Path.TrimEndingDirectorySeparator(Path.GetFullPath(expected)),StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Solo se puede borrar la carpeta de datos de Scout.");
        if(!Directory.Exists(full))return Array.Empty<string>();
        for(string? ancestor=full;ancestor is not null;ancestor=Path.GetDirectoryName(ancestor))
            if(Directory.Exists(ancestor)&&IsLink(ancestor))throw new UnauthorizedAccessException("La carpeta de datos está detrás de un enlace; no se borra.");
        var entries=new List<(string Path,bool Directory,bool Link)>();var pending=new Stack<string>();pending.Push(full);
        while(pending.Count>0)
        {
            string current=pending.Pop();
            foreach(string entry in Directory.EnumerateFileSystemEntries(current))
            {
                bool link=IsLink(entry),directory=Directory.Exists(entry);
                entries.Add((entry,directory,link));
                if(directory&&!link)pending.Push(entry);
            }
        }
        var failed=new List<string>();int done=0;
        // Files and links first, deepest folders last.
        foreach(var entry in entries.Where(e=>!e.Directory||e.Link).Concat(entries.Where(e=>e.Directory&&!e.Link).OrderByDescending(e=>e.Path.Length)))
        {
            try
            {
                if(entry.Directory)Directory.Delete(entry.Path,false);
                else{if(!entry.Link)File.SetAttributes(entry.Path,FileAttributes.Normal);File.Delete(entry.Path);}
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){failed.Add(entry.Path);}
            progress?.Report(++done/(double)Math.Max(1,entries.Count));
        }
        try{Directory.Delete(full,false);}catch(Exception error) when(error is IOException or UnauthorizedAccessException){if(failed.Count==0)failed.Add(full);}
        return failed;
    }
    static bool IsLink(string path)
    {
        try{return (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){return true;}
    }
}
