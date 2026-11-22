using Microsoft.Data.Sqlite;
using Scout.Core;
static class MediaRelocationChecks
{
    sealed class Clock:TimeProvider
    {public DateTimeOffset Now=DateTimeOffset.FromUnixTimeSeconds(100000);public override DateTimeOffset GetUtcNow()=>Now;}
    static void Sql(string file,string sql,params (string,object)[] args)
    {using var db=new SqliteConnection("Data Source="+file);db.Open();using var c=db.CreateCommand();c.CommandText=sql;foreach(var (key,value) in args)c.Parameters.AddWithValue(key,value);c.ExecuteNonQuery();}
    public static async Task Run(string parent,Action<bool,string> check)
    {
        string root=Path.Combine(parent,"media-route"),catalog=Path.Combine(parent,"media-route.sqlite"),side=Path.Combine(parent,"media-route-side.sqlite");Directory.CreateDirectory(root);
        for(int i=0;i<132;i++)File.WriteAllText(Path.Combine(root,$"new-{i:D3}.png"),"synthetic metadata fixture");
        var index=new IndexStore(catalog);index.ConfigureAccess([root]);await index.IndexMetadataAsync([root],null,default);while(await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
        // Synthetic native identities exercise SQL selection only. They do not
        // authorize a Windows source proof, publication or native acceptance.
        foreach(var d in index.MediaDocuments())
            Sql(catalog,"UPDATE catalog_instance SET provider='win32_file_id' WHERE id=(SELECT file_id FROM catalog_location WHERE path=$p);INSERT INTO catalog_location SELECT $old,root,file_id,revision_id,'missing',observed_at FROM catalog_location WHERE path=$p",("$p",d.Path),("$old",Path.Combine(root,"old-"+d.Title)));
        var first=index.MediaRelocationPage("",128);var second=index.MediaRelocationPage(first[^1].Path,128);
        check(first.Count==128&&second.Count==4&&first.Concat(second).Select(d=>d.Path).Distinct().Count()==132,"media repair pages retain every eligible native move without a catalogue dictionary");
        string ambiguous=first[0].Path;
        Sql(catalog,"INSERT INTO catalog_location SELECT $alias,root,file_id,revision_id,'available',observed_at FROM catalog_location WHERE path=$p",("$p",ambiguous),("$alias",Path.Combine(root,"z-alias.png")));
        check(index.MediaRelocationPage("",128).All(d=>d.Path!=ambiguous),"available hard link outside the requested page blocks ambiguous media relocation");
        string competing=first[1].Path;
        Sql(catalog,"INSERT INTO catalog_location SELECT $alias,root,file_id,revision_id,'missing',observed_at FROM catalog_location WHERE path=$p",("$p",competing),("$alias",Path.Combine(root,"z-history.png")));
        check(index.MediaRelocationPage("",128).All(d=>d.Path!=competing),"competing missing histories preserve the existing conservative identity barrier");
        index.ConfigureAccess([root],[first[2].Path]);
        check(index.MediaRelocationPage("",128).All(d=>d.Path!=first[2].Path),"media route selection honors exclusions before opening originals");
        index.ConfigureAccess([root],[]);bool invalid=false;try{index.MediaRelocationPage("",129);}catch(ArgumentOutOfRangeException){invalid=true;}
        check(invalid,"media repair cannot request an unbounded metadata page");
        var clock=new Clock();var repair=new MediaRelocationMaintenance(index,side,clock);
        await repair.ContinueAsync();
        check(repair.Snapshot is {Examined:1,Relocated:0,HashBytes:0},"one maintenance quantum examines one source and never hashes files without historical derived proof");
        Sql(catalog,"UPDATE files SET content_epoch=content_epoch+1 WHERE path=$p",("$p",first[^1].Path));
        await repair.ContinueAsync();check(repair.Snapshot.Examined==2,"unrelated catalogue writes cannot restart an active media traversal at its first source");
        using(var stop=new CancellationTokenSource())
        {stop.Cancel();bool cancelled=false;try{await repair.ContinueAsync(stop.Token);}catch(OperationCanceledException){cancelled=true;}check(cancelled&&repair.Snapshot.Examined==2,"cancelled media admission preserves its cursor and counters");}
        for(int i=0;i<140&&repair.Snapshot.Sweeps<1;i++)await repair.ContinueAsync();
        var end=repair.Snapshot;check(end.Examined==130&&end.Sweeps==1&&end.HashBytes==0,"complete background pass skips globally ambiguous routes and reaches idle without original reads");
        await repair.ContinueAsync();check(repair.Snapshot.Examined==end.Examined+1,"catalogue changes observed during traversal schedule a fresh pass at its boundary");
        for(int i=0;i<140&&repair.Snapshot.Sweeps<2;i++)await repair.ContinueAsync();end=repair.Snapshot;
        await repair.ContinueAsync();check(repair.Snapshot==end,"unchanged completed media pass performs no candidate traversal during its quiet interval");
        Sql(catalog,"UPDATE files SET content_epoch=content_epoch+1 WHERE path=$p",("$p",first[^1].Path));
        await repair.ContinueAsync();check(repair.Snapshot.Examined==end.Examined+1,"new catalogue generation wakes media repair before its quiet interval expires");
        index.ConfigureAccess([root],[root]);await repair.ContinueAsync();
        check(repair.Snapshot.Examined==end.Examined+1,"access change discards the old cursor without repairing an excluded destination");
        await using var supervisor=new BackgroundMaintenanceSupervisor(clock);int invoked=0;
        foreach(var context in new[]{new BackgroundMaintenanceContext(true,Foreground:true),new BackgroundMaintenanceContext(true,ApplyingChanges:true),new BackgroundMaintenanceContext(true,Scanning:true),new BackgroundMaintenanceContext(true,Paused:true)})
            await supervisor.RunAsync(BackgroundMaintenanceKind.MediaRelocation,context,_=>{invoked++;return Task.FromResult(true);});
        check(invoked==0,"foreground, metadata publication, scan and pause all block media repair before source admission");
        await supervisor.RunAsync(BackgroundMaintenanceKind.MediaRelocation,new(true),_=>{invoked++;return Task.FromResult(false);});
        check(invoked==1&&supervisor.Snapshot.Domains.Any(d=>d.Kind==BackgroundMaintenanceKind.MediaRelocation&&d.Poll.Empty==1),"media repair participates in common health supervision without a model or semantic pass");
    }
}
