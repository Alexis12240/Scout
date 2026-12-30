using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using Scout.Core;
using Scout.Ntfs.Service;

/// <summary>
/// Broker sessions over a private, uniquely named pipe with a fake volume. The real
/// service pipe name is never used, so an installed Scout service is not disturbed.
/// </summary>
static class BrokerChecks
{
    const ulong InScopeFile=1,OutsideWithScopedParent=2,ScopedFolder=3,DeletedOutside=4,OutsideFolder=5,ModifiedOutside=6,UnplacedFile=7,UnplacedParent=8,DeniedFile=11,DeniedFolder=12;

    sealed class FakeVolume(string root):INtfsChangeSource
    {
        public int Resolutions;
        public int ResolutionsAsSelf;
        public long? EnumerateHigh;
        public string Key=>@"\\?\Volume{00000000-0000-0000-0000-000000000001}\";
        public NtfsJournalState Query()=>new(7,0,100,0);
        public string? Resolve(ulong id)
        {
            Interlocked.Increment(ref Resolutions);
            // GetCurrent(true) is null unless the thread is impersonating.
            using(var impersonated=WindowsIdentity.GetCurrent(true))
            {
                if(impersonated is null)
                    Interlocked.Increment(ref ResolutionsAsSelf);
            }
            return id switch
            {
                InScopeFile=>Path.Combine(root,"a.txt"),
                ScopedFolder=>Path.Combine(root,"sub"),
                OutsideWithScopedParent or DeletedOutside or OutsideFolder or ModifiedOutside=>@"C:\Outside-"+id,
                _=>null,
            };
        }
        public int DenialChecks;
        public int DenialChecksAsSelf;
        // A folder that exists but the caller cannot open (another user's profile, system
        // temp): Windows answers access denied instead of "not found".
        public bool Inaccessible(ulong id)
        {
            Interlocked.Increment(ref DenialChecks);
            using(var impersonated=WindowsIdentity.GetCurrent(true))
            {
                if(impersonated is null)
                    Interlocked.Increment(ref DenialChecksAsSelf);
            }
            return id==DeniedFolder;
        }
        // Adds a deletion whose file and parent no longer resolve at all.
        public bool Unplaced;
        NtfsPage Page()=>new(200,
        [
            new(InScopeFile,ScopedFolder,10,0x2,FileAttributes.Normal,"a.txt"),
            new(OutsideWithScopedParent,ScopedFolder,11,0x100,FileAttributes.Normal,"moved-in.txt"),
            new(DeletedOutside,OutsideFolder,12,0x200,FileAttributes.Normal,"gone.txt"),
            new(ModifiedOutside,OutsideFolder,13,0x2,FileAttributes.Normal,"other.txt"),
            ..(Unplaced?new NtfsRecord[]{new(UnplacedFile,UnplacedParent,14,0x200,FileAttributes.Normal,"lost.txt")}:[]),
        ]);
        // When set, journal reads return these pages in order (one deleted tree over two pages).
        public Queue<NtfsPage>? Pages;
        public NtfsPage Read(long start,ulong journal)=>Pages is {Count:>0}?Pages.Dequeue():Page();
        public NtfsPage Enumerate(ulong start,long high)
        {
            EnumerateHigh=high;
            return Page();
        }
        public void Dispose(){}
    }

    sealed class Server:IAsyncDisposable
    {
        public readonly string PipeName="ScoutNtfsCheck-"+Guid.NewGuid().ToString("N");
        public readonly CancellationTokenSource Lifetime=new();
        public Task Running=Task.CompletedTask;
        public int Created;
        public Server(string owner,Func<string,INtfsChangeSource?> openVolume,Func<int,bool>? failCreate=null,TimeSpan? unused=null)
        {
            NamedPipeServerStream Create()
            {
                int attempt=Interlocked.Increment(ref Created);
                if(failCreate?.Invoke(attempt)==true)
                    throw new IOException("simulated accept failure "+attempt);
                return new NamedPipeServerStream(PipeName,PipeDirection.InOut,4,PipeTransmissionMode.Byte,PipeOptions.Asynchronous);
            }
            Running=new BrokerServer(Create,owner,openVolume,TimeSpan.FromMilliseconds(10),unused).RunAsync(Lifetime.Token);
        }
        public async Task<NamedPipeClientStream> ConnectAsync()
        {
            var client=new NamedPipeClientStream(".",PipeName,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Impersonation);
            await client.ConnectAsync(5000);
            return client;
        }
        public async ValueTask DisposeAsync()
        {
            Lifetime.Cancel();
            try{await Running.WaitAsync(TimeSpan.FromSeconds(10));}catch(IOException){}
            Lifetime.Dispose();
        }
    }

