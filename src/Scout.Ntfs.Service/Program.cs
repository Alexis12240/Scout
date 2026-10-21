using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Scout.Core;

namespace Scout.Ntfs.Service;

internal static class Program
{
    static readonly SemaphoreSlim clients=new(2,2);
    internal static string Owner="";
    static int Main(string[] args)
    {
        try
        {
            if(args is ["--install",var owner])return Installer.Install(new SecurityIdentifier(owner).Value);
            if(args is ["--remove",var removeOwner])return Installer.Remove(new SecurityIdentifier(removeOwner).Value);
            Owner=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"owner.sid")).Trim();
            _=new SecurityIdentifier(Owner);
            return ServiceHost.Run(NtfsBrokerProtocol.Name(Owner),Serve);
        }
        catch(Exception error){Console.Error.WriteLine(error.GetType().Name+": "+error.Message);return 1;}
    }
    static NamedPipeServerStream CreatePipe()
    {
        var security=new PipeSecurity();security.SetAccessRuleProtection(true,false);
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),PipeAccessRights.FullControl,AccessControlType.Allow));
        security.AddAccessRule(new(new SecurityIdentifier(Owner),PipeAccessRights.ReadWrite|PipeAccessRights.Synchronize,AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(NtfsBrokerProtocol.Name(Owner),PipeDirection.InOut,3,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,65536,65536,security);
    }
    static async Task Serve(CancellationToken lifetime)
    {
        var pending=new List<Task>();
        try
        {
            while(!lifetime.IsCancellationRequested)
            {
                await clients.WaitAsync(lifetime);NamedPipeServerStream? pipe=null;
                try
                {
                    pipe=CreatePipe();await pipe.WaitForConnectionAsync(lifetime);
                    var accepted=pipe;pipe=null;
                    pending.RemoveAll(t=>t.IsCompleted);pending.Add(Task.Run(async()=>{try{await Handle(accepted,lifetime);}finally{accepted.Dispose();clients.Release();}},CancellationToken.None));
                }
                catch{pipe?.Dispose();clients.Release();throw;}
            }
        }
        catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
        finally{await Task.WhenAll(pending);}
    }
    static async Task Handle(NamedPipeServerStream pipe,CancellationToken lifetime)
    {
        NtfsVolume? volume=null;
        try
        {
            using var openTimeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime);openTimeout.CancelAfter(TimeSpan.FromSeconds(10));
            var hello=await NtfsBrokerProtocol.ReadAsync<NtfsRequest>(pipe,openTimeout.Token);
            if(hello.Operation!="open-v1"||hello.Roots is not {Length:>0 and <=32})throw new UnauthorizedAccessException();
            string[] roots=hello.Roots.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            pipe.RunAsClient(()=>
            {
                if(WindowsIdentity.GetCurrent().User?.Value!=Owner)throw new UnauthorizedAccessException();
                foreach(string root in roots)
                {
                    if(root.StartsWith(@"\\",StringComparison.Ordinal)||!Path.IsPathFullyQualified(root))throw new UnauthorizedAccessException();
                    // Impersonation performs this access check as the actual caller.
                    if((File.GetAttributes(root)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)throw new UnauthorizedAccessException();
                    using var enumeration=Directory.EnumerateFileSystemEntries(root).GetEnumerator();_ = enumeration.MoveNext();
                    for(string? parent=Path.GetDirectoryName(root.TrimEnd('\\'));parent is not null;parent=Path.GetDirectoryName(parent))
                        if((File.GetAttributes(parent)&FileAttributes.ReparsePoint)!=0)throw new UnauthorizedAccessException();
                }
            });
            string drive=Path.GetPathRoot(roots[0])!;
            if(roots.Any(root=>!string.Equals(drive,Path.GetPathRoot(root),StringComparison.OrdinalIgnoreCase)))throw new UnauthorizedAccessException();
            volume=NtfsVolume.TryOpen(drive,out _)??throw new IOException("volume-unavailable");
            await NtfsBrokerProtocol.WriteAsync(pipe,new NtfsReply(Key:volume.Key),openTimeout.Token);
            string? Scoped(ulong id)
            {
                string? resolved=null;
                pipe.RunAsClient(()=>
                {
                    var path=volume.Resolve(id);
                    if(path is not null&&roots.Any(root=>ContentAccessPolicy.IsWithin(path,root)))resolved=path;
                });
                return resolved;
            }
            for(int count=0;count<4096&&!lifetime.IsCancellationRequested;count++)
            {
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(lifetime);deadline.CancelAfter(TimeSpan.FromSeconds(30));
                var request=await NtfsBrokerProtocol.ReadAsync<NtfsRequest>(pipe,deadline.Token);NtfsReply response;
                switch(request.Operation)
                {
                    case "query":response=new(Journal:volume.Query());break;
                    case "resolve":response=new(Path:Scoped(request.Position));break;
                    case "enum":case "read":
                        if(request.Operation=="read"&&request.Position>long.MaxValue)throw new InvalidDataException();
                        var page=request.Operation=="enum"?volume.Enumerate(request.Position,long.MaxValue):volume.Read((long)request.Position,request.Journal);
                        var records=new List<NtfsRecord>();bool reconcile=false;
                        foreach(var record in page.Records)
                        {
                            deadline.Token.ThrowIfCancellationRequested();
                            var path=Scoped(record.File);
                            if(path is not null)records.Add(record);
                            else if(request.Operation=="read")
                            {
                                if(Scoped(record.Parent) is not null)records.Add(record);
                                else if((record.Reason&0x00011200)!=0)reconcile=true;
                            }
                        }
                        response=new(Page:page with{Records=records,Reconcile=reconcile});
                        // Bound raw-volume traffic independently of client behavior.
                        await Task.Delay(8,deadline.Token);break;
                    default:throw new InvalidDataException("unsupported-operation");
                }
                await NtfsBrokerProtocol.WriteAsync(pipe,response,deadline.Token);
            }
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or OperationCanceledException or System.ComponentModel.Win32Exception or ArgumentException or System.Text.Json.JsonException)
        {
            try{using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(1));await NtfsBrokerProtocol.WriteAsync(pipe,new NtfsReply(Error:error.GetType().Name),timeout.Token);}catch(IOException){}catch(OperationCanceledException){}
        }
        finally{volume?.Dispose();}
    }
}
