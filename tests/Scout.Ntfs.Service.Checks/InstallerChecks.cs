using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Scout.Ntfs.Service;

/// <summary>Payload selection, hash verification and staged publication of the NTFS service.</summary>
static class InstallerChecks
{
    const string Owner="S-1-5-21-1000-1000-1000-1001";
    static readonly string[] ServiceFiles=["Scout.Ntfs.Service.exe","Scout.Ntfs.Service.dll","Scout.Core.dll",@"runtimes\win-x64\native\e_sqlite3.dll"];

    sealed record Fixture(string Source,string ServiceRoot,string Marker);

    // Builds <case>\install\{Scout.exe, ntfs-service\..., .scout-installation.json} like the
    // transactional installer leaves it, plus an empty protected root for publication.
    static Fixture Create(string parent,string name,Action<JsonObject>? editMarker=null)
    {
        string folder=Path.Combine(parent,name);
        string install=Path.Combine(folder,"install");
        string source=Path.Combine(install,ServicePayload.PayloadFolder);
        var entries=new JsonArray();
        void Add(string relative,string content)
        {
            string path=Path.Combine(install,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,content);
            byte[] bytes=File.ReadAllBytes(path);
            entries.Add(new JsonObject{["Path"]=relative.Replace('\\','/'),["Length"]=bytes.Length,["Sha256"]=Convert.ToHexString(SHA256.HashData(bytes))});
        }
        Add("Scout.exe","application outside the service payload");
        foreach(string file in ServiceFiles)
            Add(Path.Combine(ServicePayload.PayloadFolder,file),"content of "+file);
        var marker=new JsonObject
        {
            ["SchemaVersion"]=1,["Product"]="Scout",["InstallationId"]=Guid.NewGuid().ToString("N"),["State"]="committed",
            ["Manifest"]=new JsonObject{["SchemaVersion"]=1,["Product"]="Scout",["Version"]="0.13.12-test",["Files"]=entries},
        };
        editMarker?.Invoke(marker);
        string markerPath=Path.Combine(install,ServicePayload.InstallationMarker);
        File.WriteAllText(markerPath,marker.ToJsonString());
        string serviceRoot=Path.Combine(folder,"protected","ScoutNtfs-fixture");
        Directory.CreateDirectory(serviceRoot);
        return new(source,serviceRoot,markerPath);
    }

    static bool Rejects<T>(Action action) where T:Exception
    {
        try{action();}
        catch(T){return true;}
        return false;
    }

