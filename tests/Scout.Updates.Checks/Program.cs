using System.Text.Json;
using Scout.Core;

int checks=0;
void Check(bool ok,string name){if(!ok)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
void Reject(Action action,string name){try{action();throw new Exception("Accepted: "+name);}catch(Exception ex)when(ex is ArgumentException or InvalidDataException or InvalidOperationException){Check(true,name);}}
async Task RejectAsync(Func<Task> action,string name){try{await action();throw new Exception("Accepted: "+name);}catch(Exception ex)when(ex is ArgumentException or InvalidDataException or InvalidOperationException){Check(true,name);}}
ScoutUpdateVersion V(string value)=>ScoutUpdateVersion.Parse(value);
string[] precedence=["0.12.7-alpha.2","0.12.7-alpha.10","0.12.7-beta","0.12.7-rc.1","0.12.7","0.12.8-alpha.1","1.0.0"];
Check(precedence.Zip(precedence.Skip(1)).All(p=>V(p.First).CompareTo(V(p.Second))<0),"SemVer release ordering includes numeric alpha identifiers and stable precedence");
Check(V("0.12.7+older").CompareTo(V("0.12.7+newer"))==0,"build commit metadata alone never advertises an upgrade");
foreach(string value in new[]{"0.12","v0.12.7","0.12.07","0.12.7.0","0.12.7-alpha.01","0.12.7-","0.12.7 ","0.12.7+","0.12.7\n"})
    Check(!ScoutUpdateVersion.TryParse(value,out _),"invalid release version rejected: "+value);
var source=new ScoutUpdateSource(new("https://updates.example.test/scout.json"),["updates.example.test","github.com"]);
var now=DateTimeOffset.UtcNow;
ScoutUpdateRelease Release(string version="0.12.8")=>new(1,"Scout","win-x64",version,new("https://updates.example.test/scout.zip"),1024,new('A',64),new('B',64),new("https://github.com/example/scout/releases"),now,"Plain release notes");
var release=Release();
Check(ScoutUpdateRelease.Parse(JsonSerializer.SerializeToUtf8Bytes(release),source)==release,"bounded descriptor round-trips its exact product and payload identity");
Reject(()=>ScoutUpdateRelease.Parse(new byte[ScoutUpdateRelease.MaximumDescriptorBytes+1],source),"oversized remote metadata rejected before parsing");
foreach(var bad in new[]{release with{Product="Other"},release with{Platform="linux-x64"},release with{ArchiveBytes=-1},release with{ArchiveSha256="abc"},release with{ArchiveUri=new("http://updates.example.test/scout.zip")},release with{ArchiveUri=new("https://user:password@updates.example.test/scout.zip")},release with{ArchiveUri=new("https://elsewhere.example.test/scout.zip")}})
    Reject(()=>bad.Validated(source),"invalid product/platform/payload/hash/origin rejected");
using var cancellation=new CancellationTokenSource();
var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var finish=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var feed=new Feed(async ct=>{entered.TrySetResult();await finish.Task.WaitAsync(ct);return release;});
await using(var checker=new ScoutUpdateChecker("0.12.7",ScoutUpdateChannel.Stable,source,feed))
{
    var first=checker.CheckAsync(false,ScoutUpdateCheckMode.Notify,cancellation.Token);await entered.Task;
    var second=checker.CheckAsync(true,ScoutUpdateCheckMode.Notify);cancellation.Cancel();
    try{await first;throw new Exception("caller did not cancel");}catch(OperationCanceledException){}
    Check(checker.Snapshot.State==ScoutUpdateState.Checking&&feed.Calls==1,"metadata requests coalesce without a cancelled waiter cancelling another caller");
    finish.TrySetResult();Check((await second).State==ScoutUpdateState.Available,"a newer validated release becomes a notice, not an installer action");
    Check(checker.TakeNotification()?.OfferId==release.OfferId&&checker.TakeNotification() is null,"one offer does not spam repeated notifications");
    await checker.CheckAsync(false,ScoutUpdateCheckMode.Notify);Check(feed.Calls==1,"automatic checks respect their next-check deadline");
}
await using(var checker=new ScoutUpdateChecker("0.12.7",ScoutUpdateChannel.Stable,null,feed))
    Check((await checker.CheckAsync(true,ScoutUpdateCheckMode.Notify)).State==ScoutUpdateState.SourceNotConfigured,"private delivery without a configured source is honest and performs no network request");
var manualFeed=new Feed(_=>Task.FromResult<ScoutUpdateRelease?>(release));
await using(var checker=new ScoutUpdateChecker("0.12.7",ScoutUpdateChannel.Stable,source,manualFeed))
{await checker.CheckAsync(false,ScoutUpdateCheckMode.Manual);Check(manualFeed.Calls==0,"manual mode never checks automatically");}
foreach(var candidate in new[]{Release("0.12.7"),Release("0.12.6"),Release("0.12.8-alpha.1")})
await using(var checker=new ScoutUpdateChecker("0.12.7",ScoutUpdateChannel.Stable,source,new Feed(_=>Task.FromResult<ScoutUpdateRelease?>(candidate))))
    Check((await checker.CheckAsync(true,ScoutUpdateCheckMode.Notify)).State==ScoutUpdateState.UpToDate,"same/downgrade/prerelease is not offered on stable channel");
var failing=new Feed(_=>throw new IOException("fixture"));
await using(var checker=new ScoutUpdateChecker("0.12.7",ScoutUpdateChannel.Preview,source,failing))
{
    Check((await checker.CheckAsync(true,ScoutUpdateCheckMode.Notify)).State==ScoutUpdateState.Failed,"feed failure is surfaced without changing installation");
    await checker.CheckAsync(false,ScoutUpdateCheckMode.Notify);Check(failing.Calls==1,"network failure observes retry floor");
}
var installed=new ScoutInstalledUpdateIdentity("Scout","win-x64","0.12.7",Guid.NewGuid().ToString("N"),Path.GetFullPath("installed-scout"),new('C',64));
var payload=new ScoutVerifiedUpdatePayload(Path.GetFullPath("verified-staging"),release.Version,release.ManifestSha256);
var consent=new ScoutUpdateConsent(release.OfferId,now);
var yes=new Authenticity(true);var no=new Authenticity(false);
var plan=await ScoutUpdateApplyPlanner.CreateAsync(release,source,consent,installed,payload,yes,now);
Check(plan.RequiresNormalShutdown&&plan.PreserveProfileAndModels&&!plan.ApplySetupPreferences&&plan.ExpectedInstallationId==installed.InstallationId,"apply plan preserves installer ownership and normal shutdown without resetting preferences or models");
await RejectAsync(()=>ScoutUpdateApplyPlanner.CreateAsync(release,source,consent with{OfferId="different"},installed,payload,yes,now),"consent cannot authorize a different offer");
await RejectAsync(()=>ScoutUpdateApplyPlanner.CreateAsync(release,source,consent with{ApprovedAt=now.AddDays(-2)},installed,payload,yes,now),"expired consent requires another user choice");
await RejectAsync(()=>ScoutUpdateApplyPlanner.CreateAsync(release,source,consent,installed,payload,no,now),"a self-reported package hash does not establish publisher authenticity");
await RejectAsync(()=>ScoutUpdateApplyPlanner.CreateAsync(release,source,consent,installed,payload with{ManifestSha256=new('D',64)},yes,now),"verified manifest must match the approved release descriptor");
await RejectAsync(()=>ScoutUpdateApplyPlanner.CreateAsync(release,source,consent,installed,payload with{Directory=Path.Combine(installed.Directory,"staging")},yes,now),"staging cannot be inside the live installation");
var migration=release with{RequiresDataMigration=true};
await RejectAsync(()=>ScoutUpdateApplyPlanner.CreateAsync(migration,source,new(migration.OfferId,now),installed,payload,yes,now),"schema migration cannot silently modify a preserved personal profile");
await RejectAsync(()=>ScoutUpdateApplyPlanner.CreateAsync(release,source,consent,installed with{Version="0.12.9"},payload,yes,now),"apply planning independently rejects downgrade after check-time state drift");
using(var transport=new ScoutHttpsUpdateFeed(source,new HttpFixture((request,ct)=>
{
    Check(request.RequestUri==source.FeedUri&&request.Method==HttpMethod.Get&&request.Headers.Authorization is null,
        "public descriptor request uses exact configured HTTPS source without credentials");
    return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(release))});
})))
    Check(await transport.LatestAsync(ScoutUpdateChannel.Stable,default)==release,"HTTPS transport parses a validated public descriptor through simulated handler");
