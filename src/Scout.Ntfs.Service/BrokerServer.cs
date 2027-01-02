using System.IO.Pipes;
using System.Security.Principal;
using Scout.Core;

namespace Scout.Ntfs.Service;

/// <summary>Its message is the code of <see cref="NtfsVolume.TryOpen"/>, without names.</summary>
internal sealed class VolumeUnavailableException(string reason):IOException(reason);

/// <summary>
/// Pipe server of the NTFS metadata broker. Each client session is isolated: any
/// failure it causes ends that session only, is reported to the client by exception
/// type, and releases its slot. Only failures to accept connections at all surface
/// to SCM, whose recovery policy restarts the service. With <paramref name="unused"/>, it
/// ends well, which restarts nothing, once that long goes by without a client.
/// </summary>
internal sealed class BrokerServer(Func<NamedPipeServerStream> createPipe,string owner,Func<string,INtfsChangeSource?> openVolume,TimeSpan? acceptRetryDelay=null,TimeSpan? unused=null)
{
    internal const int MaxConcurrentClients=2;
    internal const int MaxRequestsPerSession=4096;
    internal const int MaxRoots=32;
    internal const int MaxConsecutiveAcceptFailures=5;
    // USN_REASON_FILE_DELETE | USN_REASON_RENAME_OLD_NAME | USN_REASON_HARD_LINK_CHANGE:
    // an out-of-scope record with these reasons may have left the scope, so the client
    // must reconcile instead of trusting its cursor.
    internal const uint ReconcileReasons=0x00000200|0x00001000|0x00010000;
    static readonly TimeSpan OpenTimeout=TimeSpan.FromSeconds(10);
    static readonly TimeSpan RequestTimeout=TimeSpan.FromSeconds(30);
    static readonly TimeSpan ErrorReplyTimeout=TimeSpan.FromSeconds(1);
    static readonly TimeSpan PageThrottle=TimeSpan.FromMilliseconds(8);

    readonly SemaphoreSlim clients=new(MaxConcurrentClients,MaxConcurrentClients);
    readonly TimeSpan retryDelay=acceptRetryDelay??TimeSpan.FromSeconds(1);

    public async Task RunAsync(CancellationToken lifetime)
    {
        var sessions=new List<Task>();
        int acceptFailures=0;
        lastUse=Environment.TickCount64;
        try
        {
            while(!lifetime.IsCancellationRequested)
            {
                await clients.WaitAsync(lifetime);
                NamedPipeServerStream? pipe=null;
                try
                {
                    pipe=createPipe();
                    if(!await ConnectedAsync(pipe,lifetime))
                    {
                        pipe.Dispose();
                        clients.Release();
                        return;
                    }
                }
                catch(IOException) when(!lifetime.IsCancellationRequested)
                {
                    // A client that connects and vanishes before ConnectNamedPipe, or a
                    // transient instance limit, must not end the service. A persistent
                    // failure is rethrown so SCM recovery restarts the process.
                    pipe?.Dispose();
                    clients.Release();
                    acceptFailures++;
                    if(acceptFailures>=MaxConsecutiveAcceptFailures)
                        throw;
                    await Task.Delay(retryDelay,lifetime);
                    continue;
                }
                catch
                {
                    pipe?.Dispose();
                    clients.Release();
                    throw;
                }
                acceptFailures=0;
                sessions.RemoveAll(session=>session.IsCompleted);
                sessions.Add(RunSessionAsync(pipe,lifetime));
            }
        }
        catch(OperationCanceledException) when(lifetime.IsCancellationRequested)
        {
        }
        finally
        {
            await Task.WhenAll(sessions);
        }
    }

    long lastUse;

    /// <summary>False when nobody has come for so long that the service is not needed.</summary>
    async Task<bool> ConnectedAsync(NamedPipeServerStream pipe,CancellationToken lifetime)
    {
        if(unused is not {} limit)
        {
            await pipe.WaitForConnectionAsync(lifetime);
            return true;
        }
        using var leaving=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        var connection=pipe.WaitForConnectionAsync(leaving.Token);
        while(true)
        {
            // The same wait goes on: starting another one would lose who arrives in between.
            long idle=Environment.TickCount64-Interlocked.Read(ref lastUse);
            bool busy=clients.CurrentCount<MaxConcurrentClients-1;
            if(!busy&&idle>=limit.TotalMilliseconds)
            {
                leaving.Cancel();
                try{await connection;return true;}
                catch(OperationCanceledException) when(!lifetime.IsCancellationRequested){return false;}
            }
            var wait=busy?limit:limit-TimeSpan.FromMilliseconds(idle);
            if(await Task.WhenAny(connection,Task.Delay(wait,lifetime))==connection)
            {
                await connection;
                return true;
            }
            lifetime.ThrowIfCancellationRequested();
        }
    }

