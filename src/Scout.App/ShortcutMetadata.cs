using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
namespace Scout;
internal record ShortcutInfo(string Target,string Icon,int Index);
internal static class ShortcutMetadata
{
    static readonly ConcurrentDictionary<string,ShortcutInfo> cache=new(StringComparer.OrdinalIgnoreCase);
    internal static void Invalidate(string path)=>cache.TryRemove(path,out _);
    internal static ShortcutInfo? Cached(string path)=>cache.TryGetValue(path,out var info)?info:null;
    internal static void Clear()=>cache.Clear();
    internal static string CachedTarget(string path)=>cache.TryGetValue(path,out var info)?info.Target:path;
    internal static ShortcutInfo Read(string path)=>cache.GetOrAdd(path,Resolve);
    static ShortcutInfo Resolve(string path)
    {
        if(!Path.GetExtension(path).Equals(".lnk",StringComparison.OrdinalIgnoreCase))return new(path,path,0);
        object? shell=null,link=null;
        try
        {
            shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
            dynamic automation=shell!;link=automation.CreateShortcut(path);dynamic shortcut=link;
            string target=shortcut.TargetPath;string location=shortcut.IconLocation;var comma=location.LastIndexOf(',');int index=0;
            if(comma>=0 && int.TryParse(location[(comma+1)..],out index))location=location[..comma];
            location=Environment.ExpandEnvironmentVariables(location.Trim().Trim('"'));
            return new(target,File.Exists(location)?location:target,index);
        }
        catch{return new(path,path,0);}
        finally{if(link is not null)Marshal.ReleaseComObject(link);if(shell is not null)Marshal.ReleaseComObject(shell);}
    }
}