foreach(string destination in new[]{"https://updates.example.test/other.json","https://outside.example.test/feed.json"})
{
    int calls=0;
    using var transport=new ScoutHttpsUpdateFeed(source,new HttpFixture((request,ct)=>
    {
        calls++;var response=new HttpResponseMessage(System.Net.HttpStatusCode.Redirect);
        response.Headers.Location=new(destination);return Task.FromResult(response);
    }));
    await RejectAsync(()=>transport.LatestAsync(ScoutUpdateChannel.Stable,default),"redirect rejected without following even an allowed host");
    Check(calls==1,"redirect never creates another descriptor request");
}
var oversized=new UnknownLengthContent(new byte[ScoutUpdateRelease.MaximumDescriptorBytes*4]);
using(var transport=new ScoutHttpsUpdateFeed(source,new HttpFixture((request,ct)=>Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=oversized}))))
{
    await RejectAsync(()=>transport.LatestAsync(ScoutUpdateChannel.Stable,default),"unknown-length descriptor cannot exceed byte budget");
    Check(oversized.BytesRead==ScoutUpdateRelease.MaximumDescriptorBytes+1,"oversized stream physically stops after budget plus one sentinel byte");
}
using(var transport=new ScoutHttpsUpdateFeed(source,new HttpFixture((request,ct)=>
{
    var content=new ByteArrayContent([]);content.Headers.ContentLength=ScoutUpdateRelease.MaximumDescriptorBytes+1;
    return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=content});
})))
    await RejectAsync(()=>transport.LatestAsync(ScoutUpdateChannel.Stable,default),"oversized advertised descriptor rejected before body read");
