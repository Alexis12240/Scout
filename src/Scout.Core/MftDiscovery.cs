using System.ComponentModel;
using System.Diagnostics;

namespace Scout.Core;

/// <summary>Bounded initial discovery hints. Win32 reconciliation remains authoritative
/// for hard-link aliases, concurrent namespace changes, ACLs and pruning.</summary>
public static class MftDiscovery
{
    static readonly SemaphoreSlim discovery = new(1, 1);
    static readonly object serviceGate = new();
    static string? cachedServiceName;
    static uint cachedServicePid;
    static long cachedServiceTick;

    public static bool NeedsContinuation(string root, string cache)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }
        if (File.Exists(cache))
        {
            try
            {
                using var db = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = cache, Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly }.ToString());
                db.Open();
                using var command = db.CreateCommand();
                command.CommandText = "SELECT complete FROM discovery_cursor WHERE root=$r";
                command.Parameters.AddWithValue("$r", Path.GetFullPath(root).TrimEnd('\\').ToUpperInvariant());
                if (command.ExecuteScalar() is long complete && complete != 0)
                {
                    return false;
                }
            }
            catch (Microsoft.Data.Sqlite.SqliteException)
            {
            }
        }
        return CurrentServiceProcess() != 0;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static uint CurrentServiceProcess()
    {
        long now = Environment.TickCount64;
        lock (serviceGate)
        {
            if (cachedServiceName is not null && now - cachedServiceTick < 2000)
            {
                return cachedServicePid;
            }
        }
        string name = NtfsBrokerProtocol.Name(System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value);
        uint pid = NtfsBrokerClient.ServiceProcess(name);
        lock (serviceGate)
        {
            cachedServiceName = name;
            cachedServicePid = pid;
            cachedServiceTick = now;
        }
        return pid;
    }
    public static IReadOnlyList<string> Seed(string root,CancellationToken token,out string report,string? cache=null)
    {
        if(!discovery.Wait(0,token)){report="MFT: otra continuación está activa";return [];}
        try{return SeedCore(root,token,out report,cache);}finally{discovery.Release();}
    }
    static IReadOnlyList<string> SeedCore(string root,CancellationToken token,out string report,string? cache)
    {
        report="Win32";
        using var volume=NtfsSources.TryOpen(root,out report);
        if(volume is null)return [];
        try
        {
            if(volume is NtfsBrokerClient&&cache is not null)return ScopedMftDiscovery.Seed(root,volume,cache,token,out report);
            var rootId=NtfsVolume.DirectoryId(root);if(rootId is null)return [];
            var watch=Stopwatch.StartNew();var records=new List<NtfsRecord>();ulong next=0;
            while(true)
            {
                token.ThrowIfCancellationRequested();
                if(watch.Elapsed>TimeSpan.FromSeconds(15)||records.Count>1_000_000){report=$"MFT parcial: {records.Count} registros; presupuesto agotado -> Win32";return [];}
                ResourceGovernor.Process.PaceIo(64*1024,false,token);
                var page=volume.Enumerate(next,long.MaxValue);
                if(page.End)break;
                if(page.Next<=next)throw new InvalidDataException("Non-progressing MFT enumeration.");
                records.AddRange(page.Records);next=page.Next;
            }
            var children=records.Where(r=>r.File!=r.Parent&&r.Name!=".").ToLookup(r=>r.Parent);
            var queue=new Queue<(ulong Id,string Path)>();queue.Enqueue((rootId.Value,root));
            var visited=new HashSet<ulong>();var result=new List<string>();
            while(queue.TryDequeue(out var parent)&&result.Count<100_000)
            {
                token.ThrowIfCancellationRequested();if(!visited.Add(parent.Id))continue;
                foreach(var item in children[parent.Id])
                {
                    if((item.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.Offline))!=0)continue;
                    var path=Path.Combine(parent.Path,item.Name);
                    if((item.Attributes&FileAttributes.Directory)!=0)queue.Enqueue((item.File,path));
                    if(result.Count<100_000)result.Add(path);
                }
            }
            report=$"Rust MFT: {records.Count} registros examinados, {result.Count} candidatos; reconciliación Win32 obligatoria";
            return result;
        }
        catch (Exception error) when (error is Win32Exception or IOException or OverflowException or InvalidDataException or NotSupportedException)
        {
            report = "MFT fallback -> Win32: " + error.GetType().Name;
            return [];
        }
    }
}
