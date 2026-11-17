using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Scout.Setup.Core;

if (args is ["--hold", var readyFile])
{
    File.WriteAllText(readyFile, "ready");
    await Task.Delay(Timeout.InfiniteTimeSpan);
    return;
}
if(args is ["--crash",var fixture,var boundary])
{
    var engine=new TransactionalInstaller(new FixtureHost{Checkpoint=async(name,_)=>
    {
        if(boundary=="hold"&&name=="staged"){File.WriteAllText(Path.Combine(fixture,"ready"),"ready");await Task.Delay(Timeout.InfiniteTimeSpan);return;}
        if(name!=boundary)return;
        Environment.Exit(92);await Task.CompletedTask;
    }});
    var progress=new InlineProgress(p=>{if(boundary=="copying"&&p.Phase==InstallationPhase.Copying)Environment.Exit(92);});
    await engine.InstallAsync(new(Path.Combine(fixture,"new"),Path.Combine(fixture,"active"),PackageManifest.Load(Path.Combine(fixture,"new",PackageManifest.FileName))),progress);
    return;
}
int checks=0;void Check(bool success,string label){if(!success)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
async Task Reject<T>(Func<Task> operation,string label)where T:Exception
{bool failed=false;try{await operation();}catch(T){failed=true;}Check(failed,label);}
string root=Path.Combine(Path.GetTempPath(),"scout-setup-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
var idle=new FixtureHost();var installer=new TransactionalInstaller(idle);
async Task<PackageManifest> Payload(string directory,string version)
{
    Directory.CreateDirectory(directory);Directory.CreateDirectory(Path.Combine(directory,"ntfs-service"));
    await File.WriteAllTextAsync(Path.Combine(directory,"Scout.exe"),"fixture executable "+version);
    await File.WriteAllTextAsync(Path.Combine(directory,"Scout.dll"),"fixture assembly "+version);
    await File.WriteAllBytesAsync(Path.Combine(directory,"ntfs-service","Scout.Ntfs.Service.exe"),Enumerable.Range(0,260000).Select(i=>(byte)(i+version[0])).ToArray());
    var manifest=await PackageManifest.CreateAsync(directory,version);manifest.Save(Path.Combine(directory,PackageManifest.FileName));return manifest;
}
string Hash(string file)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
async Task<(string Root,PackageManifest New)> Fixture(string name)
{
    string folder=Path.Combine(root,name);Directory.CreateDirectory(folder);var first=await Payload(Path.Combine(folder,"old"),"1");var next=await Payload(Path.Combine(folder,"new"),"2");
    await installer.InstallAsync(new(Path.Combine(folder,"old"),Path.Combine(folder,"active"),first));return(folder,next);
}
async Task<Process> Crash(string fixture,string boundary)
{
    string executable=Environment.ProcessPath!;var start=new ProcessStartInfo(executable){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true};
    if(Path.GetFileNameWithoutExtension(executable).Equals("dotnet",StringComparison.OrdinalIgnoreCase))start.ArgumentList.Add(typeof(Program).Assembly.Location);
    foreach(string value in new[]{"--crash",fixture,boundary})start.ArgumentList.Add(value);
    var process=Process.Start(start)!;await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
    Check(process.ExitCode==92,"real process interruption reached "+boundary+" without running installer catch/finally");return process;
}
try
{
    await BundledRuntimeChecks.Run(root,Check);
    await ProductRepairChecks.Run(root,Check);
    await UninstallerHardeningChecks.Run(root, Check);
    string payload=Path.Combine(root,"payload"),active=Path.Combine(root,"active");var manifest=await Payload(payload,"1.0");var restored=PackageManifest.Load(Path.Combine(payload,PackageManifest.FileName));
    Check(restored.Files.Count==3&&restored.Product=="Scout","real candidate manifest round-trips lengths hashes and payload paths");
    var progress=new List<InstallationProgress>();var installed=await installer.InstallAsync(new(payload,active,manifest),new InlineProgress(progress.Add));
    Check(installed is{Version:"1.0",Files:3,ReplacedExisting:false}&&Hash(Path.Combine(payload,"Scout.dll"))==Hash(Path.Combine(active,"Scout.dll")),"first installation copies and verifies actual source bytes rather than generating demo files");
    Check(progress.First().Percent==0&&progress.Last() is{Phase:InstallationPhase.Completed,Percent:100}&&progress.Where(p=>p.Phase==InstallationPhase.Copying).All(p=>p.Percent<=45),"progress uses real bytes and verification before reporting completed installation");
    Check(progress.Single(p=>p.Phase==InstallationPhase.Committing) is var commit&&commit.CompletedBytes==installed.Bytes&&commit.CompletedBytes==commit.TotalBytes&&commit.CompletedFiles==commit.TotalFiles,"commit retains the verified byte and file totals before durable completion");
    var upgraded=await Fixture("upgrade");string target=Path.Combine(upgraded.Root,"active");string before=Hash(Path.Combine(target,"Scout.dll"));
    await installer.InstallAsync(new(Path.Combine(upgraded.Root,"new"),target,upgraded.New));
    Check(before!=Hash(Path.Combine(target,"Scout.dll"))&&!Directory.EnumerateFileSystemEntries(upgraded.Root,".active.scout-backup-*").Any(),"verified replacement commits the new payload and cleans only its owned previous binaries");
    string userData=Path.Combine(root,"user-data");Directory.CreateDirectory(userData);await File.WriteAllTextAsync(Path.Combine(userData,"index.sqlite"),"private index");
    await File.WriteAllTextAsync(Path.Combine(active,"settings.json"),"private preferences");
    await Reject<InstallationRecoveryException>(()=>installer.InstallAsync(new(payload,active,manifest)),"unexpected personal settings inside a managed installation prevent replacement instead of being deleted");
    Check(File.ReadAllText(Path.Combine(userData,"index.sqlite"))=="private index"&&File.ReadAllText(Path.Combine(active,"settings.json"))=="private preferences","installer preserves external data and unexpected preferences byte-for-byte");
    string unmanaged=Path.Combine(root,"unmanaged");Directory.CreateDirectory(unmanaged);File.WriteAllText(Path.Combine(unmanaged,"Scout.exe"),"legacy");
    await Reject<FileNotFoundException>(()=>installer.InstallAsync(new(payload,unmanaged,manifest)),"legacy or foreign directories without ownership metadata are never silently adopted");
    Check(File.ReadAllText(Path.Combine(unmanaged,"Scout.exe"))=="legacy","unmanaged installation remains intact after rejection");
    foreach(string path in new[]{"../escape.dll","/absolute.dll","C:/escape.dll","a:stream","sub/../escape.dll","CON.txt","nul.txt","a./b.dll","data/cache.dll","models/model.dll","settings.json","file.sqlite-wal","model.gguf","preferences.json"})
    {
        var invalid=manifest with{Files=manifest.Files.Concat([new PackageFile(path,1,new string('A',64))]).ToArray()};
        await Reject<InvalidDataException>(()=>installer.InstallAsync(new(payload,Path.Combine(root,"invalid"),invalid)),"manifest rejects unsafe or personal-data path "+path);
    }
    var duplicate=manifest with{Files=manifest.Files.Concat([manifest.Files[0] with{Path=manifest.Files[0].Path.ToUpperInvariant()}]).ToArray()};
    await Reject<InvalidDataException>(()=>installer.InstallAsync(new(payload,Path.Combine(root,"duplicate"),duplicate)),"Windows case aliases cannot collide in a package manifest");
    var bad=await Fixture("corrupt");string corruptTarget=Path.Combine(bad.Root,"active"),oldHash=Hash(Path.Combine(corruptTarget,"Scout.dll"));
    File.WriteAllText(Path.Combine(bad.Root,"new","Scout.dll"),"corrupt bytes");
    await Reject<InvalidDataException>(()=>installer.InstallAsync(new(Path.Combine(bad.Root,"new"),corruptTarget,bad.New)),"modified source bytes fail integrity verification before active replacement");
    Check(Hash(Path.Combine(corruptTarget,"Scout.dll"))==oldHash&&!await installer.RecoverAsync(corruptTarget),"integrity failure leaves the old active payload and finishes its safe rollback");
    await Reject<InstallationBusyException>(()=>new TransactionalInstaller(new FixtureHost{Busy=true}).InstallAsync(new(payload,Path.Combine(root,"busy"),manifest)),"an in-use installation is rejected before staging or publication");
    var cancelFixture=await Fixture("cancel");string cancelTarget=Path.Combine(cancelFixture.Root,"active"),cancelOld=Hash(Path.Combine(cancelTarget,"Scout.dll"));using var cancel=new CancellationTokenSource();
    var cancelling=new TransactionalInstaller(new FixtureHost{Checkpoint=(name,_)=>{if(name=="previous-moved")cancel.Cancel();return ValueTask.CompletedTask;}});
    await Reject<OperationCanceledException>(()=>cancelling.InstallAsync(new(Path.Combine(cancelFixture.Root,"new"),cancelTarget,cancelFixture.New),token:cancel.Token),"cancellation after the previous-directory swap rolls back instead of reporting success");
    Check(Hash(Path.Combine(cancelTarget,"Scout.dll"))==cancelOld,"cancelled commit restores the exact previous executable set");
    foreach(string checkpoint in new[]{"stage-created","copying","staged","previous-moved","published","committed"})
    {
        var crash=await Fixture("crash-"+checkpoint);string destination=Path.Combine(crash.Root,"active"),old=Hash(Path.Combine(destination,"Scout.dll")),fresh=Hash(Path.Combine(crash.Root,"new","Scout.dll"));
        using var process=await Crash(crash.Root,checkpoint);Check(await installer.RecoverAsync(destination),"reopen recovers the durable transaction at "+checkpoint);
        Check(Hash(Path.Combine(destination,"Scout.dll"))==(checkpoint=="committed"?fresh:old),"recovery respects durable commit boundary at "+checkpoint);
        Check(!await installer.RecoverAsync(destination),"recovery is idempotent at "+checkpoint);
    }
    foreach(string checkpoint in new[]{"staged","committed"})
    {
        var orphan=await Fixture("metadata-orphan-"+checkpoint);using(var process=await Crash(orphan.Root,checkpoint)){}
        string orphanJournal=Path.Combine(orphan.Root,".active.scout-transaction.json");var transaction=JsonNode.Parse(File.ReadAllText(orphanJournal))!;
        string id=transaction["Id"]!.GetValue<string>(),directory=checkpoint=="staged"?transaction["Stage"]!.GetValue<string>():Path.Combine(orphan.Root,"active");
        File.WriteAllText(Path.Combine(directory,".scout-installation.json.writing-"+id),"{partial metadata");
        Check(await installer.RecoverAsync(Path.Combine(orphan.Root,"active")),"recovery recognizes only its nonce-bound interrupted marker write at "+checkpoint);
    }
    var emptyBackup=await Fixture("empty-backup");using(var process=await Crash(emptyBackup.Root,"committed")){}
    string backupRoot=Directory.GetDirectories(emptyBackup.Root,".active.scout-backup-*").Single();Directory.Delete(backupRoot,true);Directory.CreateDirectory(Path.Combine(backupRoot,"nested"));
    Check(await installer.RecoverAsync(Path.Combine(emptyBackup.Root,"active"))&&!Directory.Exists(backupRoot),"recovery finishes cleanup interrupted after the previous marker was deleted");
    var foreignTemp=await Fixture("foreign-temp");using(var process=await Crash(foreignTemp.Root,"staged")){}
    var foreignJournal=JsonNode.Parse(File.ReadAllText(Path.Combine(foreignTemp.Root,".active.scout-transaction.json")))!;
    string foreignStage=foreignJournal["Stage"]!.GetValue<string>(),foreignFile=Path.Combine(foreignStage,".scout-installation.json.writing-"+Guid.NewGuid().ToString("N"));File.WriteAllText(foreignFile,"foreign bytes");
    await Reject<InstallationRecoveryException>(()=>installer.RecoverAsync(Path.Combine(foreignTemp.Root,"active")),"a different metadata nonce is preserved instead of wildcard deletion");
    Check(File.ReadAllText(foreignFile)=="foreign bytes","recovery never removes another writer's metadata temporary file");
    var collision=await Fixture("metadata-collision");string? conflictFile=null;
    var conflicts=new TransactionalInstaller(new FixtureHost{Checkpoint=(name,_)=>
    {
        if(name=="stage-created")
        {string stage=Directory.GetDirectories(collision.Root,".active.scout-stage-*").Single(),id=stage[^32..];conflictFile=Path.Combine(stage,".scout-installation.json.writing-"+id);File.WriteAllText(conflictFile,"preexisting foreign metadata");}
        return ValueTask.CompletedTask;
    }});
    await Reject<InstallationRecoveryException>(()=>conflicts.InstallAsync(new(Path.Combine(collision.Root,"new"),Path.Combine(collision.Root,"active"),collision.New)),"preexisting deterministic metadata temp is never removed by a failed CreateNew");
    Check(conflictFile is not null&&File.ReadAllText(conflictFile)=="preexisting foreign metadata","metadata write conflict conserves foreign bytes and the old active installation");
    await Reject<InstallationRecoveryException>(()=>installer.RecoverAsync(Path.Combine(collision.Root,"active")),"known metadata conflict cannot be reinterpreted as an owned interrupted write on reopen");
    var lockedFixture=await Fixture("lock");string lockedTarget=Path.Combine(lockedFixture.Root,"active");
    string childExecutable=Environment.ProcessPath!;var childStart=new ProcessStartInfo(childExecutable){UseShellExecute=false};
    if(Path.GetFileNameWithoutExtension(childExecutable).Equals("dotnet",StringComparison.OrdinalIgnoreCase))childStart.ArgumentList.Add(typeof(Program).Assembly.Location);
    foreach(string argument in new[]{"--crash",lockedFixture.Root,"hold"})childStart.ArgumentList.Add(argument);
    using(var child=Process.Start(childStart)!)
    {
        try
        {
            for(int i=0;i<500&&!File.Exists(Path.Combine(lockedFixture.Root,"ready"))&&!child.HasExited;i++)await Task.Delay(10);
            Check(File.Exists(Path.Combine(lockedFixture.Root,"ready")),"separate installer process owns a staged physical transaction");
            await Reject<InstallationRecoveryException>(()=>installer.InstallAsync(new(Path.Combine(lockedFixture.Root,"new"),lockedTarget,lockedFixture.New)),"second process cannot install over a live transaction owner");
            await Reject<InstallationRecoveryException>(()=>installer.RecoverAsync(lockedTarget),"recovery cannot steal a live transaction owner's lock");
        }
        finally{if(!child.HasExited)child.Kill(true);await child.WaitForExitAsync();}
    }
    Check(await installer.RecoverAsync(lockedTarget),"OS releases a crashed process lock and permits safe recovery");
    var retained=await Fixture("retained-backup");string retainedTarget=Path.Combine(retained.Root,"active");
    var modifiesBackup=new TransactionalInstaller(new FixtureHost{Checkpoint=(name,_)=>
    {
        if(name=="committed")File.WriteAllText(Path.Combine(Directory.GetDirectories(retained.Root,".active.scout-backup-*").Single(),"Scout.dll"),"modified after capture");
        return ValueTask.CompletedTask;
    }});
    await modifiesBackup.InstallAsync(new(Path.Combine(retained.Root,"new"),retainedTarget,retained.New));
    string retainedBackup=Directory.GetDirectories(retained.Root,".active.scout-backup-*").Single();
    Check(File.ReadAllText(Path.Combine(retainedBackup,"Scout.dll"))=="modified after capture","cleanup preserves changed backup bytes instead of trusting only their managed filenames");
    await Reject<InstallationRecoveryException>(()=>installer.RecoverAsync(retainedTarget),"recovery preserves altered backup and its journal for explicit inspection");
    Check(Hash(Path.Combine(retainedTarget,"Scout.dll"))==Hash(Path.Combine(retained.Root,"new","Scout.dll")),"cleanup deferral never rolls back the already committed new installation");
    var fenced=await Fixture("fenced");using(var process=await Crash(fenced.Root,"published")){}
    string journal=Path.Combine(fenced.Root,".active.scout-transaction.json");var node=JsonNode.Parse(File.ReadAllText(journal))!;node["Backup"]=userData;File.WriteAllText(journal,node.ToJsonString());
    await Reject<InstallationRecoveryException>(()=>installer.RecoverAsync(Path.Combine(fenced.Root,"active")),"a tampered journal cannot redirect cleanup into another directory");
    Check(File.ReadAllText(Path.Combine(userData,"index.sqlite"))=="private index","rejected recovery leaves unrelated data untouched");
    var markerFixture=await Fixture("marker-fence");using(var process=await Crash(markerFixture.Root,"published")){}
    string marker=Path.Combine(markerFixture.Root,"active",".scout-installation.json");var ownership=JsonNode.Parse(File.ReadAllText(marker))!;ownership["Manifest"]!["Version"]="tampered";File.WriteAllText(marker,ownership.ToJsonString());
    await Reject<InstallationRecoveryException>(()=>installer.RecoverAsync(Path.Combine(markerFixture.Root,"active")),"journal manifest hash fences a replaced ownership marker before recovery deletion");
    var stable=await Fixture("regressed");string stableTarget=Path.Combine(stable.Root,"active"),stableHash=Hash(Path.Combine(stableTarget,"Scout.dll"));
    string stableMarker=Path.Combine(stableTarget,".scout-installation.json");var stableNode=JsonNode.Parse(File.ReadAllText(stableMarker))!;
    string stableId=stableNode["InstallationId"]!.GetValue<string>();string prefix=Path.Combine(stable.Root,".active.scout-");
    var manifestForHash=PackageManifest.Load(Path.Combine(stable.Root,"old",PackageManifest.FileName));
    string digest=Convert.ToHexString(SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(manifestForHash)));
    var forged=new{SchemaVersion=1,Product="Scout",Id=stableId,Destination=stableTarget,Stage=prefix+"stage-"+stableId,Backup=prefix+"backup-"+stableId,PreviousExisted=false,PreviousId=(string?)null,ManifestHash=digest,PreviousManifestHash=(string?)null,State="Copying"};
    File.WriteAllText(prefix+"transaction.json",System.Text.Json.JsonSerializer.Serialize(forged));
    await Reject<InstallationRecoveryException>(()=>installer.RecoverAsync(stableTarget),"regressed or forged noncommitted journal cannot retire an independently committed installation");
    Check(Hash(Path.Combine(stableTarget,"Scout.dll"))==stableHash,"independent commit receipt preserves stable installation under journal regression");
    if(!OperatingSystem.IsWindows())
    {
        string linked=Path.Combine(root,"linked-payload");Directory.CreateDirectory(linked);File.CreateSymbolicLink(Path.Combine(linked,"Scout.exe"),Path.Combine(payload,"Scout.exe"));File.Copy(Path.Combine(payload,"Scout.dll"),Path.Combine(linked,"Scout.dll"));
        await Reject<IOException>(async()=>{await PackageManifest.CreateAsync(linked,"1");},"payload discovery rejects symbolic links instead of importing linked originals");
        string linkDestination=Path.Combine(root,"link-destination");Directory.CreateSymbolicLink(linkDestination,userData);
        await Reject<IOException>(()=>installer.InstallAsync(new(payload,linkDestination,manifest)),"destination reparse or symbolic-link escape is rejected before any write");
    }
    var callbacks=new Queue<Action>();var displayed=new List<InstallationProgress>();
    var startupNotice=Scout.Setup.SetupNotice.FromException(new Scout.Setup.SetupIntegrationException("Se conservó la entrada personalizada.","The custom entry was preserved."),"Integración pendiente: ","Integration pending: ");
    Check(startupNotice.Text(true)=="Integration pending: The custom entry was preserved."&&startupNotice.Text(false)=="Integración pendiente: Se conservó la entrada personalizada.","retained host warnings follow language changes without losing their original reason");
    var runtimeNotice=new Scout.Setup.SetupNotice("Falta runtime","Runtime missing",true);
    Check(runtimeNotice.BlocksLaunch&&runtimeNotice.Text(true)=="Runtime missing"&&runtimeNotice.Text(false)=="Falta runtime","runtime launch blocking is typed and independent of translated text");
    Check(Scout.Setup.SetupNotice.FromException(new IOException("OS diagnostic 123")).Text(true)=="OS diagnostic 123","unknown system diagnostics remain visible rather than being hidden by localization");
    using(var coalescing=new Scout.Setup.CoalescingInstallationProgress(callbacks.Enqueue,displayed.Add))
    {
        for(int i=0;i<100000;i++)coalescing.Report(new(InstallationPhase.Copying,i,100000,0,1));
        Check(callbacks.Count==1&&displayed.Count==0,"100000 real engine progress reports retain one queued UI callback");
        callbacks.Dequeue()();Check(displayed.Single().CompletedBytes==99999,"coalesced UI callback displays the latest actual byte count");
        coalescing.Report(new(InstallationPhase.Completed,100000,100000,1,1));Check(callbacks.Count==1,"new real progress after flush schedules another bounded UI update");
        coalescing.Dispose();callbacks.Dequeue()();Check(displayed.Count==1,"disposing progress revokes a queued callback before another operation starts");
        coalescing.Report(new(InstallationPhase.Copying,1,100000,0,1));Check(callbacks.Count==0,"disposed progress cannot retain new queued updates");
    }

    // Streaming IncrementalHash check for multi-chunk >= 1 MiB and small files.
    string streamPayload = Path.Combine(root, "stream-payload");
    string streamActive = Path.Combine(root, "stream-active");
    Directory.CreateDirectory(streamPayload);
    await File.WriteAllTextAsync(Path.Combine(streamPayload, "Scout.exe"), "small exec");
    await File.WriteAllTextAsync(Path.Combine(streamPayload, "Scout.dll"), "small dll");
    byte[] largeBytes = new byte[1280 * 1024];
    for (int i = 0; i < largeBytes.Length; i++)
    {
        largeBytes[i] = (byte)(i * 31 + 7);
    }
    await File.WriteAllBytesAsync(Path.Combine(streamPayload, "large.bin"), largeBytes);
    var streamManifest = await PackageManifest.CreateAsync(streamPayload, "2.0");
    var streamResult = await installer.InstallAsync(new(streamPayload, streamActive, streamManifest));
    Check(
        streamResult.Files == 3 && Hash(Path.Combine(streamActive, "large.bin")) == Hash(Path.Combine(streamPayload, "large.bin")),
        "streaming IncrementalHash copy verifies both small files and multi-buffer >=1MiB files accurately");

    // Corrupting large.bin bytes with same length fails during streaming Copy before destination exists.
    byte[] badLarge = (byte[])largeBytes.Clone();
    badLarge[700 * 1024] ^= 0xFF;
    await File.WriteAllBytesAsync(Path.Combine(streamPayload, "large.bin"), badLarge);
    string streamCorruptTarget = Path.Combine(root, "stream-corrupt-active");
    await Reject<InvalidDataException>(
        () => installer.InstallAsync(new(streamPayload, streamCorruptTarget, streamManifest)),
        "streaming IncrementalHash catches mid-file corruption without redundant post-copy re-reads");
    Check(!Directory.Exists(streamCorruptTarget), "failed streaming hash check never publishes destination");

    // RecoverLocked with requireComplete: false recovers partial uncommitted destination cleanup.
    var partialCrash = await Fixture("partial-recovery");
    string partialActive = Path.Combine(partialCrash.Root, "active");
    string partialOldHash = Hash(Path.Combine(partialActive, "Scout.dll"));
    using (await Crash(partialCrash.Root, "published"))
    {
    }
    File.Delete(Path.Combine(partialActive, "Scout.dll"));
    Check(await installer.RecoverAsync(partialActive), "RecoverLocked resumes partial uncommitted destination cleanup with requireComplete: false");
    Check(Hash(Path.Combine(partialActive, "Scout.dll")) == partialOldHash, "partial uncommitted recovery restores the exact previous installation");
    Check(!await installer.RecoverAsync(partialActive), "partial recovery is idempotent");

    // Partial destination recovery must still refuse foreign files.
    var partialForeign = await Fixture("partial-foreign");
    string partialForeignActive = Path.Combine(partialForeign.Root, "active");
    using (await Crash(partialForeign.Root, "published"))
    {
    }
    File.Delete(Path.Combine(partialForeignActive, "Scout.dll"));
    File.WriteAllText(Path.Combine(partialForeignActive, "user-note.txt"), "keep me");
    await Reject<InstallationRecoveryException>(
        () => installer.RecoverAsync(partialForeignActive),
        "partial recovery still preserves uncommitted destination if an unknown file is present");
    Check(File.ReadAllText(Path.Combine(partialForeignActive, "user-note.txt")) == "keep me", "foreign file survives rejected partial recovery");

    // LocalInstallationHost.IsInstallationInUseAsync detects real process running under destination.
    var localHost = new LocalInstallationHost();
    Check(!await localHost.IsInstallationInUseAsync(Path.Combine(root, "nonexistent-dest"), CancellationToken.None), "LocalInstallationHost returns false for missing destination");
    string exePath = Environment.ProcessPath!;
    if (OperatingSystem.IsWindows() && !Path.GetFileNameWithoutExtension(exePath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
    {
        string inUseDest = Path.Combine(root, "in-use-dest");
        string otherDest = Path.Combine(root, "other-dest");
        string subRuntime = Path.Combine(inUseDest, "runtime");
        Directory.CreateDirectory(subRuntime);
        Directory.CreateDirectory(otherDest);

        string baseDir = AppContext.BaseDirectory;
        foreach (string file in Directory.EnumerateFiles(baseDir))
        {
            string ext = Path.GetExtension(file);
            if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".dll", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".json", StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(file, Path.Combine(subRuntime, Path.GetFileName(file)), true);
            }
        }

        string hostExe = Path.Combine(subRuntime, Path.GetFileName(exePath));
        string holdReady = Path.Combine(root, "in-use-ready");
        var holdStart = new ProcessStartInfo(hostExe)
        {
            UseShellExecute = false
        };
        holdStart.ArgumentList.Add("--hold");
        holdStart.ArgumentList.Add(holdReady);

        using var holdProcess = Process.Start(holdStart)!;
        try
        {
            for (int i = 0; i < 500 && !File.Exists(holdReady) && !holdProcess.HasExited; i++)
            {
                await Task.Delay(10);
            }

            Check(File.Exists(holdReady), "in-use fixture process started inside destination");
            Check(await localHost.IsInstallationInUseAsync(inUseDest, CancellationToken.None), "LocalInstallationHost detects running process inside destination via QueryFullProcessImageName");
            Check(!await localHost.IsInstallationInUseAsync(otherDest, CancellationToken.None), "LocalInstallationHost ignores processes running outside destination");
        }
        finally
        {
            if (!holdProcess.HasExited)
            {
                holdProcess.Kill(true);
            }
            await holdProcess.WaitForExitAsync();
        }

        Check(!await localHost.IsInstallationInUseAsync(inUseDest, CancellationToken.None), "LocalInstallationHost clears busy state after child process exits");
    }

    Console.WriteLine($"{checks} setup checks passed; temporary real files and process crashes only, no Windows UAC/SCM acceptance.");
}
finally{Directory.Delete(root,true);}
sealed class FixtureHost:IInstallationHost
{
    public bool Busy;
    public Func<string,CancellationToken,ValueTask>? Checkpoint;
    public Task<bool> IsInstallationInUseAsync(string destination,CancellationToken token)=>Task.FromResult(Busy);
    public ValueTask OnCheckpointAsync(string name,CancellationToken token)=>Checkpoint?.Invoke(name,token)??ValueTask.CompletedTask;
}
sealed class InlineProgress(Action<InstallationProgress> report):IProgress<InstallationProgress>
{public void Report(InstallationProgress value)=>report(value);}