using(var transport=new ScoutHttpsUpdateFeed(source,new HttpFixture((request,ct)=>Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NoContent)))))
    Check(await transport.LatestAsync(ScoutUpdateChannel.Stable,default) is null,"empty public channel advertises no release");
using(var transport=new ScoutHttpsUpdateFeed(source,new HttpFixture((request,ct)=>Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
{RequestMessage=new HttpRequestMessage(HttpMethod.Get,"https://outside.example.test/feed.json"),Content=new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(release))}))))
    await RejectAsync(()=>transport.LatestAsync(ScoutUpdateChannel.Stable,default),"unexpected response origin rejected defensively");
using(var transport=new ScoutHttpsUpdateFeed(source,new HttpFixture(async(request,ct)=>{await Task.Delay(Timeout.InfiniteTimeSpan,ct);return new HttpResponseMessage();})))
await using(var checker=new ScoutUpdateChecker("0.12.7",ScoutUpdateChannel.Stable,source,transport,timeout:TimeSpan.FromMilliseconds(30)))
    Check((await checker.CheckAsync(true,ScoutUpdateCheckMode.Notify)).FailureClass=="Timeout","checker timeout cancels the physical HTTP request");

// Multi-channel tracking: All detects newer alpha/beta/rc/stable across Stable + Preview feeds and picks highest SemVer + origin.
{
    var stableSource=new ScoutUpdateSource(new("https://updates.example.test/stable.json"),["updates.example.test","downloads.example.test"]);
    var previewSource=new ScoutUpdateSource(new("https://updates.example.test/preview.json"),["updates.example.test","downloads.example.test"]);
    static ScoutUpdateRelease MakeRelease(string ver)=>new(1,"Scout","win-x64",ver,new($"https://downloads.example.test/Scout-{ver}.zip"),1024,new('a',64),new('b',64),new($"https://updates.example.test/tag/v{ver}"),DateTimeOffset.UtcNow,"notes");

    var stableFeed=new Feed(_=>Task.FromResult<ScoutUpdateRelease?>(MakeRelease("0.14.0")));
    var previewFeed=new Feed(_=>Task.FromResult<ScoutUpdateRelease?>(MakeRelease("0.14.1-beta.1")));
    await using(var checker=new ScoutUpdateChecker("0.13.54-alpha.20261212",[new(ScoutUpdateChannel.Stable,stableSource,stableFeed),new(ScoutUpdateChannel.Preview,previewSource,previewFeed)]))
    {
        var snap=await checker.CheckAsync(true,ScoutUpdateCheckMode.Notify);
        Check(snap.State==ScoutUpdateState.Available&&snap.Release?.Version=="0.14.1-beta.1"&&snap.Source==previewSource,
            "multi-channel checker detects higher beta release from Preview while monitoring Stable+Preview");
    }

    var higherStable=new Feed(_=>Task.FromResult<ScoutUpdateRelease?>(MakeRelease("0.14.1")));
    await using(var checker=new ScoutUpdateChecker("0.14.0",[new(ScoutUpdateChannel.Stable,stableSource,higherStable),new(ScoutUpdateChannel.Preview,previewSource,previewFeed)]))
    {
        var snap=await checker.CheckAsync(true,ScoutUpdateCheckMode.Notify);
        Check(snap.State==ScoutUpdateState.Available&&snap.Release?.Version=="0.14.1"&&snap.Source==stableSource,
            "multi-channel checker prefers 0.14.1 Stable over 0.14.1-beta.1 Preview by SemVer precedence");
    }

    var emptyStable=new Feed(_=>Task.FromResult<ScoutUpdateRelease?>(null));
    var alphaPreview=new Feed(_=>Task.FromResult<ScoutUpdateRelease?>(MakeRelease("0.14.1-alpha.1")));
    await using(var checker=new ScoutUpdateChecker("0.14.0",[new(ScoutUpdateChannel.Stable,stableSource,emptyStable),new(ScoutUpdateChannel.Preview,previewSource,alphaPreview)]))
    {
        var snap=await checker.CheckAsync(true,ScoutUpdateCheckMode.Notify);
        Check(snap.State==ScoutUpdateState.Available&&snap.Release?.Version=="0.14.1-alpha.1"&&snap.Source==previewSource,
            "Stable build configured for All channels detects alpha updates from Preview");
    }

    var brokenPreview=new Feed(_=>Task.FromException<ScoutUpdateRelease?>(new HttpRequestException("offline")));
    await using(var checker=new ScoutUpdateChecker("0.14.0",[new(ScoutUpdateChannel.Stable,stableSource,emptyStable),new(ScoutUpdateChannel.Preview,previewSource,brokenPreview)]))
    {
        var snap=await checker.CheckAsync(true,ScoutUpdateCheckMode.Notify);
        Check(snap.State==ScoutUpdateState.Failed&&snap.Release is null,
            "multi-channel failure on Preview surfaces Failed rather than false UpToDate when no update was found");
    }
}
await DownloadChecks.Run(Check);
Console.WriteLine($"{checks} update contracts passed; only simulated HTTP handlers used; no network, archive download, process, registry or personal profile was used.");