    static string[] Entries(string directory)=>Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName).Order().ToArray()!;

    public static void Run(string parent,Action<bool,string> check)
    {
        // Declared selection: only ntfs-service/ entries, relative to the service folder.
        var valid=Create(parent,"valid");
        var payload=ServicePayload.ReadDeclared(valid.Source);
        check(payload.Files.Count==ServiceFiles.Length&&payload.Files.All(f=>!f.Path.StartsWith("ntfs-service",StringComparison.OrdinalIgnoreCase))
            &&payload.Files.Any(f=>f.Path==@"runtimes\win-x64\native\e_sqlite3.dll"),"service payload selects exactly the ntfs-service entries of the committed marker");
        check(Rejects<InvalidDataException>(()=>ServicePayload.ReadDeclared(Path.Combine(valid.Source,"runtimes"))),"payload is only read from the package's ntfs-service folder");

        string published=ServicePayload.Stage(valid.Source,payload,valid.ServiceRoot,Owner,_=>{});
        check(Path.GetFileName(published)==ServicePayload.Identity(payload)&&Entries(valid.ServiceRoot).SequenceEqual([ServicePayload.Identity(payload)]),
            "publication creates one content-addressed version folder and leaves no staging folder");
        check(File.ReadAllText(Path.Combine(published,ServicePayload.OwnerFile))==Owner&&File.Exists(Path.Combine(published,ServicePayload.ManifestFile)),
            "published folder records owner SID and its declared file list");
        ServicePayload.VerifyPublished(published,payload,Owner);
        check(true,"published folder verifies byte-for-byte against the declared hashes");
        check(Rejects<InvalidDataException>(()=>ServicePayload.VerifyPublished(published,payload,"S-1-5-21-9-9-9-9")),"published folder bound to another owner is rejected");

        int copies=0;
        string reused=ServicePayload.Stage(valid.Source,payload,valid.ServiceRoot,Owner,_=>{},(from,to)=>copies++);
        check(reused==published&&copies==0,"an identical verified version is reused without copying");

        // A binary altered after the marker was written is rejected before any publication.
        var altered=Create(parent,"altered");
        File.WriteAllText(Path.Combine(altered.Source,"Scout.Core.dll"),"tampered library of equal intent");
        var alteredPayload=ServicePayload.ReadDeclared(altered.Source);
        bool alteredRejected=Rejects<InvalidDataException>(()=>ServicePayload.Stage(altered.Source,alteredPayload,altered.ServiceRoot,Owner,_=>{}));
        check(alteredRejected&&Entries(altered.ServiceRoot).Length==0,"altered binary is rejected and nothing is published or left staged");

        // Same length, different bytes: the hash, not the size, decides.
        var sameLength=Create(parent,"same-length");
        string target=Path.Combine(sameLength.Source,"Scout.Ntfs.Service.exe");
        string original=File.ReadAllText(target);
        File.WriteAllText(target,new string('x',original.Length));
        var sameLengthPayload=ServicePayload.ReadDeclared(sameLength.Source);
        check(Rejects<InvalidDataException>(()=>ServicePayload.Stage(sameLength.Source,sameLengthPayload,sameLength.ServiceRoot,Owner,_=>{}))&&Entries(sameLength.ServiceRoot).Length==0,
            "same-length substitution of the service executable is rejected by SHA-256");

        // An undeclared file next to the service (e.g. a planted DLL) stops preparation.
        var planted=Create(parent,"planted");
        File.WriteAllText(Path.Combine(planted.Source,"version.dll"),"planted");
        var plantedPayload=ServicePayload.ReadDeclared(planted.Source);
        check(Rejects<InvalidDataException>(()=>ServicePayload.RequireExactSource(planted.Source,plantedPayload)),"undeclared file in the source folder is rejected");
        ServicePayload.RequireExactSource(valid.Source,payload);
        check(true,"exact declared source folder is accepted");

        var missing=Create(parent,"missing");
        File.Delete(Path.Combine(missing.Source,"Scout.Core.dll"));
        check(Rejects<InvalidDataException>(()=>ServicePayload.RequireExactSource(missing.Source,ServicePayload.ReadDeclared(missing.Source))),"missing declared file is rejected");

        // Marker contract.
        var uncommitted=Create(parent,"uncommitted",marker=>marker["State"]="staging");
        check(Rejects<InvalidDataException>(()=>ServicePayload.ReadDeclared(uncommitted.Source)),"marker of an unfinished installation is not a valid source");
        var noMarker=Create(parent,"no-marker");
        File.Delete(noMarker.Marker);
        check(Rejects<InvalidDataException>(()=>ServicePayload.ReadDeclared(noMarker.Source)),"missing installation marker is rejected");
        var traversal=Create(parent,"traversal",marker=>AddEntry(marker,"ntfs-service/../Scout.exe"));
        check(Rejects<InvalidDataException>(()=>ServicePayload.ReadDeclared(traversal.Source)),"declared path escaping the service folder is rejected");
        var reserved=Create(parent,"reserved",marker=>AddEntry(marker,"ntfs-service/owner.sid"));
        check(Rejects<InvalidDataException>(()=>ServicePayload.ReadDeclared(reserved.Source)),"payload cannot pre-seed the installer-owned owner.sid");
        var noService=Create(parent,"no-service",marker=>
        {
            var files=marker["Manifest"]!["Files"]!.AsArray();
            files.Remove(files.First(f=>f!["Path"]!.GetValue<string>().EndsWith("Scout.Ntfs.Service.exe",StringComparison.Ordinal)));
        });
        check(Rejects<InvalidDataException>(()=>ServicePayload.ReadDeclared(noService.Source)),"marker without the service executable is rejected");
        foreach(string invalid in new[]{"a//b.dll","./a.dll","C:/a.dll",@"a\b.dll","a/b.dll."})
            check(Rejects<InvalidDataException>(()=>ServicePayload.ValidateRelative(invalid)),"relative path rejected: "+invalid);

        // A failure in the middle of the copy leaves no mixed or partial version folder.
        var interrupted=Create(parent,"interrupted");
        var interruptedPayload=ServicePayload.ReadDeclared(interrupted.Source);
        string previous=Path.Combine(interrupted.ServiceRoot,"payload-previous");
        Directory.CreateDirectory(previous);
        File.WriteAllText(Path.Combine(previous,"Scout.Ntfs.Service.exe"),"previous version");
        int copied=0;
        bool interruptedRejected=Rejects<IOException>(()=>ServicePayload.Stage(interrupted.Source,interruptedPayload,interrupted.ServiceRoot,Owner,_=>{},(from,to)=>
        {
            if(++copied==3)
                throw new IOException("simulated disk failure");
            File.Copy(from,to);
        }));
        check(interruptedRejected&&Entries(interrupted.ServiceRoot).SequenceEqual(["payload-previous"])
            &&File.ReadAllText(Path.Combine(previous,"Scout.Ntfs.Service.exe"))=="previous version",
            "interrupted copy publishes nothing, removes its own staging and keeps the previous version intact");

        // A source swapped during the copy is caught by verifying the protected copy.
        var swapped=Create(parent,"swapped");
        var swappedPayload=ServicePayload.ReadDeclared(swapped.Source);
        bool swapRejected=Rejects<InvalidDataException>(()=>ServicePayload.Stage(swapped.Source,swappedPayload,swapped.ServiceRoot,Owner,_=>{},(from,to)=>
        {
            File.Copy(from,to);
            if(to.EndsWith("Scout.Core.dll",StringComparison.Ordinal))
                File.AppendAllText(to,"bytes injected between copy and verification");
        }));
        check(swapRejected&&Entries(swapped.ServiceRoot).Length==0,"bytes changed during the copy are rejected before publication");

        // The protect hook runs on the staging folder before any file is copied.
        var ordered=Create(parent,"ordered");
        var orderedPayload=ServicePayload.ReadDeclared(ordered.Source);
        var events=new List<string>();
        ServicePayload.Stage(ordered.Source,orderedPayload,ordered.ServiceRoot,Owner,staging=>events.Add("protect:"+Path.GetFileName(staging)),(from,to)=>{events.Add("copy");File.Copy(from,to);});
        check(events.Count==ServiceFiles.Length+1&&events[0].StartsWith("protect:.staging-",StringComparison.Ordinal),"staging folder is protected before the first copy");

        // A damaged existing version folder is set aside, never deleted, and replaced.
        File.AppendAllText(Path.Combine(published,"Scout.Core.dll"),"damage");
        string republished=ServicePayload.Stage(valid.Source,payload,valid.ServiceRoot,Owner,_=>{});
        var names=Entries(valid.ServiceRoot);
        check(republished==published&&names.Length==2&&names.Any(n=>n.StartsWith(ServicePayload.Identity(payload)+".invalid-",StringComparison.Ordinal)),
            "damaged version folder is preserved aside and a verified copy takes its place");
        ServicePayload.VerifyPublished(republished,payload,Owner);
        check(true,"replacement version verifies against the declared hashes");

        // Identity is order-independent and content-sensitive.
        var reversed=payload with{Files=payload.Files.Reverse().ToArray()};
        check(ServicePayload.Identity(reversed)==ServicePayload.Identity(payload),"payload identity uses the canonical file order");
        var changed=payload with{Files=payload.Files.Select((f,i)=>i==0?f with{Sha256=new string('0',64)}:f).ToArray()};
        check(ServicePayload.Identity(changed)!=ServicePayload.Identity(payload),"payload identity changes with any declared hash");
    }

    static void AddEntry(JsonObject marker,string path)
    {
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("x")));
        marker["Manifest"]!["Files"]!.AsArray().Add(new JsonObject{["Path"]=path,["Length"]=1,["Sha256"]=hash});
    }
}
