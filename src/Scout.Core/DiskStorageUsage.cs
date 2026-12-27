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
        bool physical=footprint is null&&OperatingSystem.IsWindows();footprint??=LocalStorageFootprint.Read;
        var programsTask=Task.Run(InstalledPrograms,cancellation);
        var seenPaths=new System.Collections.Concurrent.ConcurrentDictionary<string,byte>(StringComparer.OrdinalIgnoreCase);
        var seenIds=new System.Collections.Concurrent.ConcurrentDictionary<string,byte>(StringComparer.Ordinal);
        var aggregateGate=new object();
        var values=new Dictionary<(string Root,string Key),(long Bytes,int Files)>();
        var largest=new Dictionary<string,PriorityQueue<DiskStorageFile,long>>();
        int visited=0,files=0,unreadable=0,links=0,online=0,unknownAllocation=0;int limitedFlag=0;
        long lastPublication=0;
        DiskStorageAnalysis Snapshot(IReadOnlyList<InstalledStorageProgram> programs)
        {
            lock(aggregateGate)
                return new(values.Select(p=>new DiskStorageCategory(p.Key.Key,p.Value.Bytes,p.Value.Files,p.Key.Root)).OrderByDescending(c=>c.Bytes).ToArray(),
                    programs,roots,Volatile.Read(ref files),Volatile.Read(ref unreadable),Volatile.Read(ref links),Volatile.Read(ref limitedFlag)!=0)
                {LargestFiles=largest.Values.SelectMany(q=>q.UnorderedItems.Select(p=>p.Element)).OrderByDescending(f=>f.Bytes).ToArray(),
                 OnlineOnlySkipped=Volatile.Read(ref online),AllocationUnavailable=Volatile.Read(ref unknownAllocation),MeasuresAllocation=physical};
        }
        void Publish()
        {
            if(partial is null)return;
            long now=watch.ElapsedMilliseconds;
            long prev=Volatile.Read(ref lastPublication);
            if(now-prev<250||Interlocked.CompareExchange(ref lastPublication,now,prev)!=prev)return;
            partial(Snapshot([]));
        }
        bool Admit()
        {
            cancellation.ThrowIfCancellationRequested();
            if(Volatile.Read(ref limitedFlag)!=0)return false;
            if(Interlocked.Increment(ref visited)>maxEntries||watch.Elapsed>=limit){Volatile.Write(ref limitedFlag,1);return false;}
            return true;
        }
        var queue=new System.Collections.Concurrent.ConcurrentQueue<string>();
        foreach(string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if(Volatile.Read(ref limitedFlag)!=0)break;
            try
            {
                bool linked=false;
                for(string? ancestor=Path.GetFullPath(root);ancestor is not null;ancestor=Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(ancestor)))
                    if(!LocalStorageFootprint.CanEnumerateDirectory(ancestor)){linked=true;break;}
                if(linked){Interlocked.Increment(ref links);continue;}
                queue.Enqueue(Path.GetFullPath(root));
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){Interlocked.Increment(ref unreadable);}
        }
        void ProcessDirectory(string directory)
        {
            if(!Admit())return;
            if(!seenPaths.TryAdd(directory,0))return;
            var localValues=new Dictionary<(string Root,string Key),(long Bytes,int Files)>();
            var localLargest=new List<DiskStorageFile>();
            try
            {
                foreach(var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                {
                    if(!Admit())break;
                    Publish();
                    try
                    {
                        var attrs=entry.Attributes;
                        if((attrs&FileAttributes.Directory)!=0)
                        {
                            if(((attrs&FileAttributes.ReparsePoint)!=0||LocalStorageFootprint.RecallRequired(attrs))&&!LocalStorageFootprint.CanEnumerateDirectory(entry.FullName))
                            {
                                if(LocalStorageFootprint.RecallRequired(attrs))Interlocked.Increment(ref online);else Interlocked.Increment(ref links);
                                continue;
                            }
                            queue.Enqueue(entry.FullName);continue;
                        }
                        if(!seenPaths.TryAdd(entry.FullName,0))continue;
                        var size=footprint(entry.FullName);
                        if(size is null){if((attrs&FileAttributes.ReparsePoint)!=0)Interlocked.Increment(ref links);else Interlocked.Increment(ref unknownAllocation);continue;}
                        if(size.OnlineOnly){Interlocked.Increment(ref online);continue;}
                        if(size.Identity is {} identity&&!seenIds.TryAdd(identity,0))continue;
                        string key=Category(entry.FullName,applicationRoots,scoutRoots);
                        var group=(Path.GetPathRoot(entry.FullName)??"",key);
                        var previous=localValues.GetValueOrDefault(group);
                        long bytes=size.AllocatedBytes;
                        localValues[group]=(previous.Bytes+bytes,previous.Files+1);
                        localLargest.Add(new(key,entry.FullName,bytes));
                        int count=Interlocked.Increment(ref files);
                        if(count%1000==0)progress?.Invoke(count);
                    }
                    catch(Exception error) when(error is IOException or UnauthorizedAccessException){Interlocked.Increment(ref unreadable);}
                }
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){Interlocked.Increment(ref unreadable);}
            if(localValues.Count>0)
            {
                lock(aggregateGate)
                {
                    foreach(var pair in localValues)
                    {
                        var prev=values.GetValueOrDefault(pair.Key);
                        values[pair.Key]=(prev.Bytes+pair.Value.Bytes,prev.Files+pair.Value.Files);
                    }
                    foreach(var file in localLargest)
                    {
                        if(!largest.TryGetValue(file.Category,out var top))largest[file.Category]=top=new();
                        top.Enqueue(file,file.Bytes);if(top.Count>6)top.Dequeue();
                    }
                }
            }
        }
        int workers=physical?Math.Clamp(Environment.ProcessorCount/2,2,4):1;
        if(workers==1)
        {
            while(queue.TryDequeue(out var directory)&&Volatile.Read(ref limitedFlag)==0)ProcessDirectory(directory);
        }
        else
        {
            int activeWorkers=0;
            var workerTasks=Enumerable.Range(0,workers).Select(_=>Task.Run(()=>
            {
                while(Volatile.Read(ref limitedFlag)==0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if(queue.TryDequeue(out var directory))
                    {
                        Interlocked.Increment(ref activeWorkers);
                        try{ProcessDirectory(directory);}
                        finally{Interlocked.Decrement(ref activeWorkers);}
                    }
                    else if(Volatile.Read(ref activeWorkers)==0&&queue.IsEmpty)
                    {
                        break;
                    }
                    else
                    {
                        Thread.Sleep(1);
                    }
                }
            },cancellation)).ToArray();
            try{Task.WaitAll(workerTasks,cancellation);}
            catch(AggregateException agg) when(agg.InnerExceptions.All(e=>e is OperationCanceledException)){throw new OperationCanceledException(cancellation);}
        }
        cancellation.ThrowIfCancellationRequested();
        IReadOnlyList<InstalledStorageProgram> programs;
        try{programs=programsTask.GetAwaiter().GetResult();}
        catch(OperationCanceledException){throw;}
        catch{programs=[];}
        return Snapshot(programs);
    }
}