sealed class Feed(Func<CancellationToken,Task<ScoutUpdateRelease?>> read):IScoutUpdateFeed
{public int Calls;public Task<ScoutUpdateRelease?> LatestAsync(ScoutUpdateChannel channel,CancellationToken token){Interlocked.Increment(ref Calls);return read(token);}}
sealed class Authenticity(bool accepted):IScoutUpdateAuthenticityVerifier
{public Task<bool> VerifyAsync(ScoutUpdateRelease release,ScoutVerifiedUpdatePayload payload,CancellationToken token)=>Task.FromResult(accepted);}
sealed class HttpFixture(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> send):HttpMessageHandler
{protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)=>send(request,token);}
sealed class UnknownLengthContent(byte[] bytes):HttpContent
{
    public int BytesRead;
    protected override bool TryComputeLength(out long length){length=0;return false;}
    protected override Task SerializeToStreamAsync(Stream stream,System.Net.TransportContext? context)=>throw new NotSupportedException();
    protected override Task<Stream> CreateContentReadStreamAsync()=>Task.FromResult<Stream>(new CountedStream(bytes,this));
    sealed class CountedStream(byte[] data,UnknownLengthContent owner):MemoryStream(data,false)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default)
        {int count=await base.ReadAsync(buffer,token);owner.BytesRead+=count;return count;}
    }
}
