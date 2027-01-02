using Scout.Core;
using Microsoft.Data.Sqlite;

var folder=Path.Combine(Path.GetTempPath(),"Scout-changes-check-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
var database=Path.Combine(folder,"changes.sqlite");int passed=0;
void Check(bool value,string name){if(!value)throw new Exception(name);Console.WriteLine("PASS "+name);passed++;}
try
{
    ChangeSnapshot before;
    await using(var journal=new ChangeJournal(database))
    {
        journal.TryRecord("online","file.txt");journal.TryRecord("ONLINE","FILE.TXT");
        journal.TryRecord("offline","held.txt");journal.TryGap("online","watcher-overflow");
        before=await journal.SnapshotAsync();
        Check(before.Events.Count==2,"case-insensitive duplicate path coalescing");
        Check(before.Events.Single(e=>e.Root.Equals("online",StringComparison.OrdinalIgnoreCase)).Generation==2,"duplicate advances generation");
        Check(before.Gaps.Single().Reason=="watcher-overflow","overflow reason durable");
    }
    await using(var journal=new ChangeJournal(database))
    {
        var recovered=await journal.SnapshotAsync();Check(recovered.Events.Count==2&&recovered.Gaps.Count==1,"restart preserves unconfirmed work");
        journal.TryRecord("online","file.txt");journal.TryGap("online","new-gap-during-scan");await journal.FlushAsync();
        await journal.ConfirmAsync(before,["online"]);
        recovered=await journal.SnapshotAsync();
        Check(recovered.Events.Any(e=>e.Root=="online"),"generation fence retains newer event on same path");
        Check(recovered.Gaps.Single().Reason=="new-gap-during-scan","generation fence retains newer gap");
        Check(recovered.Events.Any(e=>e.Root=="offline"),"offline root excluded from confirmation");
        await journal.ConfirmAsync(recovered,[]);
        Check((await journal.SnapshotAsync()).Events.Count==2,"incomplete sweep leaves all work pending");
        await journal.ConfirmAsync(recovered,["online"]);await journal.ConfirmAsync(recovered,["online"]);
        recovered=await journal.SnapshotAsync();Check(recovered.Events.Count==1&&recovered.Gaps.Count==0,"idempotent complete-root acknowledgement");
        using var db=new SqliteConnection($"Data Source={database}");db.Open();using var c=db.CreateCommand();c.CommandText="SELECT confirmed FROM change_cursor WHERE root='online'";
        Check((long)c.ExecuteScalar()!>0,"confirmed cursor stored durably");
        c.CommandText="CREATE TRIGGER reject_cursor BEFORE INSERT ON change_cursor WHEN NEW.root='offline' BEGIN SELECT RAISE(ABORT,'fixture failure'); END";c.ExecuteNonQuery();
        bool failed=false;try{await journal.ConfirmAsync(recovered,["offline"]);}catch(SqliteException){failed=true;}
        Check(failed&&(await journal.SnapshotAsync()).Events.Count==1,"cursor commit failure rolls back event removal");
    }
    await using(var bounded=new ChangeJournal(Path.Combine(folder,"bounded.sqlite"),1))
    {
        int rejected=0;for(int i=0;i<20000;i++)if(!bounded.TryRecord("root","item"+i))rejected++;
        var overflow=await bounded.SnapshotAsync();
        Check(rejected>0&&overflow.Gaps.Any(g=>g.Reason=="bounded-queue-overflow"),"bounded writer records overflow gap without blocking producer");
    }
    await using(var burst=new ChangeJournal(Path.Combine(folder,"burst.sqlite"),512))
    {
        int accepted=0;for(int i=0;i<150;i++)if(burst.TryRecord("burst",$"new-{i:D3}.txt"))accepted++;
        Check(accepted==150,"batch producer stays within configured capacity");
        var state=await burst.SnapshotAsync();
        Check(state.Events.Count==150,"flush persists every distinct path in the burst");
        Check(state.Events.Select(e=>e.Generation).Distinct().Count()==150,"batched events retain distinct monotonic generations");
    }
    var fixtureRoot=Path.Combine(folder,"watched");Directory.CreateDirectory(fixtureRoot);
    var fixtureFile=Path.Combine(fixtureRoot,"fixture.txt");File.WriteAllText(fixtureFile,"metadata fixture");
    var index=new IndexStore(Path.Combine(folder,"fixture-index.sqlite"));
    await using(var fixtureJournal=new ChangeJournal(Path.Combine(folder,"fixture-changes.sqlite")))
    {
        fixtureJournal.TryRecord(fixtureRoot,fixtureFile);var pending=await fixtureJournal.SnapshotAsync();
        await index.UpdatePathsAsync([fixtureFile],[fixtureRoot]);
        Check(index.Count()==1&&(await fixtureJournal.SnapshotAsync()).Events.Count==1,"real incremental metadata commit retains unverified journal work");
        // A cancelled metadata transaction cannot authorize advancing the durable cursor.
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();bool cancelledUpdate=false;
        try{await index.UpdatePathsAsync([fixtureFile],[fixtureRoot],cancelled.Token);}catch(OperationCanceledException){cancelledUpdate=true;}
        Check(cancelledUpdate&&(await fixtureJournal.SnapshotAsync()).Events.Count==1,"cancelled metadata work retains replay");
        Directory.Move(fixtureRoot,fixtureRoot+"-offline");
        await index.UpdatePathsAsync([fixtureFile],[fixtureRoot]);await index.IndexMetadataAsync([fixtureRoot],null,CancellationToken.None);
        Check(index.Count()==1,"offline incremental and full scan preserve original metadata");
        using var db=new SqliteConnection($"Data Source={Path.Combine(folder,"fixture-index.sqlite")}");db.Open();using var c=db.CreateCommand();c.CommandText="SELECT state FROM catalog_scan WHERE root=$r";c.Parameters.AddWithValue("$r",fixtureRoot);
        Check((string)c.ExecuteScalar()! == "offline","real scan records offline availability");
        await fixtureJournal.ConfirmAsync(pending,[]);Check((await fixtureJournal.SnapshotAsync()).Events.Count==1,"offline fixture journal stays pending");
        Directory.Move(fixtureRoot+"-offline",fixtureRoot);
        await index.IndexMetadataAsync([fixtureRoot],null,CancellationToken.None);
        Check((string)c.ExecuteScalar()! == "complete","returned root completes reconciliation");
        await fixtureJournal.ConfirmAsync(pending,[fixtureRoot]);Check((await fixtureJournal.SnapshotAsync()).Events.Count==0,"complete returned root permits cursor confirmation");
    }
    await UsnPumpAndJournalChecks.RunAsync(folder, Check);
    UnprivilegedJournalChecks.Run(folder, Check);
    await UnprivilegedJournalChecks.ClosedFolders(folder, Check);
    {
        var policy = new JournalApplyFailurePolicy();
        bool cancelled = policy.RecordFailure(new OperationCanceledException());
        bool first = policy.RecordFailure(new IOException("busy")), second = policy.RecordFailure(new IOException("busy"));
        policy.RecordSuccess();
        bool afterSuccess = policy.RecordFailure(new IOException("busy"));
        bool third = policy.RecordFailure(new IOException("busy")) | policy.RecordFailure(new IOException("busy"));
        Check(!cancelled && !first && !second && !afterSuccess && third,
            "a cancelled or transient journal apply is retried; only repeated failures force a whole-catalog reconciliation");
    }
    Console.WriteLine($"{passed} checks passed");
}
finally{SqliteConnection.ClearAllPools();Directory.Delete(folder,true);}