    static async Task<NtfsReply> Exchange(Stream pipe,NtfsRequest request)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await NtfsBrokerProtocol.WriteAsync(pipe,request,timeout.Token);
        return await NtfsBrokerProtocol.ReadAsync<NtfsReply>(pipe,timeout.Token);
    }

    static async Task<NtfsReply> SendRaw(Server server,byte[] frame)
    {
        await using var client=await server.ConnectAsync();
        await client.WriteAsync(frame);
        await client.FlushAsync();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return await NtfsBrokerProtocol.ReadAsync<NtfsReply>(client,timeout.Token);
    }

    static byte[] Frame(int declaredLength,byte[] body)
    {
        var frame=new byte[4+body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame,declaredLength);
        body.CopyTo(frame,4);
        return frame;
    }
    static byte[] Json(string text)
    {
        byte[] body=Encoding.UTF8.GetBytes(text);
        return Frame(body.Length,body);
    }

    static async Task<NtfsReply> OpenThen(Server server,string root,NtfsRequest request)
    {
        await using var client=await server.ConnectAsync();
        var opened=await Exchange(client,new("open-v1",[root]));
        if(opened.Key is null)
            throw new Exception("open failed: "+opened.Error);
        return await Exchange(client,request);
    }

    public static async Task Run(string parent,Action<bool,string> check)
    {
        string root=Path.Combine(parent,"broker-root");
        Directory.CreateDirectory(Path.Combine(root,"sub"));
        string owner=WindowsIdentity.GetCurrent().User!.Value;
        var volume=new FakeVolume(root);

        await using(var server=new Server(owner,_=>volume))
        {
            // Happy path through the real session code.
            await using(var client=await server.ConnectAsync())
            {
                var opened=await Exchange(client,new("open-v1",[root]));
                check(opened.Key==volume.Key,"owner opening a readable root receives the volume identity");
                check((await Exchange(client,new("query"))).Journal?.Next==100,"journal query is answered");
                var enumerated=(await Exchange(client,new("enum",Position:0,High:1234))).Page!;
                check(volume.EnumerateHigh==1234,"enum forwards the client's USN bound instead of long.MaxValue");
                check(enumerated.Records.Select(r=>r.File).SequenceEqual([InScopeFile])&&!enumerated.Reconcile,"enumeration keeps only records resolving inside the scope");
                var read=(await Exchange(client,new("read",Position:5,Journal:7))).Page!;
                check(read.Records.Select(r=>r.File).SequenceEqual([InScopeFile,OutsideWithScopedParent]),"journal read keeps in-scope files and records whose parent is in scope");
                check(!read.Reconcile,"a deletion placed outside every root is volume churn and requests no reconciliation");
                volume.Unplaced=true;
                var unplaced=(await Exchange(client,new("read",Position:5,Journal:7))).Page!;
                volume.Unplaced=false;
                check(unplaced.Reconcile&&unplaced.Records.Select(r=>r.File).SequenceEqual([InScopeFile,OutsideWithScopedParent]),"a deletion that cannot be placed still requests reconciliation");
                check((await Exchange(client,new("resolve",Position:InScopeFile))).Path==Path.Combine(root,"a.txt")
                    &&(await Exchange(client,new("resolve",Position:ModifiedOutside))).Path is null,"resolve answers in-scope paths only");
                check(volume.Resolutions>=10&&volume.ResolutionsAsSelf==0,"every path resolution runs impersonating the caller, never as the service identity");
            }

            // Protocol 2: a folder deleted outside every root, logged child-first across two
            // pages, is settled by its own later record instead of flagging the first page.
            await using(var client=await server.ConnectAsync())
            {
                check((await Exchange(client,new("open-v1",[root],Protocol:2))).Key==volume.Key,"a protocol 2 client opens the same session");
                volume.Pages=new([
                    new(300,[new(UnplacedFile,UnplacedParent,250,0x200,FileAttributes.Normal,"lost.txt"),new(InScopeFile,ScopedFolder,251,0x2,FileAttributes.Normal,"a.txt")]),
                    new(400,[new(UnplacedParent,OutsideFolder,350,0x200,FileAttributes.Directory,"tree")]),
                    new(500,[new(9,10,450,0x200,FileAttributes.Normal,"orphan.txt")]),
                ]);
                var first=(await Exchange(client,new("read",Position:200,Journal:7))).Page!;
                check(!first.Reconcile&&first.Held==250&&first.HeldCount==1&&first.Records.Select(r=>r.File).SequenceEqual([InScopeFile]),
                    "an unplaced deletion is held by USN only: no reconciliation flag, and its name and IDs stay in the service");
                var second=(await Exchange(client,new("read",Position:300,Journal:7))).Page!;
                check(!second.Reconcile&&second.Held is null&&second.HeldCount==0&&second.Records.Count==0,
                    "the folder's own record on the next page places it outside every root and releases the held child");
                var orphan=(await Exchange(client,new("read",Position:400,Journal:7))).Page!;
                check(!orphan.Reconcile&&orphan.Held==450,"a later unplaced deletion is held again for the client to decide");
            }
            // A file deleted inside a folder the caller cannot open: the caller could never
            // list that folder, so nothing in it can be in the catalog. Held forever, it became
            // a gap on every root several times an hour on a real machine.
            await using(var client=await server.ConnectAsync())
            {
                await Exchange(client,new("open-v1",[root],Protocol:2));
                volume.DenialChecks=volume.DenialChecksAsSelf=0;
                volume.Pages=new([new(600,[new(DeniedFile,DeniedFolder,550,0x200,FileAttributes.Normal,"cache.tmp"),new(UnplacedFile,UnplacedParent,551,0x200,FileAttributes.Normal,"lost.txt")])]);
                var denied=(await Exchange(client,new("read",Position:500,Journal:7))).Page!;
                check(!denied.Reconcile&&denied.Held==551&&denied.HeldCount==1,
                    $"a deletion inside a folder the caller cannot open is not held; one whose folder is gone still is (held {denied.Held}, {denied.HeldCount})");
                check(volume.DenialChecks>0&&volume.DenialChecksAsSelf==0,"the access check runs impersonating the caller, never as the service identity");
            }
            await using(var legacy=await server.ConnectAsync())
            {
                await Exchange(legacy,new("open-v1",[root]));
                volume.Pages=new([new(300,[new(UnplacedFile,UnplacedParent,250,0x200,FileAttributes.Normal,"lost.txt")])]);
                var page=(await Exchange(legacy,new("read",Position:200,Journal:7))).Page!;
                check(page.Reconcile&&page.Held is null,"a protocol 1 client keeps per-page reconciliation");
            }

            // Malformed or hostile input: each ends only its own session, with a typed error.
            check((await SendRaw(server,Frame(0,[]))).Error=="InvalidDataException","zero-length frame is rejected");
            check((await SendRaw(server,Frame(-5,[]))).Error=="InvalidDataException","negative frame length is rejected");
            check((await SendRaw(server,Frame(NtfsBrokerProtocol.MaxFrame+1,[]))).Error=="InvalidDataException","oversized frame is rejected before allocation");
            check((await SendRaw(server,Json("{not json"))).Error=="JsonException","invalid JSON is rejected");
            check((await SendRaw(server,Json("null"))).Error=="InvalidDataException","null request is rejected");
            check((await SendRaw(server,Json("{\"Operation\":\"open-v1\",\"Roots\":null}"))).Error=="UnauthorizedAccessException","open without roots is refused");
            check((await SendRaw(server,Json("{\"Operation\":\"open-v1\",\"Roots\":[null]}"))).Error=="ArgumentNullException","null root is rejected");
            string many="["+string.Join(',',Enumerable.Repeat("\""+root.Replace("\\","\\\\")+"\"",BrokerServer.MaxRoots+1))+"]";
            check((await SendRaw(server,Json("{\"Operation\":\"open-v1\",\"Roots\":"+many+"}"))).Error=="UnauthorizedAccessException","more than the maximum roots is refused");
            check((await SendRaw(server,Json("{\"Operation\":\"query\"}"))).Error=="UnauthorizedAccessException","operations before open are refused");
            check((await SendRaw(server,Json("{\"Operation\":\"open-v1\",\"Roots\":[\"\\\\\\\\server\\\\share\"]}"))).Error=="UnauthorizedAccessException","UNC roots are refused");
            check((await OpenThen(server,root,new("read",Position:ulong.MaxValue))).Error=="InvalidDataException","journal cursor above long.MaxValue is answered, not left to fault the session");
            check((await OpenThen(server,root,new("enum",High:-1))).Error=="InvalidDataException","negative USN bound is rejected");
            check((await OpenThen(server,root,new("format-volume"))).Error=="InvalidDataException","unknown operation is rejected");
            await using(var vanished=await server.ConnectAsync()){}
            using(var truncated=await server.ConnectAsync())
            {
                await truncated.WriteAsync(Frame(100,Encoding.UTF8.GetBytes("{\"Op")));
            }

            // Slots were all released: a valid session still succeeds after many failures.
            await using(var after=await server.ConnectAsync())
            {
                check((await Exchange(after,new("open-v1",[root]))).Key==volume.Key&&!server.Running.IsCompleted,
                    "service keeps accepting and serving after malformed and abandoned sessions");
            }
        }

        await using(var unavailable=new Server(owner,_=>null))
            check((await SendRaw(unavailable,Json("{\"Operation\":\"open-v1\",\"Roots\":[\""+root.Replace("\\","\\\\")+"\"]}"))).Error=="IOException","unavailable volume is reported to the client");

        await using(var closed=new Server(owner,_=>throw new VolumeUnavailableException("volume-access-5")))
            check((await SendRaw(closed,Json("{\"Operation\":\"open-v1\",\"Roots\":[\""+root.Replace("\\","\\\\")+"\"]}"))).Detail=="volume-access-5","and why it did not open, as a code");

        await using(var foreign=new Server("S-1-5-18",_=>volume))
            check((await SendRaw(foreign,Json("{\"Operation\":\"open-v1\",\"Roots\":[\""+root.Replace("\\","\\\\")+"\"]}"))).Error=="UnauthorizedAccessException","caller other than the owner SID is refused under impersonation");

        // Transient accept failures are absorbed; persistent ones surface to SCM recovery.
        await using(var transient=new Server(owner,_=>volume,attempt=>attempt<=2))
        {
            await using var client=await transient.ConnectAsync();
            check((await Exchange(client,new("open-v1",[root]))).Key==volume.Key,"transient accept failures do not stop the service");
        }
        var persistent=new Server(owner,_=>volume,_=>true);
        bool surfaced=false;
        try{await persistent.Running.WaitAsync(TimeSpan.FromSeconds(10));}
        catch(IOException){surfaced=true;}
        check(surfaced&&persistent.Created==BrokerServer.MaxConsecutiveAcceptFailures,"persistent accept failure ends the service so SCM recovery restarts it");
        persistent.Lifetime.Dispose();

        // Nobody asks: it ends by itself, and well, so that Windows does not start it again.
        var forgotten=new Server(owner,_=>volume,unused:TimeSpan.FromMilliseconds(300));
        await forgotten.Running.WaitAsync(TimeSpan.FromSeconds(10));
        check(forgotten.Running.IsCompletedSuccessfully&&!forgotten.Lifetime.IsCancellationRequested,"a service nobody uses ends by itself without an error");
        forgotten.Lifetime.Dispose();
        var used=new Server(owner,_=>volume,unused:TimeSpan.FromSeconds(1));
        await using(var client=await used.ConnectAsync())
        {
            await Exchange(client,new("open-v1",[root]));
            await Task.Delay(2500);
            check(!used.Running.IsCompleted&&(await Exchange(client,new("query"))).Journal?.Next==100,"with a client it waits, however long that client takes");
        }
        await using(var next=await used.ConnectAsync())
            check((await Exchange(next,new("open-v1",[root]))).Key==volume.Key,"and it still answers whoever comes right after");
        await used.Running.WaitAsync(TimeSpan.FromSeconds(10));
        check(used.Running.IsCompletedSuccessfully,"after the last client it ends too");
        used.Lifetime.Dispose();

        var stopping=new Server(owner,_=>volume);
        stopping.Lifetime.Cancel();
        await stopping.Running.WaitAsync(TimeSpan.FromSeconds(10));
        check(stopping.Running.IsCompletedSuccessfully,"service stop completes cleanly");
    }
}
