using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
namespace Scout;

// Small, bounded local evidence. Never blocks startup/input on file IO and never
// records queries, document content, credentials or arbitrary command arguments.
internal sealed class StartupLaunchReceipt
{
    internal const string FileName="startup-status-v1.json";
    readonly object gate=new();
    readonly string directory;
    readonly bool background;
    readonly string session=Guid.NewGuid().ToString("N");
    readonly string version=typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion??"unknown";
    Task tail=Task.CompletedTask;
    string? lastFailure;
    int lastFailureCode;
    internal string? LastFailureClass=>Volatile.Read(ref lastFailure);
    internal StartupLaunchReceipt(string directory,bool background){this.directory=Path.GetFullPath(directory);this.background=background;}
    internal Task<bool> RecordAsync(string stage,string? failureClass=null)
    {
        var entry=new Entry(session,DateTimeOffset.UtcNow,Environment.ProcessId,Environment.TickCount64,version,background,stage,failureClass);
        lock(gate)
        {
            var pending=tail.ContinueWith(_=>WriteWithRetry(entry),CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default);
            tail=pending;return pending;
        }
    }
    bool WriteWithRetry(Entry entry)
    {
        for(int attempt=0;attempt<4;attempt++)
        {
            if(Write(entry))return true;
            // Antivirus/index readers can briefly deny atomic replacement. Retry
            // only sharing/lock violations, on this worker and within 300 ms.
            int code=Volatile.Read(ref lastFailureCode)&0xffff;
            if(code is not (32 or 33)||attempt==3)return false;
            Thread.Sleep(50*(attempt+1));
        }
        return false;
    }
    bool Write(Entry entry)
    {
        string? temporary=null;
        try
        {
            Directory.CreateDirectory(directory);string path=Path.Combine(directory,FileName);
            var history=new Ledger(1,Array.Empty<Entry>());
            if(File.Exists(path))
            {
                if(new FileInfo(path).Length>128*1024)throw new InvalidDataException("Startup receipt exceeds its budget.");
                using var read=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
                history=JsonSerializer.Deserialize<Ledger>(read)??throw new InvalidDataException("Invalid startup receipt.");
                if(history.Schema!=1||history.Events is null)throw new InvalidDataException("Unknown startup receipt.");
            }
            var next=new Ledger(1,history.Events.TakeLast(15).Append(entry).ToArray());
            temporary=path+"."+session+".tmp";
            File.WriteAllText(temporary,JsonSerializer.Serialize(next,new JsonSerializerOptions{WriteIndented=true}));
            File.Move(temporary,path,true);Volatile.Write(ref lastFailure,null);return true;
        }
        catch(Exception error){Volatile.Write(ref lastFailureCode,error.HResult);Volatile.Write(ref lastFailure,error.GetType().Name);return false;}
        // A leftover temporary file is harmless; the write result is already decided.
        finally{if(temporary is not null)try{if(File.Exists(temporary))File.Delete(temporary);}catch{}}
    }
    internal sealed record Entry(string Session,DateTimeOffset Utc,int ProcessId,long UptimeMs,string Version,bool Background,string Stage,string? FailureClass);
    internal sealed record Ledger(int Schema,Entry[] Events);
}
