using System.ComponentModel;
using System.Diagnostics;

namespace Scout.Core;

/// <summary>Bounded initial discovery hints. Win32 reconciliation remains authoritative
/// for hard-link aliases, concurrent namespace changes, ACLs and pruning.</summary>
public static class MftDiscovery
{
    static readonly SemaphoreSlim discovery = new(1, 1);
    static readonly object serviceGate = new();
    static NtfsServiceState? cachedService;
    static long cachedServiceTick;
    /// <summary>A folder the component could not list is not asked for again and again: each time would start it.</summary>
    static readonly TimeSpan Rest = TimeSpan.FromMinutes(10);
    static readonly Dictionary<string, long> resting = new(StringComparer.OrdinalIgnoreCase);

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
        lock (serviceGate)
        {
            if (resting.TryGetValue(root, out long since) && Environment.TickCount64 - since < Rest.TotalMilliseconds)
            {
                return false;
            }
        }
        // Stopped is how it rests: it is started when there is something to list.
        return Service() is NtfsServiceState.Running or NtfsServiceState.Stopped;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static string ServiceName() => NtfsBrokerProtocol.Name(System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static NtfsServiceState Service()
    {
        long now = Environment.TickCount64;
        lock (serviceGate)
        {
            if (cachedService is { } known && now - cachedServiceTick < 2000)
            {
                return known;
            }
        }
        var state = NtfsBrokerClient.ServiceState(ServiceName());
        lock (serviceGate)
        {
            cachedService = state;
            cachedServiceTick = now;
        }
        return state;
    }

    /// <summary>Whether the component is there. It stops by itself when nobody uses it, so it may have to be started.</summary>
    static bool Wake(CancellationToken token)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }
        var state = Service();
        if (state == NtfsServiceState.Stopped)
        {
            NtfsBrokerClient.StartInstalledService(ServiceName(), token);
            lock (serviceGate)
            {
                cachedService = null;
            }
        }
        return state is NtfsServiceState.Running or NtfsServiceState.Stopped;
    }

    static void Settle(string root, bool listed)
    {
        lock (serviceGate)
        {
            if (listed)
            {
                resting.Remove(root);
            }
            else
            {
                resting[root] = Environment.TickCount64;
            }
        }
    }

    public static IReadOnlyList<string> Seed(string root,CancellationToken token,out string report,string? cache=null)
    {
        if(!discovery.Wait(0,token)){report="MFT: otra continuación está activa";return [];}
        try{return SeedCore(root,token,out report,cache);}finally{discovery.Release();}
    }
    static IReadOnlyList<string> SeedCore(string root,CancellationToken token,out string report,string? cache)
    {
        report="Win32";
        bool installed=Wake(token),listed=false;
        using var volume=NtfsSources.TryOpen(root,out report);
        if(volume is null){if(installed)Settle(root,false);return [];}
        try
        {
            if(volume is NtfsBrokerClient&&cache is not null){var found=ScopedMftDiscovery.Seed(root,volume,cache,token,out report);listed=true;return found;}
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
        finally
        {
            if (installed && !token.IsCancellationRequested)
            {
                Settle(root, listed);
            }
        }
    }
}
