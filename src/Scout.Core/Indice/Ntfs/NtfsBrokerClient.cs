using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Scout.Core;

public static class NtfsSources
{
    /// <summary>To follow the changes. The standard-user journal goes first: it needs no
    /// other process, so the service does not have to stay awake for it. Always in the same order: each
    /// source has its own cursor, and passing from one to another checks every folder again.</summary>
    public static INtfsChangeSource? TryOpenChanges(string root,out string reason,string[]? scope=null,INtfsCatalogNames? names=null)
        =>UnprivilegedNtfsJournal.TryOpen(root,names,out reason)??TryOpen(root,out reason,scope,names);
    /// <summary>To list what is in a disk: the elevated broker (optional, advanced: MFT enumeration), a volume handle
    /// when the process itself is elevated, or the standard-user journal, which needs no
    /// administrator rights at all.</summary>
    public static INtfsChangeSource? TryOpen(string root,out string reason,string[]? scope=null,INtfsCatalogNames? names=null)
    {
        var broker=NtfsBrokerClient.TryOpen(scope??[root],out reason);
        if(broker is not null)return broker;
        string serviceReason=reason;var direct=NtfsVolume.TryOpen(root,out reason);
        if(direct is not null)return direct;
        string volumeReason=reason;var standard=UnprivilegedNtfsJournal.TryOpen(root,names,out reason);
        if(standard is null)reason=serviceReason+"; "+volumeReason+"; "+reason;
        return standard;
    }
}

/// <summary>Authenticates the pipe's PID against the SCM service. Never accepts a raw handle.</summary>
public sealed class NtfsBrokerClient : INtfsChangeSource
{
    readonly NamedPipeClientStream pipe;
    readonly object gate=new();
    public string Key{get;}
    NtfsBrokerClient(NamedPipeClientStream pipe,string key){this.pipe=pipe;Key=key;}
    public static NtfsServiceState ServiceState(string name)
    {
        if(!OperatingSystem.IsWindows())return NtfsServiceState.Unavailable;
        IntPtr manager=OpenSCManager(null,null,1);if(manager==IntPtr.Zero)return NtfsServiceState.Unavailable;
        try
        {
            IntPtr service=OpenService(manager,name,4);
            if(service==IntPtr.Zero)return Marshal.GetLastWin32Error()==1060?NtfsServiceState.Missing:NtfsServiceState.Unavailable;
            try{return QueryServiceStatusEx(service,0,out var status,36,out _)?status.State==4?NtfsServiceState.Running:NtfsServiceState.Stopped:NtfsServiceState.Unavailable;}
            finally{CloseServiceHandle(service);}
        }
        finally{CloseServiceHandle(manager);}
    }
    public static bool StartInstalledService(string name,CancellationToken token)
    {
        if(!OperatingSystem.IsWindows())return false;
        IntPtr manager=OpenSCManager(null,null,1);if(manager==IntPtr.Zero)return false;
        try
        {
            IntPtr service=OpenService(manager,name,0x14);if(service==IntPtr.Zero)return false;
            try
            {
                if(!StartService(service,0,IntPtr.Zero)&&Marshal.GetLastWin32Error()!=1056)return false;
                var watch=System.Diagnostics.Stopwatch.StartNew();
                while(watch.Elapsed<TimeSpan.FromSeconds(5))
                {token.ThrowIfCancellationRequested();if(QueryServiceStatusEx(service,0,out var status,36,out _)&&status.State==4)return true;token.WaitHandle.WaitOne(100);}
                return false;
            }
            finally{CloseServiceHandle(service);}
        }
        finally{CloseServiceHandle(manager);}
    }
    public static uint ServiceProcess(string name,bool runningOnly=true)
    {
        IntPtr manager=OpenSCManager(null,null,1);if(manager==IntPtr.Zero)return 0;
        try
        {
            IntPtr service=OpenService(manager,name,4);if(service==IntPtr.Zero)return 0;
            try{return QueryServiceStatusEx(service,0,out var status,36,out _)&&(!runningOnly||status.State==4)?status.Pid:0;}
            finally{CloseServiceHandle(service);}
        }
        finally{CloseServiceHandle(manager);}
    }
    public static NtfsBrokerClient? TryOpen(string[] roots,out string reason)
    {
        reason="componente NTFS no instalado o detenido";
        if(!OperatingSystem.IsWindows())return null;
        string name=NtfsBrokerProtocol.Name(WindowsIdentity.GetCurrent().User!.Value);
        uint expected=ServiceProcess(name);if(expected==0)return null;
        NamedPipeClientStream? pipe=null;
        try
        {
            pipe=new(".",name,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Impersonation);
            pipe.Connect(700);
            if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out uint actual)||actual!=expected)throw new UnauthorizedAccessException("NTFS service PID mismatch.");
            var reply=Exchange(pipe,new("open-v1",roots,Protocol:2));
            if(reply.Key is null)throw new InvalidDataException("NTFS service missing volume identity.");
            reason="Servicio NTFS persistente";return new(pipe,reply.Key);
        }
        // A malformed or incomplete reply (bad frame, bad JSON, missing key) means the
        // broker is unusable: fall back to Win32 like any other broker failure.
        catch(Exception error) when(error is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException or InvalidDataException or System.Text.Json.JsonException)
        {pipe?.Dispose();reason="componente NTFS no disponible: "+(error is ServiceRefusal?error.Message:error.GetType().Name);return null;}
    }
    /// <summary>The service did answer, and said why not.</summary>
    sealed class ServiceRefusal(string why):IOException("Servicio NTFS: "+why);
    static NtfsReply Exchange(Stream pipe,NtfsRequest request)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            NtfsBrokerProtocol.WriteAsync(pipe,request,timeout.Token).GetAwaiter().GetResult();
            var reply=NtfsBrokerProtocol.ReadAsync<NtfsReply>(pipe,timeout.Token).GetAwaiter().GetResult();
            if(reply.Error is not null)throw new ServiceRefusal(reply.Detail??reply.Error);
            return reply;
        }
        catch(OperationCanceledException error){throw new IOException("Plazo del componente NTFS agotado.",error);}
    }
    NtfsReply Call(NtfsRequest request){lock(gate)return Exchange(pipe,request);}
    public NtfsJournalState Query()=>Call(new("query")).Journal??throw new InvalidDataException();
    public NtfsPage Read(long start,ulong journal)=>Call(new("read",Position:checked((ulong)start),Journal:journal)).Page??throw new InvalidDataException();
    public NtfsPage Enumerate(ulong start,long high)=>Call(new("enum",Position:start,High:high)).Page??throw new InvalidDataException();
    public string? Resolve(ulong id)=>Call(new("resolve",Position:id)).Path;
    public void Dispose()=>pipe.Dispose();
    [StructLayout(LayoutKind.Sequential)]struct Status{public uint Type,State,Controls,Error,Specific,Checkpoint,Wait,Pid,Flags;}
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]static extern IntPtr OpenSCManager(string? machine,string? database,uint access);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern IntPtr OpenService(IntPtr manager,string name,uint access);
    [DllImport("advapi32.dll")]static extern bool QueryServiceStatusEx(IntPtr service,int level,out Status status,int size,out int needed);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool StartService(IntPtr service,uint argc,IntPtr argv);
    [DllImport("advapi32.dll")]static extern bool CloseServiceHandle(IntPtr handle);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint process);
}
