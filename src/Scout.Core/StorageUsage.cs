using System.Diagnostics;
using System.Globalization;
namespace Scout.Core;

public sealed record StorageBucket(string Name,string Location,long Bytes,int Files,int Unreadable,bool Shared=false)
{
    public string Key {get;init;}="Profile";
    public int SkippedLinks {get;init;}
    public bool Missing {get;init;}
}
public sealed record StorageIndexFile(string Name,string Path,long Bytes,string Role);
public sealed record StorageVolume(string Root,long? TotalBytes,long? FreeBytes,long ScoutBytes)
{
    public long? UsedBytes=>TotalBytes is {} total&&FreeBytes is {} free?Math.Max(0,total-free):null;
    public long AttributedBytes=>Math.Min(ScoutBytes,UsedBytes??0);
    public long? OtherBytes=>UsedBytes is {} used?used-AttributedBytes:null;
}
public sealed record StorageMeasurementLimits(int MaxEntries=100_000,TimeSpan? MaxDuration=null,int MaxIndexDetails=32);
public sealed record StorageSnapshot(IReadOnlyList<StorageBucket> Buckets,IReadOnlyList<StorageIndexFile>? IndexFiles=null)
{
    public IReadOnlyList<StorageVolume> Volumes {get;init;}=[];
    public DiskStorageAnalysis? General {get;init;}
    public bool LimitReached {get;init;}
    public int UnverifiedIdentities {get;init;}
    public long ExclusiveBytes=>Buckets.Where(x=>!x.Shared).Sum(x=>x.Bytes);
    public long SharedBytes=>Buckets.Where(x=>x.Shared).Sum(x=>x.Bytes);
    public bool Incomplete=>LimitReached||UnverifiedIdentities>0||Buckets.Any(x=>x.Unreadable>0||x.SkippedLinks>0);
}