    Task RunSessionAsync(NamedPipeServerStream pipe,CancellationToken lifetime)
    {
        return Task.Run(async()=>
        {
            try
            {
                await HandleAsync(pipe,lifetime);
            }
            finally
            {
                pipe.Dispose();
                Interlocked.Exchange(ref lastUse,Environment.TickCount64);
                clients.Release();
            }
        },CancellationToken.None);
    }

    async Task HandleAsync(NamedPipeServerStream pipe,CancellationToken lifetime)
    {
        INtfsChangeSource? volume=null;
        try
        {
            using var openDeadline=Deadline(lifetime,OpenTimeout);
            var hello=await NtfsBrokerProtocol.ReadAsync<NtfsRequest>(pipe,openDeadline.Token);
            string[] roots=ValidateHello(hello);
            // Impersonation performs every root access check as the actual caller.
            pipe.RunAsClient(()=>AuthorizeRoots(roots));
            string drive=SingleDrive(roots);
            volume=openVolume(drive)??throw new IOException("volume-unavailable");
            await NtfsBrokerProtocol.WriteAsync(pipe,new NtfsReply(Key:volume.Key),openDeadline.Token);
            var scope=new CallerScope(pipe,volume,roots,hello.Protocol>=2);
            for(int count=0;count<MaxRequestsPerSession&&!lifetime.IsCancellationRequested;count++)
            {
                using var deadline=Deadline(lifetime,RequestTimeout);
                var request=await NtfsBrokerProtocol.ReadAsync<NtfsRequest>(pipe,deadline.Token);
                var response=Answer(request,volume,scope,deadline.Token);
                if(response.Page is not null)
                {
                    // Bound raw-volume traffic independently of client behavior.
                    await Task.Delay(PageThrottle,deadline.Token);
                }
                await NtfsBrokerProtocol.WriteAsync(pipe,response,deadline.Token);
            }
        }
        catch(Exception error) when(error is not OutOfMemoryException)
        {
            // Whatever a client sends (malformed frame, bad JSON, out-of-range cursor) or
            // whatever the volume reports, only this session ends. Previously exceptions
            // outside a fixed list (InvalidDataException, OverflowException, ...) faulted
            // the session task silently and failed the service at shutdown.
            await TryReportAsync(pipe,error);
        }
        finally
        {
            volume?.Dispose();
        }
    }

    static NtfsReply Answer(NtfsRequest request,INtfsChangeSource volume,CallerScope scope,CancellationToken token)
    {
        switch(request.Operation)
        {
            case "query":
                return new NtfsReply(Journal:volume.Query());
            case "resolve":
                return new NtfsReply(Path:scope.Resolve(request.Position));
            case "enum":
            {
                // The client's bound is honored (it used to be replaced by long.MaxValue,
                // so a caller asking for records below a known USN got the whole MFT tail).
                if(request.High<0)
                    throw new InvalidDataException("invalid-high");
                var page=volume.Enumerate(request.Position,request.High);
                return new NtfsReply(Page:scope.Filter(page,false,token));
            }
            case "read":
            {
                if(request.Position>long.MaxValue)
                    throw new InvalidDataException("invalid-position");
                var page=volume.Read((long)request.Position,request.Journal);
                return new NtfsReply(Page:scope.Filter(page,true,token));
            }
            default:
                throw new InvalidDataException("unsupported-operation");
        }
    }

