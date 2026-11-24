using Scout.Core;
using Microsoft.Data.Sqlite;
using System.Diagnostics;
var fixture=CheckScratch.New("ScoutSecurity-");
var root=Path.Combine(fixture,"library");Directory.CreateDirectory(root);
var sibling=Path.Combine(fixture,"library-secret");Directory.CreateDirectory(sibling);
var path=Path.Combine(root,"allowed.txt");var outside=Path.Combine(sibling,"outside.txt");File.WriteAllText(path,"galaxia original");File.WriteAllText(outside,"confidential");int checks=0;
void Check(bool value,string label){if(!value)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
var policy=new ContentAccessPolicy([root]);Check(policy.Check(path).Allowed,"ordinary local readable path");
Check(!policy.Check(outside).Allowed,"root prefix sibling rejected");
Check(!policy.Check(Path.Combine(root,"..","library-secret","outside.txt")).Allowed,"dotdot escape rejected");
var excluded=Path.Combine(root,"private");Directory.CreateDirectory(excluded);var privateFile=Path.Combine(excluded,"secret.txt");File.WriteAllText(privateFile,"galaxia secret");
Check(new ContentAccessPolicy([root],[excluded]).Check(privateFile).Reason=="excluded","explicit exclusion checked before access");
// The check proves read permission from the file's security descriptor and never asks for
// data access: that open is what antivirus scans (~6 ms per file cold) and what another
// program's exclusive lock blocks. A locked file is readable by permission; reading its
// content still fails at the read, where it is handled.
using(var locked=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))Check(policy.Check(path).Allowed,"access check requests no data access: an exclusively locked readable file is still permitted");
if(OperatingSystem.IsWindows())
{
    string user=System.Security.Principal.WindowsIdentity.GetCurrent().Name;
    void Icacls(string target,params string[] arguments)
    {
        var acl=new ProcessStartInfo("icacls.exe"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        acl.ArgumentList.Add(target);foreach(var argument in arguments)acl.ArgumentList.Add(argument);
        using var run=Process.Start(acl)!;run.WaitForExit();if(run.ExitCode!=0)throw new Exception("icacls "+string.Join(' ',arguments));
    }
    var noData=Path.Combine(root,"no-read-data.txt");File.WriteAllText(noData,"secret");
    Icacls(noData,"/deny",user+":(RD)");
    try{Check(policy.Check(noData).Reason=="denied_or_unavailable","a deny on read-data alone is enforced from the descriptor");}
    finally{Icacls(noData,"/remove:d",user);}
    var unreadable=Path.Combine(root,"unreadable-descriptor.txt");File.WriteAllText(unreadable,"secret");
    Icacls(unreadable,"/deny",user+":(R)");
    try{Check(!policy.Check(unreadable).Allowed,"a descriptor that cannot be read is denied, never treated as an empty (allow-all) list");}
    finally{Icacls(unreadable,"/remove:d",user);}
    File.Delete(noData);File.Delete(unreadable);
    var link=Path.Combine(root,"linked");
    var start=new ProcessStartInfo("cmd.exe"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
    start.ArgumentList.Add("/c");start.ArgumentList.Add("mklink");start.ArgumentList.Add("/J");start.ArgumentList.Add(link);start.ArgumentList.Add(sibling);
    using var process=Process.Start(start)!;process.WaitForExit();Check(process.ExitCode==0,"junction fixture created");
    Check(policy.Check(Path.Combine(link,"outside.txt")).Reason=="reparse_point","ancestor junction rejected");
    Check(new ContentAccessPolicy([link]).Check(Path.Combine(link,"outside.txt")).Reason=="reparse_point","selected root junction rejected");
}
for(int i=0;i<105;i++)File.WriteAllText(Path.Combine(excluded,$"galaxia{i}.txt"),"galaxia galaxia galaxia");
var database=Path.Combine(fixture,"index.sqlite");var store=new IndexStore(database);await store.IndexMetadataAsync([root],null,CancellationToken.None);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256,CancellationToken.None)>0){}
var old=store.Documents().Single(x=>x.Path==path);Check(store.IsCurrent(old),"initial revision current");
var initialHash=await store.VerifyContentAsync(path,"fixture",1024);Check(initialHash.State=="verified","initial hash associated after authorization");
var stamp=File.GetLastWriteTimeUtc(path);File.WriteAllText(path,"galaxia cambiada");File.SetLastWriteTimeUtc(path,stamp);
Check(new FileInfo(path).Length==old.Bytes,"same-size deceptive edit fixture");
var revisedHash=await store.VerifyContentAsync(path,"fixture",1024);Check(revisedHash.State=="verified"&&revisedHash.ContentId!=initialHash.ContentId,"strong audit commits changed-content revision");
Check(!store.IsCurrent(old)&&store.DocumentBodySnapshot(old) is null,"old semantic revision invalid immediately");
Check(store.DocumentBody(path)=="","stale searchable body removed");await store.IndexMetadataAsync([root],null,CancellationToken.None);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256,CancellationToken.None)>0){}
var updated=store.Documents().Single(x=>x.Path==path);Check(updated.RevisionEpoch==old.RevisionEpoch+1,"content epoch persists independent of extractor version");
Check(!store.IsCurrent(old)&&store.IsCurrent(updated),"old semantic signature rejected after reextraction");
using(var db=new SqliteConnection("Data Source="+database)){db.Open();using var c=db.CreateCommand();c.CommandText="SELECT count(*) FROM catalog_body_history WHERE body='galaxia original'";Check(Convert.ToInt32(c.ExecuteScalar())==1,"old extraction preserved as historical");}
store.ConfigureAccess([root],[excluded]);Check(!store.CanAccessPath(privateFile),"dynamic exclusion blocks semantic eligibility");
Check(store.SearchContent("galaxia").Count==1,"eligibility filtered before SQL top-k despite over 100 excluded matches");
Check(store.DocumentBody(privateFile)==""&&store.SearchContent("secret").Count==0,"excluded cached body and FTS not served");
Check((await store.VerifyContentAsync(privateFile,"fixture",1024)).State=="access_denied","hash API cannot bypass exclusion");
var purged=await store.RemoveExcludedDerivativesAsync();Check(purged.Contains(privateFile),"logical exclusion removes cached legacy derivatives");
var count=store.Count();var parked=Path.Combine(fixture,"parked");Directory.Move(root,parked);
Check(!store.CanAccessPath(path)&&store.SearchContent("galaxia").Count==0,"offline cached snippets hidden");
Check((await store.RemoveExcludedDerivativesAsync()).Count==0&&store.Count()==count,"offline never treated as GC authorization");
Directory.Move(parked,root);Check(store.CanAccessPath(path),"online path revalidated");
Console.WriteLine($"{checks} checks passed. Fixture: {fixture}");
