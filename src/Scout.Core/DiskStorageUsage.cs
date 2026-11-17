using System.Diagnostics;
using Microsoft.Win32;

namespace Scout.Core;
public sealed record InstalledStorageProgram(string Name,string Publisher,string Version,string Location,long? ReportedBytes);
public sealed record DiskStorageCategory(string Key,long Bytes,int Files,string Root="");
public sealed record DiskStorageFile(string Category,string Path,long Bytes);
public sealed record DiskStorageAnalysis(IReadOnlyList<DiskStorageCategory> Categories,IReadOnlyList<InstalledStorageProgram> Programs,IReadOnlyList<string> Roots,int Files,int Unreadable,int SkippedLinks,bool Limited)
{public IReadOnlyList<DiskStorageFile> LargestFiles{get;init;}=[];public int OnlineOnlySkipped{get;init;}public int AllocationUnavailable{get;init;}public bool MeasuresAllocation{get;init;}}
public static class DiskStorageUsage
{
    public static IReadOnlyList<InstalledStorageProgram> InstalledPrograms()
    {
        if(!OperatingSystem.IsWindows())return [];
        var found=new Dictionary<string,InstalledStorageProgram>(StringComparer.OrdinalIgnoreCase);
        foreach(var hive in new[]{RegistryHive.LocalMachine,RegistryHive.CurrentUser})foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
        {
            try
            {
                using var root=RegistryKey.OpenBaseKey(hive,view);using var uninstall=root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                if(uninstall is null)continue;
                foreach(string child in uninstall.GetSubKeyNames())
                {
                    using var entry=uninstall.OpenSubKey(child);if(entry is null||entry.GetValue("SystemComponent") is int component&&component==1||entry.GetValue("ParentKeyName") is string)continue;
                    if(entry.GetValue("DisplayName") is not string name||string.IsNullOrWhiteSpace(name))continue;
                    long? bytes=entry.GetValue("EstimatedSize") is int kb&&kb>0?(long)(uint)kb*1024:null;
                    string publisher=entry.GetValue("Publisher") as string??"",version=entry.GetValue("DisplayVersion") as string??"",location=entry.GetValue("InstallLocation") as string??"";
                    found.TryAdd(name.Trim()+"|"+version+"|"+location,new(name.Trim(),publisher,version,location,bytes));
                }
            }
            catch(Exception error) when(error is UnauthorizedAccessException or System.Security.SecurityException or IOException){}
        }
        return found.Values.OrderByDescending(p=>p.ReportedBytes??-1).ThenBy(p=>p.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
    public static IReadOnlyList<string> DefaultRoots()
    {
        string home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots=new List<string>();
        foreach(string folder in new[]{"Downloads","Desktop","Documents","Pictures","Videos","Music"})roots.Add(Path.Combine(home,folder));
        roots.Add(ScoutSettings.DataDirectory);roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Scout"));
        roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        roots.Add(Path.Combine(Path.GetPathRoot(home)!,"Work"));roots.Add(Path.Combine(home,"AppData"));
        // Other top-level personal folders are included, without traversing the
        // Windows directory, other user profiles or remote/cloud reparse roots.
        try{roots.AddRange(Directory.EnumerateDirectories(home).Where(d=>!roots.Contains(d,StringComparer.OrdinalIgnoreCase)));}catch(UnauthorizedAccessException){}catch(IOException){}
        return roots.Where(p=>!string.IsNullOrWhiteSpace(p)&&Directory.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    public static string Category(string path,IReadOnlyList<string> applicationRoots,IReadOnlyList<string> scoutRoots)
    {
        bool Inside(string root)=>!string.IsNullOrWhiteSpace(root)&&(path.Equals(root,StringComparison.OrdinalIgnoreCase)||path.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase));
        if(scoutRoots.Any(Inside))return "Scout";
        if(applicationRoots.Any(Inside))return "Programs";
        string segments = path.Replace('/', '\\');
        if (segments.Contains("\\Cache\\", StringComparison.OrdinalIgnoreCase)
            || segments.Contains("\\Caches\\", StringComparison.OrdinalIgnoreCase))
        {
            return "Caches";
        }

        string extension = Path.GetExtension(path).ToLowerInvariant();
        return extension switch
        {
            ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".bmp" or ".tif" or ".tiff" or ".heic" or ".avif" or ".raw" => "Images",
            ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" or ".wmv" or ".m4v" or ".mpeg" or ".mpg" => "Video",
            ".mp3" or ".wav" or ".flac" or ".m4a" or ".ogg" or ".aac" or ".wma" or ".opus" => "Audio",
            ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".odt" or ".rtf" or ".txt" or ".epub" => "Documents",
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".iso" or ".bz2" or ".xz" => "Archives",
            ".cs" or ".cpp" or ".h" or ".py" or ".js" or ".ts" or ".ino" or ".rs" or ".json" or ".git" or ".gguf" or ".onnx" or ".safetensors" or ".bin" or ".m" or ".pt" or ".pth" or ".tflite" => "Development",
            ".csv" or ".mat" or ".h5" or ".hdf5" or ".npy" or ".npz" or ".parquet" or ".sqlite" or ".sqlite3" or ".db" or ".feather" or ".sav" or ".dta" => "Data",
            ".exe" or ".dll" or ".msi" or ".msix" => "Programs",
            // Known file extensions under \Temp\ keep their media/document/data category;
            // only unrecognized extensions (such as .tmp) fall back to Caches.
            _ => segments.Contains("\\Temp\\", StringComparison.OrdinalIgnoreCase) ? "Caches" : "OtherFiles"
        };
    }
    public static DiskStorageAnalysis Measure(IReadOnlyList<string> roots,IReadOnlyList<string> applicationRoots,IReadOnlyList<string> scoutRoots,
        CancellationToken cancellation=default,int maxEntries=200_000,TimeSpan? timeLimit=null,Action<int>? progress=null,Func<string,LocalStorageSize?>? footprint=null,Action<DiskStorageAnalysis>? partial=null)
    {
        if(maxEntries<1)throw new ArgumentOutOfRangeException(nameof(maxEntries));
        var watch=Stopwatch.StartNew();var limit=timeLimit??TimeSpan.FromSeconds(25);
        var seenPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var seenIds=new HashSet<string>();var values=new Dictionary<(string Root,string Key),(long Bytes,int Files)>();
        var largest=new Dictionary<string,PriorityQueue<DiskStorageFile,long>>();
        bool physical=footprint is null&&OperatingSystem.IsWindows();footprint??=LocalStorageFootprint.Read;
        int visited=0,files=0,unreadable=0,links=0,online=0,unknownAllocation=0;bool limited=false;
        long lastPublication=0;
        DiskStorageAnalysis Snapshot(IReadOnlyList<InstalledStorageProgram> programs)=>new(values.Select(p=>new DiskStorageCategory(p.Key.Key,p.Value.Bytes,p.Value.Files,p.Key.Root)).OrderByDescending(c=>c.Bytes).ToArray(),programs,roots,files,unreadable,links,limited)
        {LargestFiles=largest.Values.SelectMany(q=>q.UnorderedItems.Select(p=>p.Element)).OrderByDescending(f=>f.Bytes).ToArray(),OnlineOnlySkipped=online,AllocationUnavailable=unknownAllocation,MeasuresAllocation=physical};
        void Publish(){if(partial is null||watch.ElapsedMilliseconds-lastPublication<250)return;lastPublication=watch.ElapsedMilliseconds;partial(Snapshot([]));}
        bool Admit(){cancellation.ThrowIfCancellationRequested();if(visited++>=maxEntries||watch.Elapsed>=limit){limited=true;return false;}return true;}
        var queue=new Queue<string>();
        foreach(string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if(limited)break;
            try
            {
                bool linked=false;
                for(string? ancestor=Path.GetFullPath(root);ancestor is not null;ancestor=Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(ancestor)))
                    if(!LocalStorageFootprint.CanEnumerateDirectory(ancestor)){linked=true;break;}
                if(linked){links++;continue;}
                queue.Enqueue(Path.GetFullPath(root));
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){unreadable++;}
        }
        while(queue.TryDequeue(out var directory)&&!limited)
        {
                    if(!Admit())break;if(!seenPaths.Add(directory))continue;
                    try
                    {
                        foreach(var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                        {
                            if(!Admit())break;Publish();
                            try
                            {
                                if((entry.Attributes&FileAttributes.Directory)!=0){if(!LocalStorageFootprint.CanEnumerateDirectory(entry.FullName)){if(LocalStorageFootprint.RecallRequired(entry.Attributes))online++;else links++;continue;}queue.Enqueue(entry.FullName);continue;}
                                if(!seenPaths.Add(entry.FullName))continue;
                                var size=footprint(entry.FullName);if(size is null){if((entry.Attributes&FileAttributes.ReparsePoint)!=0)links++;else unknownAllocation++;continue;}if(size.OnlineOnly){online++;continue;}
                                if(size.Identity is {} identity&&!seenIds.Add(identity))continue;
                                string key=Category(entry.FullName,applicationRoots,scoutRoots);var group=(Path.GetPathRoot(entry.FullName)??"",key);var previous=values.GetValueOrDefault(group);long bytes=size.AllocatedBytes;
                                values[group]=(previous.Bytes+bytes,previous.Files+1);files++;
                                if(!largest.TryGetValue(key,out var top))largest[key]=top=new();top.Enqueue(new(key,entry.FullName,bytes),bytes);if(top.Count>6)top.Dequeue();
                                if(files%1000==0)progress?.Invoke(files);
                            }
                            catch(Exception error) when(error is IOException or UnauthorizedAccessException){unreadable++;}
                        }
                    }
                    catch(Exception error) when(error is IOException or UnauthorizedAccessException){unreadable++;}
        }
        cancellation.ThrowIfCancellationRequested();
        return Snapshot(InstalledPrograms());
    }
}
