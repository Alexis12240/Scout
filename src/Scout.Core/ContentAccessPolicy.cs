using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Scout.Core;

public sealed record ContentAccessDecision(bool Allowed,string Reason);

// Single-user local policy. A cache scope or hash never grants access to a path.
public sealed class ContentAccessPolicy
{
    readonly string[] roots, exclusions;
    public ContentAccessPolicy(IEnumerable<string> roots,IEnumerable<string>? exclusions=null)
    {
        this.roots=roots.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        this.exclusions=(exclusions??[]).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    public static bool IsWithin(string path,string root)
        =>path.Equals(root,StringComparison.OrdinalIgnoreCase)||path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    public bool IsAllowed(string path)=>Check(path).Allowed;
    public ContentAccessDecision Check(string path)=>Check(path,out _);
    public ContentAccessDecision CheckDirectory(string path)=>CheckEntry(path,true,out _);
    // Query eligibility can compare identity on the same authorized handle.
    internal ContentAccessDecision Check(string path,out FileIdentity? observed)
        =>CheckEntry(path,false,out observed);
    ContentAccessDecision CheckEntry(string path,bool directory,out FileIdentity? observed)
    {
        observed=null;
        try
        {
            path=Path.GetFullPath(path);
            if(!roots.Any(r=>IsWithin(path,r)))return new(false,"outside_roots");
            if(exclusions.Any(r=>IsWithin(path,r)))return new(false,"excluded");
            // Check every ancestor, including a selected root that itself is a link.
            var cursor=Path.GetPathRoot(path)!;
            foreach(var segment in path[cursor.Length..].Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar))
            {
                if(segment.Length==0)continue;cursor=Path.Combine(cursor,segment);
                var attributes=File.GetAttributes(cursor);
                if((attributes&FileAttributes.ReparsePoint)!=0)return new(false,"reparse_point");
                if((attributes&(FileAttributes.Offline|(FileAttributes)0x400000|(FileAttributes)0x40000))!=0)return new(false,"not_hydrated");
            }
            if(Directory.Exists(path)!=directory)return new(false,directory?"not_directory":"not_file");
            if(OperatingSystem.IsWindows())
            {
                // Request ordinary read permission without reading any file bytes.
                using var handle=CreateFileW(path,1,7,IntPtr.Zero,3,directory?0x02300000u:0x00300000u,IntPtr.Zero);
                if(handle.IsInvalid)return new(false,"denied_or_unavailable");
                var final=new StringBuilder(32768);
                var length=GetFinalPathNameByHandleW(handle,final,(uint)final.Capacity,0);
                if(length==0||length>=final.Capacity)return new(false,"unresolved_handle");
                var resolved=final.ToString();
                if(resolved.StartsWith("\\\\?\\UNC\\",StringComparison.OrdinalIgnoreCase))resolved="\\\\"+resolved[8..];
                else if(resolved.StartsWith("\\\\?\\",StringComparison.Ordinal))resolved=resolved[4..];
                if(!resolved.Equals(path,StringComparison.OrdinalIgnoreCase))return new(false,"path_changed");
                observed=FileIdentity.Read(handle);
                if(observed is null)return new(false,"unresolved_identity");
            }
            else
            {
                if(directory){using var entries=Directory.EnumerateFileSystemEntries(path).GetEnumerator();entries.MoveNext();}
                else {using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);}
            }
            return new(true,"allowed");
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {return new(false,"denied_or_unavailable");}
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,uint sharing,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,StringBuilder path,uint length,uint flags);
}
