using Scout.Core;
using Microsoft.Data.Sqlite;
using System.Text.Json;

int checks=0;
void Check(bool value,string description){if(!value)throw new Exception(description);Console.WriteLine("PASS "+description);checks++;}
if(args is ["--mft",var mftRoot,var mftCache])
{
    string rootPath=Path.GetFullPath(mftRoot),cache=Path.GetFullPath(mftCache);string? prior=null;bool completed=false;
    for(int pass=0;pass<2;pass++)
    {
        var files=MftDiscovery.Seed(rootPath,CancellationToken.None,out var report,cache);Console.WriteLine(report);
        using var db=new SqliteConnection("Data Source="+cache);db.Open();using var command=db.CreateCommand();command.CommandText="SELECT next,complete FROM discovery_cursor";using var rows=command.ExecuteReader();
        Check(rows.Read(),"MFT cursor persisted");string cursor=rows.GetString(0);bool end=rows.GetInt64(1)!=0;
        Check(end||MftDiscovery.NeedsContinuation(rootPath,cache),"partial MFT work remains admitted after the catalog is populated");
        if(prior is not null)Check(completed||end||cursor!=prior,"MFT resumes after reopening instead of restarting");prior=cursor;completed=end;
    }
    return;
}
if(args is ["--broker",var brokerRoot])
{
    using var first=NtfsBrokerClient.TryOpen([Path.GetFullPath(brokerRoot)],out var reason);
    Check(first is not null,"persistent broker available: "+reason);
    var state=first!.Query();Check(state.Next>=state.First,"real NTFS journal queried without elevation");
    var page=first.Enumerate(0,long.MaxValue);Check(page.End||page.Next>0,"scoped MFT enumeration progresses");
    var probe=Path.Combine(Path.GetFullPath(brokerRoot),"Journal_probe_renamed.txt");
    var identity=NtfsVolume.DirectoryId(probe);if(identity is not null)
    {
        ulong id=identity.Value;
        Check(first.Resolve(id)?.Equals(probe,StringComparison.OrdinalIgnoreCase)==true,"broker resolves an allowed source");
        using var restricted=NtfsBrokerClient.TryOpen([Path.GetDirectoryName(typeof(Program).Assembly.Location)!],out _);
        Check(restricted is not null&&restricted.Resolve(id) is null,"another scope cannot resolve the original source");
    }
    using var reopened=NtfsBrokerClient.TryOpen([Path.GetFullPath(brokerRoot)],out _);
    Check(reopened?.Query().Id==state.Id,"a new client session reconnects without another UAC");
    Console.WriteLine(checks+" live broker checks passed.");return;
}
var root=Path.Combine(Path.GetTempPath(),"Scout-core01-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
try
{
    foreach(string alias in new[]{"code","codigo","código","codice"})
    {var query=SearchQuery.Parse(alias+": buscar conexión");Check(query.CodeOnly&&query.Text=="conexión"&&query.Matches(Path.Combine(root,"sample.rs"))&&!query.Matches(Path.Combine(root,"sample.pdf")),"code alias: "+alias);}
    Check(SearchQuery.Parse("type:pdf in:\""+root+"\" control").Matches(Path.Combine(root,"doc.pdf")),"combined filters and quoted absolute root");
    Check(SearchQuery.Parse("\"code: literal\"").Filters.Count==0&&SearchQuery.Parse("https://example.test").Filters.Count==0,"quoted prefixes and URI stay literal");
    Check(SearchQuery.Parse("imagen:").Text==""&&SearchQuery.Parse("imagen:").HasFilters,"filter-only search");
    Check(SearchQuery.Parse("aplicación: editor").Target=="apps"&&SearchQuery.Parse("commande: son").Target=="system"&&SearchQuery.Parse("internet: Scout").Target=="web","localized target filters apply beyond files and code");
    foreach(string query in new[]{"configuraciones de red","network settings","paramètres réseau","Netzwerk Einstellungen","configurações de rede","impostazioni di rete"})
    {
        var match=CommandCatalog.All.Where(c=>c.Id.StartsWith("win:")).Select(c=>(Command:c,Score:ScoutActions.Score(c,query))).OrderByDescending(x=>x.Score).First();
        Check(match.Score!=int.MinValue&&match.Command.Id=="win:network","localized network action: "+query);
    }
    Check(ScoutActions.Score(CommandCatalog.All.Single(c=>c.Id=="win:sound"),"paramètres son")>int.MinValue&&ScoutActions.Score(CommandCatalog.All.Single(c=>c.Id=="win:display"),"impostazioni schermo")>int.MinValue,"localized settings apply to independent subjects");
    Check(SettingsCatalog.Target("win:network-properties")=="ms-settings:network-status"&&!CommandCatalog.All.Single(c=>c.Id=="win:network-properties").Title.Contains("Ethernet"),"IP action does not assume a wired adapter");
    Check(SettingsFocusCatalog.NetworkProperties(true).Navigation is {Length:1}&&SettingsFocusCatalog.NetworkProperties(false).Navigation is null,"Wi-Fi IP navigation opens hardware properties; wired navigation does not invoke an unrelated link");
    await using(var journal=new ChangeJournal(Path.Combine(root,"changes.sqlite")))
    {
        int opens=0;var pump=new NtfsChangePump(_=>{opens++;return(null,"access-denied");});
        await pump.PollAsync([root],journal);await pump.PollAsync([root],journal);Check(opens==1,"unavailable NTFS volume does not spin");
        await pump.RetryUnavailableAsync();await pump.PollAsync([root],journal);Check(opens==2,"capability change retries a previously unavailable volume");
    }
    var folder=Path.Combine(root,"corpus");Directory.CreateDirectory(folder);
    await File.WriteAllTextAsync(Path.Combine(folder,"personal.txt"),"Control de recursos, audio y persistencia durable.");
    await File.WriteAllTextAsync(Path.Combine(folder,"source.rs"),"pub fn recuperar() {\n    // control de recursos\n}\n");
    var store=new IndexStore(Path.Combine(root,"index.sqlite"));await store.IndexMetadataAsync([folder],null,CancellationToken.None);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256,CancellationToken.None)>0){}
    var filter=SearchQuery.Parse("código: control");var hits=store.SearchContent(filter.Text,token:CancellationToken.None,filter:filter);
    Check(hits.Count==1&&hits[0].Path.EndsWith("source.rs"),"filter applies before lexical admission");
    Check(store.SearchNames("",filter:SearchQuery.Parse("ext:txt")).Single().Title=="personal.txt","filter-only names");
    var doc=store.Documents().Single(d=>d.Path.EndsWith("personal.txt"));
    Check(store.VerifiedContent(doc,"local-user") is {Length:64},"normal extraction populates strong content identity");
    var chunks=CodeEvidence.Chunks(await File.ReadAllTextAsync(Path.Combine(folder,"source.rs")));
    var location=CodeEvidence.Locate(Path.Combine(folder,"source.rs"),chunks[0],chunks[0]);
    Check(location?.StartLine==1&&location.Symbol=="recuperar","code evidence has exact lines and a declaration hint");
    var graph=new DurableWorkGraph(store.WorkGraphPath);string group=DurableWorkGraph.Source(doc,"checks");
    string a=graph.Enqueue(group,"source"),b=graph.Enqueue(group,"text",a),c=graph.Enqueue(group,"media",a),d=graph.Enqueue(group,"publish",b,c);
    Check(graph.Claim(d) is null&&graph.Claim(b) is null,"DAG dependencies prevent premature admission");
    var first=graph.Claim(a)!;Check(first is not null&&graph.Claim(a) is null,"one owner per running stage");graph.Complete(first!,"source-proof",()=>true);
    graph.Complete(graph.Claim(b)!,"text",()=>true);Check(graph.Claim(d) is null,"publication waits for both branches");
    graph.Complete(graph.Claim(c)!,"media",()=>true);var last=graph.Claim(d)!;graph.Checkpoint(last,1);graph.Complete(last,"committed",()=>true);
    Check(new DurableWorkGraph(store.WorkGraphPath).Completed(d),"completed work survives coordinator recreation");
    bool rejected=false;try{graph.Complete(last,"stale",()=>true);}catch(SemanticSourceChangedException){rejected=true;}Check(rejected,"stale completion fence rejected");
    string retry=graph.Enqueue(group,"retry");var old=graph.Claim(retry)!;
    using(var db=new SqliteConnection("Data Source="+store.WorkGraphPath)){db.Open();using var command=db.CreateCommand();command.CommandText="UPDATE work_node SET lease_until=0 WHERE id=$id";command.Parameters.AddWithValue("$id",retry);command.ExecuteNonQuery();}
    var recovered=new DurableWorkGraph(store.WorkGraphPath).Claim(retry);Check(recovered is not null&&recovered.Fence>old.Fence,"expired work is reclaimed with a new fence");
    graph.Complete(recovered!,"recovery-check-finished",()=>true);
    string crashed=graph.Enqueue(group,"crashed");var abandoned=graph.Claim(crashed)!;
    using(var db=new SqliteConnection("Data Source="+store.WorkGraphPath))
    {db.Open();using var command=db.CreateCommand();command.CommandText="UPDATE work_owner SET started=0 WHERE owner=$owner";command.Parameters.AddWithValue("$owner",abandoned.Owner);command.ExecuteNonQuery();}
    var next=new DurableWorkGraph(store.WorkGraphPath).Claim(crashed);
    Check(next is not null&&next.Fence>abandoned.Fence,"dead process identity reclaims work without waiting ten minutes");
    graph.Complete(next!,"crash-check-finished",()=>true);
    var bound=doc with{ContentVersion=42};string binding=DurableWorkGraph.Source(bound,"binding");graph.Bind(binding,bound,"binding");graph.Enqueue(binding,"publish");
    Check(new DurableWorkGraph(store.WorkGraphPath).PendingBindings("binding").Single().Document.ContentVersion==42,"recovery preserves the full source version");
    await using(var derived=await DerivedWorkSession.BeginAsync(store,doc,"media-check",CancellationToken.None))
    {Check(derived is not null,"media admission verifies current source");derived!.Complete();}
    string derivedGroup=DurableWorkGraph.Source(doc,"media-check");Check(graph.Completed(derivedGroup+"/publish"),"media publication leaves a durable receipt");
    await using(var replay=await DerivedWorkSession.BeginAsync(store,doc,"media-check",CancellationToken.None))
    {Check(replay is not null&&!graph.Completed(derivedGroup+"/publish"),"missing sidecar invalidates completed materialization and admits replay");replay!.Complete();}
    var transcripts=new TranscriptStore(Path.Combine(root,"transcripts.sqlite"));
    var speech=new MediaText("control de recursos",[new("asr",0,19,StartSeconds:90,EndSeconds:94)]);
    transcripts.Put(doc,"speech-test",90,95,speech,()=>true);
    var spoken=transcripts.Search("control",path=>path==doc.Path?doc:null,CancellationToken.None);
    Check(spoken.Count==1&&spoken[0].Media?.StartSeconds==90,"FTS speech result retains its absolute interval");
    Check(transcripts.Search("control",_=>doc with{RevisionEpoch=doc.RevisionEpoch+1},CancellationToken.None).Count==0,"stale speech cannot enter search");
    // A semantic audio or frame hit used to show only "Audio · 25.0–55.0 s · cobertura
    // partial": nothing of what was said. It now carries the spoken segment of that moment.
    {
        string captionRoot=Path.Combine(root,"captions"),clips=Path.Combine(captionRoot,"clips");Directory.CreateDirectory(clips);
        string clip=Path.Combine(clips,"clip.mp4");File.WriteAllBytes(clip,new byte[64]);
        var captionStore=new IndexStore(Path.Combine(captionRoot,"index.sqlite"));captionStore.ConfigureAccess([clips]);
        await captionStore.IndexMetadataAsync([clips],null,CancellationToken.None);
        var clipDoc=captionStore.MediaDocuments().Single(d=>d.Path==clip);
        var spokenWindows=new TranscriptStore(Path.Combine(captionRoot,"transcripts.sqlite"));
        spokenWindows.Put(clipDoc,"speech-test",25,55,new("[Música]\nhay que revisar el presupuesto\nnos vemos el lunes\n",
            [new("asr",0,8,StartSeconds:25,EndSeconds:31),new("asr",9,30,StartSeconds:31.4,EndSeconds:36.2),new("asr",40,18,StartSeconds:40,EndSeconds:44)]),()=>true);
        SemanticHit Timed(string channel,double start,double? end)=>new(new Hit("clip.mp4",clip,"clips","Audio · cobertura partial",HitKinds.File){Media=new(channel,0,0,StartSeconds:start,EndSeconds:end)},.5f);
        var captioned=captionStore.AttachMediaCaptions([Timed("audio_native",25,37),Timed("video_frame",42,42),Timed("audio_native",46,50)]);
        Check(captioned[0].Hit.Preview=="hay que revisar el presupuesto"&&captioned[0].Hit.Media is {Channel:"audio_native",StartSeconds:31.4,EndSeconds:36.2},
            "a semantic audio hit carries the spoken segment of its window and that segment's own moment, never a sound tag");
        Check(captioned[1].Hit.Preview=="nos vemos el lunes"&&captioned[1].Hit.Media?.StartSeconds==42,"a video frame hit carries what was being said and still opens at its own frame");
        Check(captioned[2].Hit.Preview=="Audio · cobertura partial","a moment without speech keeps its window label");
        Check(MediaChannels.Clock(42.9)=="0:42"&&MediaChannels.Clock(725)=="12:05"&&MediaChannels.Clock(3729)=="1:02:09","media positions read as a player shows them");
        File.WriteAllBytes(clip,new byte[96]);await captionStore.UpdatePathsAsync([clip],[clips]);
        Check(captionStore.AttachMediaCaptions([Timed("audio_native",25,37)])[0].Hit.Preview=="Audio · cobertura partial","a changed file never shows the old revision's caption");
    }
    var phrases=Enumerable.Range(0,100).Select(i=>new Hit("Document "+i,"C:/docs/"+i+".txt","","[red car]","Archivo"){PhraseMatch=true}).ToArray();
    var image=new Hit("photo.png","C:/photos/photo.png","","Contenido visual","Archivo"){Media=new("image_visual",0,0)};
    Check(HybridSearch.Fuse("red car",phrases,[],[new(image,.7f)]).Any(h=>h.Hit.Path==image.Path),"100 phrase matches no longer erase the independent media head");
    using var cancel=new CancellationTokenSource();cancel.Cancel();bool cancelled=false;try{ResourceGovernor.Process.PaceIo(1,false,cancel.Token);}catch(OperationCanceledException){cancelled=true;}Check(cancelled,"I/O pacing respects cancellation");
    OfficeAndSyntaxChecks.Run(root,Check);
    PassageChecks.Run(Check);
    if(args is ["--speech",var manifest,var wave])
    {
        using var json=JsonDocument.Parse(File.ReadAllText(manifest));
        var options=new MediaOptions{AsrEnabled=true,AllowExternalProcesses=true,TimeoutSeconds=180,
            Whisper=JsonSerializer.Deserialize<MediaArtifact>(json.RootElement.GetProperty("Whisper"))!,WhisperModel=JsonSerializer.Deserialize<MediaArtifact>(json.RootElement.GetProperty("Model"))!,
            WhisperDependencies=JsonSerializer.Deserialize<Dictionary<string,string>>(json.RootElement.GetProperty("Dependencies"))!};
        await using var session=await WhisperWindowSession.CreateAsync(options,CancellationToken.None);
        var transcript=await session!.TranscribeAsync(await File.ReadAllBytesAsync(wave),40,30,CancellationToken.None);
        Check(transcript.Text.Contains("country",StringComparison.OrdinalIgnoreCase)&&transcript.Evidence.All(e=>e.StartSeconds>=40),"real speech transcribes locally and offsets its evidence");
    }
    Console.WriteLine($"{checks} checks passed; production data untouched.");
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(root,true);}
