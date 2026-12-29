using System.Diagnostics;
namespace Scout.Core;

public sealed record StorageCleanupCandidate(string Path,long Bytes,long Stamp,string Identity);
public sealed record StorageCleanupReview(IReadOnlyList<StorageCleanupCandidate> Files,int Skipped,bool Limited);

/// <summary>Metadata-only review and revalidation. This class never deletes.
/// Roots come from the host, never from search text or a serialized review.</summary>
public sealed class StorageCleanupPolicy
{
    readonly string[] allowed,protectedPaths;
    static readonly HashSet<string> protectedExtensions=new(StringComparer.OrdinalIgnoreCase)
    {".exe",".dll",".sys",".msi",".msix",".com",".bat",".cmd",".ps1",".py",".js",".ts",".json",".yaml",".yml",".toml",".ini",".config",".gguf",".ggml",".bin",".onnx",".pt",".pth",".safetensors",".db",".sqlite",".sqlite3",".wal",".shm",".key",".pem",".pfx"};
    public StorageCleanupPolicy(IEnumerable<string> allowedRoots,IEnumerable<string> protectedRoots)
    {
        allowed=allowedRoots.Where(Path.IsPathFullyQualified).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        protectedPaths=protectedRoots.Where(Path.IsPathFullyQualified).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    static bool Inside(string path,string root)=>path.Equals(root,StringComparison.OrdinalIgnoreCase)||path.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    bool Permitted(string path)
    {
        if(!OperatingSystem.IsWindows()||!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\",StringComparison.Ordinal)||path.IndexOf(':',2)>=0)return false;
        if(!allowed.Any(root=>Inside(path,root))||allowed.Any(root=>path.Equals(root,StringComparison.OrdinalIgnoreCase))||protectedPaths.Any(root=>Inside(path,root)))return false;
        if(protectedExtensions.Contains(Path.GetExtension(path))||path.EndsWith("-wal",StringComparison.OrdinalIgnoreCase)||path.EndsWith("-shm",StringComparison.OrdinalIgnoreCase))return false;
        if(path.Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar).Any(part=>part.StartsWith('.')||part.StartsWith("Scout",StringComparison.OrdinalIgnoreCase)))return false;
        try
        {
            if(new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed)return false;
            for(string? ancestor=path;ancestor is not null;ancestor=Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(ancestor)))
                if((File.GetAttributes(ancestor)&FileAttributes.ReparsePoint)!=0)return false;
            return true;
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException){return false;}
    }
    public StorageCleanupCandidate? Capture(string path)
    {
        try
        {
            path=Path.GetFullPath(path);if(!Permitted(path))return null;
            var info=new FileInfo(path);if(!info.Exists||(info.Attributes&(FileAttributes.Directory|FileAttributes.ReadOnly|FileAttributes.System))!=0)return null;
            var id=FileIdentity.Read(path);if(id is null||id.Bytes!=info.Length)return null;
            return new(path,id.Bytes,id.Stamp,id.Volume+":"+id.NativeId+":"+id.Created);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException){return null;}
    }
    public bool Unchanged(StorageCleanupCandidate candidate)=>Capture(candidate.Path)==candidate;
    public StorageCleanupReview Review(IEnumerable<string> paths,CancellationToken token)
    {
        var files=new List<StorageCleanupCandidate>();int skipped=0;bool limited=false;
        foreach(string path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();if(files.Count>=500){limited=true;break;}
            if(Capture(path) is {} file)files.Add(file);else skipped++;
        }
        return new(files.OrderByDescending(f=>f.Bytes).ToArray(),skipped,limited);
    }
    public StorageCleanupReview TemporaryFiles(string root,DateTime now,CancellationToken token)
    {
        root=Path.GetFullPath(root);if(!allowed.Any(a=>root.Equals(a,StringComparison.OrdinalIgnoreCase)))return new([],0,false);
        try{for(string? ancestor=root;ancestor is not null;ancestor=Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(ancestor)))if((File.GetAttributes(ancestor)&FileAttributes.ReparsePoint)!=0)return new([],1,false);}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){return new([],1,false);}
        var pending=new Queue<string>();pending.Enqueue(root);var found=new List<string>();int seen=0,skipped=0;bool limited=false;var clock=Stopwatch.StartNew();
        while(pending.Count>0&&!limited)
        {
            token.ThrowIfCancellationRequested();string directory=pending.Dequeue();
            try
            {
                // Never traverse a link, including the selected temp root.
                if((File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0){skipped++;continue;}
                foreach(var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();if(++seen>20_000||clock.Elapsed>TimeSpan.FromSeconds(4)||found.Count>=500){limited=true;break;}
                    if((entry.Attributes&(FileAttributes.ReparsePoint|FileAttributes.System))!=0||entry.Name.StartsWith('.')||entry.Name.StartsWith("Scout",StringComparison.OrdinalIgnoreCase)){skipped++;continue;}
                    if((entry.Attributes&FileAttributes.Directory)!=0){pending.Enqueue(entry.FullName);continue;}
                    if(entry.LastWriteTimeUtc<=now.ToUniversalTime().AddDays(-7))found.Add(entry.FullName);
                }
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){skipped++;}
        }
        var review=Review(found,token);return review with{Skipped=review.Skipped+skipped,Limited=review.Limited||limited};
    }
}
