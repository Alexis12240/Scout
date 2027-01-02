using Scout.Core;
string label=args[0];int minutes=int.Parse(args[1]);
string place=Path.Combine(@"C:\ScoutSurvey",label),root=Path.Combine(place,"Documents");Directory.CreateDirectory(root);
using var raw=UnprivilegedNtfsJournal.TryOpen(root,null,out var why)??throw new Exception(why);
var state=raw.Query();long at=state.Next;
await using var changes=new ChangeJournal(Path.Combine(place,"changes.sqlite"));
await changes.CommitNtfsAsync(null,new(raw.Key,state.Id.ToString("X16"),state.Next),[],[root]);
await changes.ConfirmAsync(await changes.SnapshotAsync(),[root]);
using var pump=new NtfsChangePump(_=>(UnprivilegedNtfsJournal.TryOpen(root,null,out var r),r));
int gaps=0,polls=0;var tally=new SortedDictionary<string,int>();var goneFolders=new HashSet<ulong>();
var until=DateTime.UtcNow.AddMinutes(minutes);
while(DateTime.UtcNow<until)
{
    await Task.Delay(5100);polls++;
    await pump.PollAsync([root],changes);
    var snapshot=await changes.SnapshotAsync();
    if(snapshot.Gaps.Count>0){gaps++;Console.WriteLine($"{label} GAP {snapshot.Gaps[0].Reason} at poll {polls}");await changes.ConfirmAsync(snapshot,[root]);}
    // The same records, sorted by why nothing places them.
    for(int pages=0;pages<200;pages++)
    {
        var page=raw.Read(at,state.Id);if((long)page.Next==at)break;at=(long)page.Next;
        foreach(var record in page.Records)
        {
            tally["records"]=tally.GetValueOrDefault("records")+1;
            bool folder=(record.Attributes&FileAttributes.Directory)!=0;
            if(raw.Resolve(record.File) is null&&raw.Resolve(record.Parent) is null)
            {
                string kind=raw.Inaccessible(record.Parent)?"closed-parent":goneFolders.Contains(record.Parent)?"parent-gone-before":"parent-gone";
                tally[kind]=tally.GetValueOrDefault(kind)+1;
            }
            if(folder&&(record.Reason&0x200)!=0)goneFolders.Add(record.File);
        }
    }
}
Console.WriteLine($"{label} RESULT polls={polls} sweeps-asked={gaps} samples-gap={pump.UnresolvedSamples.Count(s=>s.Gap)} {string.Join(' ',tally.Select(t=>t.Key+"="+t.Value))}");
Console.WriteLine($"{label} {pump.Report}");