/// <summary>Read-only logical sizes of known Scout locations. No drive traversal,
/// content reads, link traversal or deletion. Limits/cancellation apply between OS calls.</summary>
public static class StorageUsage
{
    public static string FormatBytes(long bytes)
    {
        string[] units=["B","KiB","MiB","GiB","TiB"];double value=Math.Max(0,bytes);int unit=0;
        while(value>=1024&&unit<units.Length-1){value/=1024;unit++;}
        return value.ToString(unit==0?"0":"0.0",CultureInfo.CurrentCulture)+" "+units[unit];
    }
    public static StorageSnapshot Measure(string application,string data,string? modelCache=null,CancellationToken cancellation=default,
        StorageMeasurementLimits? limits=null,IReadOnlyList<string>? externalFiles=null,string? nativeService=null)
    {
        cancellation.ThrowIfCancellationRequested();limits??=new();
        var duration=limits.MaxDuration??TimeSpan.FromSeconds(20);
        if(limits.MaxEntries<1||limits.MaxIndexDetails<0||duration<=TimeSpan.Zero)throw new ArgumentOutOfRangeException(nameof(limits));
        application=Path.GetFullPath(application);data=Path.GetFullPath(data);
        if(!string.IsNullOrWhiteSpace(modelCache))modelCache=Path.GetFullPath(modelCache);
        if(!string.IsNullOrWhiteSpace(nativeService))nativeService=Path.GetFullPath(nativeService);
        var comparer=OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal;
        var comparison=OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
        var buckets=new List<MutableBucket>();
        MutableBucket Add(string key,string name,string path,bool shared=false){var b=new MutableBucket(key,name,path,shared);buckets.Add(b);return b;}
        var app=Add("Application","Aplicación",application);
        var runtime=Add("Runtime","Entorno semántico · Python y dependencias",application+Environment.NewLine+Path.Combine(data,"semantic-runtime"));
        var indexes=Add("Indexes","Índices · bases de datos y archivos WAL",data);
        var models=Add("Models","Modelos locales",application+Environment.NewLine+Path.Combine(data,"models"));
        var cache=Add("Cache","Cachés · iconos y miniaturas",data);
        var profile=Add("Profile","Ajustes, registros y otros datos",data);
        var shared=string.IsNullOrWhiteSpace(modelCache)?null:Add("SharedModels","Caché del modelo en Hugging Face · compartida",modelCache,true);
        var native=string.IsNullOrWhiteSpace(nativeService)?null:Add("Native","Componente NTFS",nativeService);
        var extras=externalFiles?.Where(p=>!string.IsNullOrWhiteSpace(p)).Select(Path.GetFullPath).Distinct(comparer).Take(16).ToArray()??[];
        var external=extras.Length==0?null:Add("External","Archivos externos configurados",string.Join(Environment.NewLine,extras),true);
        var seenPaths=new HashSet<string>(comparer);var seenDirectories=new HashSet<string>(comparer);var seenIds=new HashSet<string>(StringComparer.Ordinal);
        var volumeBytes=new Dictionary<string,long>(comparer);var details=new PriorityQueue<StorageIndexFile,long>();
        var watch=Stopwatch.StartNew();int visited=0,unverified=0;bool limited=false;
        bool Admit(){cancellation.ThrowIfCancellationRequested();if(visited>=limits.MaxEntries||watch.Elapsed>=duration){limited=true;return false;}visited++;return true;}
        bool Inside(string path,string root)=>path.Equals(root,comparison)||path.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,comparison);
        void Volume(string path,long bytes=0){string? root=Path.GetPathRoot(path);if(root is not null)volumeBytes[root]=volumeBytes.GetValueOrDefault(root)+bytes;}
        bool NoLinkedAncestors(string path,MutableBucket fallback)
        {
            for(string? ancestor=path;ancestor is not null;ancestor=Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(ancestor)))
            {
                cancellation.ThrowIfCancellationRequested();
                try{if((File.GetAttributes(ancestor)&FileAttributes.ReparsePoint)!=0){fallback.SkippedLinks++;return false;}}
                catch(Exception ex) when(ex is FileNotFoundException or DirectoryNotFoundException){fallback.Missing=true;return false;}
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){fallback.Unreadable++;return false;}
            }
            return true;
        }
        MutableBucket Classify(string path)
        {
            if(Inside(path,data))
            {
                string first=Path.GetRelativePath(data,path).Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)[0].ToLowerInvariant();
                if(first=="semantic-runtime")return runtime;
                if(first is "models" or "model")return models;
                if(first is "icons" or "thumbnails" or "cache" or "webview2" or "webprofile" or "htmlpreviewprofile"||first.EndsWith(".webview2"))return cache;
                string name=Path.GetFileName(path).ToLowerInvariant();
                if(name.Contains(".sqlite")||name.EndsWith(".db")||name.EndsWith(".db-wal")||name.EndsWith(".db-shm"))return indexes;
                return profile;
            }
            if(shared is not null&&Inside(path,modelCache!))return shared;
            if(native is not null&&Inside(path,nativeService!))return native;
            if(Inside(path,application))
            {
                string relative=Path.GetRelativePath(application,path).Replace('\\','/').ToLowerInvariant();
                if(relative.EndsWith(".gguf")||relative.Contains("speech-models/")||relative.StartsWith("models/"))return models;
                if(relative.StartsWith("runtime/")||relative.StartsWith("runtimes/"))return runtime;
                return app;
            }
            return external??app;
        }
        void Count(FileInfo file,MutableBucket fallback)
        {
            try
            {
                if(!seenPaths.Add(file.FullName))return;
                var identity=FileIdentity.Read(file.FullName);
                if(identity is not null){if(!seenIds.Add(identity.Volume+":"+identity.NativeId))return;}
                else if(OperatingSystem.IsWindows())unverified++;
                long bytes=file.Length;var bucket=Classify(file.FullName);bucket.Bytes+=bytes;bucket.Files++;Volume(file.FullName,bytes);
                if(ReferenceEquals(bucket,indexes)&&limits.MaxIndexDetails>0)
                {
                    string name=file.Name.ToLowerInvariant();string role=name.EndsWith("-wal")?"Wal":name.EndsWith("-shm")?"Shm":name.StartsWith("semantic")?"Semantic":name.StartsWith("index")?"Index":"Database";
                    details.Enqueue(new(file.Name,file.FullName,bytes,role),bytes);
                    if(details.Count>limits.MaxIndexDetails)details.Dequeue();
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){fallback.Unreadable++;}
        }
        void Walk(string root,MutableBucket fallback,bool fileOnly=false)
        {
            Volume(root);if(limited||!NoLinkedAncestors(root,fallback))return;
            if(fileOnly){if(Admit())Count(new FileInfo(root),fallback);return;}
            var stack=new Stack<string>();stack.Push(root);
            while(stack.TryPop(out var directory)&&!limited)
            {
                if(!Admit())break;if(!seenDirectories.Add(directory))continue;
                try
                {
                    if((File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0){fallback.SkippedLinks++;continue;}
                    foreach(var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                    {
                        if(!Admit())break;
                        try
                        {
                            var bucket=Classify(entry.FullName);
                            if((entry.Attributes&FileAttributes.ReparsePoint)!=0){bucket.SkippedLinks++;continue;}
                            if((entry.Attributes&FileAttributes.Directory)!=0){stack.Push(entry.FullName);continue;}
                            Count((FileInfo)entry,bucket);
                        }
                        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){fallback.Unreadable++;}
                    }
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){fallback.Unreadable++;}
            }
        }
        Walk(data,profile);Walk(application,app);
        if(shared is not null)Walk(modelCache!,shared);
        if(native is not null)Walk(nativeService!,native);
        if(external is not null)foreach(string file in extras)Walk(file,external,true);
        var volumes=new List<StorageVolume>();
        foreach(var entry in volumeBytes)
        {
            cancellation.ThrowIfCancellationRequested();long? total=null,free=null;
            try{var drive=new DriveInfo(entry.Key);if(drive.IsReady){total=drive.TotalSize;free=Math.Clamp(drive.TotalFreeSpace,0,total.Value);}}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){}
            volumes.Add(new(entry.Key,total,free,entry.Value));
        }
        return new(buckets.Select(b=>new StorageBucket(b.Name,b.Path,b.Bytes,b.Files,b.Unreadable,b.Shared){Key=b.Key,SkippedLinks=b.SkippedLinks,Missing=b.Missing}).ToArray(),details.UnorderedItems.Select(x=>x.Element).OrderByDescending(x=>x.Bytes).ToArray())
        {Volumes=volumes.OrderBy(v=>v.Root,comparer).ToArray(),LimitReached=limited,UnverifiedIdentities=unverified};
    }
    public static string ModelCacheDirectory()
    {
        var hub=Environment.GetEnvironmentVariable("HF_HUB_CACHE");
        if(string.IsNullOrWhiteSpace(hub)){var home=Environment.GetEnvironmentVariable("HF_HOME");hub=!string.IsNullOrWhiteSpace(home)?Path.Combine(home,"hub"):Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".cache","huggingface","hub");}
        return Path.Combine(hub,"models--google--embeddinggemma-2");
    }
    sealed class MutableBucket(string key,string name,string path,bool shared)
    {public string Key=key,Name=name,Path=path;public bool Shared=shared,Missing;public long Bytes;public int Files,Unreadable,SkippedLinks;}
}
