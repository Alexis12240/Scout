using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Scout.Core;

public static class NtfsSources
{
    public static INtfsChangeSource? TryOpen(string root,out string reason,string[]? scope=null)
    {
        var broker=NtfsBrokerClient.TryOpen(scope??[root],out reason);
        if(broker is not null)return broker;
        string serviceReason=reason;var direct=NtfsVolume.TryOpen(root,out reason);
        if(direct is null)reason=serviceReason+"; "+reason;
        return direct;
    }
}

/// <summary>Authenticates the pipe's PID against the SCM service. Never accepts a raw handle.</summary>
public sealed class NtfsBrokerClient : INtfsChangeSource
{
    readonly NamedPipeClientStream pipe;
    readonly object gate=new();
    public string Key{get;}
    NtfsBrokerClient(NamedPipeClientStream pipe,string key){this.pipe=pipe;Key=key;}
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
        reason="auxiliar no instalado o detenido";
        if(!OperatingSystem.IsWindows())return null;
        string name=NtfsBrokerProtocol.Name(WindowsIdentity.GetCurrent().User!.Value);
        uint expected=ServiceProcess(name);if(expected==0)return null;
        NamedPipeClientStream? pipe=null;
        try
        {
            pipe=new(".",name,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Impersonation);
            pipe.Connect(700);
            if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out uint actual)||actual!=expected)throw new UnauthorizedAccessException("NTFS service PID mismatch.");
            var reply=Exchange(pipe,new("open-v1",roots));
            if(reply.Key is null)throw new InvalidDataException("NTFS service missing volume identity.");
            reason="Servicio NTFS persistente";return new(pipe,reply.Key);
        }
        catch(Exception error) when(error is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException)
        {pipe?.Dispose();reason="auxiliar NTFS no disponible: "+error.GetType().Name;return null;}
    }
    static NtfsReply Exchange(Stream pipe,NtfsRequest request)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            NtfsBrokerProtocol.WriteAsync(pipe,request,timeout.Token).GetAwaiter().GetResult();
            var reply=NtfsBrokerProtocol.ReadAsync<NtfsReply>(pipe,timeout.Token).GetAwaiter().GetResult();
            if(reply.Error is not null)throw new IOException("Servicio NTFS: "+reply.Error);
            return reply;
        }
        catch(OperationCanceledException error){throw new IOException("Plazo del auxiliar NTFS agotado.",error);}
    }
    NtfsReply Call(NtfsRequest request){lock(gate)return Exchange(pipe,request);}
    public NtfsJournalState Query()=>Call(new("query")).Journal??throw new InvalidDataException();
    public NtfsPage Read(long start,ulong journal)=>Call(new("read",Position:checked((ulong)start),Journal:journal)).Page??throw new InvalidDataException();
    public NtfsPage Enumerate(ulong start,long high)=>Call(new("enum",Position:start,High:high)).Page??throw new InvalidDataException();
    public string? Resolve(ulong id)=>Call(new("resolve",Position:id)).Path;
    public void Dispose()=>pipe.Dispose();
    [StructLayout(LayoutKind.Sequential)]struct Status{public uint Type,State,Controls,Error,Specific,Checkpoint,Wait,Pid,Flags;}
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]static extern IntPtr OpenSCManager(string? machine,string? database,uint access);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]static extern IntPtr OpenService(IntPtr manager,string name,uint access);
    [DllImport("advapi32.dll")]static extern bool QueryServiceStatusEx(IntPtr service,int level,out Status status,int size,out int needed);
    [DllImport("advapi32.dll")]static extern bool CloseServiceHandle(IntPtr handle);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint process);
}