    internal static string[] ValidateHello(NtfsRequest hello)
    {
        if(hello.Operation!="open-v1"||hello.Roots is not {Length:>0 and <=MaxRoots})
            throw new UnauthorizedAccessException();
        return hello.Roots.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    // Runs impersonated: the caller must be the owner and able to list every root.
    void AuthorizeRoots(string[] roots)
    {
        using(var caller=WindowsIdentity.GetCurrent())
        {
            if(caller.User?.Value!=owner)
                throw new UnauthorizedAccessException();
        }
        foreach(string root in roots)
        {
            if(root.StartsWith(@"\\",StringComparison.Ordinal)||!Path.IsPathFullyQualified(root))
                throw new UnauthorizedAccessException();
            if((File.GetAttributes(root)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                throw new UnauthorizedAccessException();
            using var enumeration=Directory.EnumerateFileSystemEntries(root).GetEnumerator();
            _=enumeration.MoveNext();
            for(string? parent=Path.GetDirectoryName(root.TrimEnd('\\'));parent is not null;parent=Path.GetDirectoryName(parent))
            {
                if((File.GetAttributes(parent)&FileAttributes.ReparsePoint)!=0)
                    throw new UnauthorizedAccessException();
            }
        }
    }

    static string SingleDrive(string[] roots)
    {
        string drive=Path.GetPathRoot(roots[0])!;
        if(roots.Any(root=>!string.Equals(drive,Path.GetPathRoot(root),StringComparison.OrdinalIgnoreCase)))
            throw new UnauthorizedAccessException();
        return drive;
    }

    static async Task TryReportAsync(NamedPipeServerStream pipe,Exception error)
    {
        try
        {
            using var timeout=new CancellationTokenSource(ErrorReplyTimeout);
            await NtfsBrokerProtocol.WriteAsync(pipe,new NtfsReply(Error:error.GetType().Name,Detail:(error as VolumeUnavailableException)?.Message),timeout.Token);
        }
        catch(Exception reportError) when(reportError is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // The client is gone or the pipe is broken; nothing else to report to.
        }
    }

    static CancellationTokenSource Deadline(CancellationToken lifetime,TimeSpan timeout)
    {
        var deadline=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        deadline.CancelAfter(timeout);
        return deadline;
    }

    /// <summary>
    /// Scope filtering performed with the caller's identity. Path resolution
    /// (OpenFileById, GetFinalPathNameByHandle) and the scope test must never run as
    /// SYSTEM, otherwise a caller could learn names it cannot read.
    /// </summary>
    sealed class CallerScope(NamedPipeServerStream pipe,INtfsChangeSource volume,string[] roots,bool carry)
    {
        // Protocol 2: a deleted folder tree is logged child-first and often spans journal
        // pages. Its children cannot be placed until the folder's own record shows where it
        // lived, so unplaced deletions are carried across the pages of this session and
        // reported only as the earliest held USN. Files placed outside every root, or
        // in-root folders the client reconciles itself, settle their children.
        readonly HashSet<ulong> accounted=[];
        readonly Dictionary<long,NtfsRecord> pending=[];

        public string? Resolve(ulong id)
        {
            string? resolved=null;
            pipe.RunAsClient(()=>resolved=ResolveImpersonated(id));
            return resolved;
        }

        // One impersonation per page instead of up to two per record. The delegate is
        // fully synchronous: there is no await inside it, so no continuation can run on
        // another thread or after RevertToSelf. RunAsClient reverts in a finally block,
        // also when the deadline check throws.
        public NtfsPage Filter(NtfsPage page,bool journalRead,CancellationToken token)
        {
            var kept=new List<NtfsRecord>();
            bool reconcile=false;
            pipe.RunAsClient(()=>
            {
                if(!journalRead)
                {
                    foreach(var record in page.Records)
                    {
                        token.ThrowIfCancellationRequested();
                        if(ResolveImpersonated(record.File) is not null)
                            kept.Add(record);
                    }
                    return;
                }
                // Placement resolves with the caller's own access; only in-scope records
                // leave the broker. Volume-wide churn outside the roots is dropped instead
                // of forcing every root into a full reconciliation.
                var placements=NtfsRecordScope.Classify(page.Records,roots,
                    id=>{token.ThrowIfCancellationRequested();return volume.Resolve(id);},
                    id=>{token.ThrowIfCancellationRequested();return volume.Links(id);},
                    carry?accounted:null,
                    id=>{token.ThrowIfCancellationRequested();return volume.Inaccessible(id);});
                for(int index=0;index<page.Records.Count;index++)
                {
                    var record=page.Records[index];
                    switch(placements[index].Kind)
                    {
                        case NtfsRecordScope.Kind.Relevant:
                            kept.Add(record);
                            // The client reconciles a deleted or renamed in-root folder by
                            // its subtree receipts or a root gap: its children are covered.
                            if(carry&&(record.Attributes&FileAttributes.Directory)!=0&&(record.Reason&(0x00000200|0x00001000))!=0)
                                accounted.Add(record.File);
                            break;
                        case NtfsRecordScope.Kind.RootAncestor:
                            reconcile=true;
                            break;
                        case NtfsRecordScope.Kind.Unknown:
                            if((record.Reason&ReconcileReasons)!=0)
                            {
                                if(carry)pending[record.Usn]=record;
                                else reconcile=true;
                            }
                            break;
                    }
                }
            });
            if(!carry||!journalRead)return page with{Records=kept,Reconcile=reconcile};
            foreach(var settled in NtfsRecordScope.Settle(pending.Values.ToArray(),r=>r,accounted).Settled)
                pending.Remove(settled.Usn);
            return page with{Records=kept,Reconcile=reconcile,Held=pending.Count==0?null:pending.Keys.Min(),HeldCount=pending.Count};
        }

        string? ResolveImpersonated(ulong id)
        {
            string? path=volume.Resolve(id);
            if(path is not null&&roots.Any(root=>ContentAccessPolicy.IsWithin(path,root)))return path;
            // A hard-linked file may resolve through an out-of-root name; answer with
            // one of its in-root names. Out-of-root names never leave the broker.
            return path is null?null:NtfsRecordScope.InScope(volume.Links(id),roots).FirstOrDefault();
        }
    }
}
