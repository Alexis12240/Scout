using Scout.Core;
using Microsoft.Data.Sqlite;
using System.Reflection;
static class PersistenceChecks
{
    public static async Task Run(string directory,Action<bool,string> check)
    {
        var health=new CoordinatorHealthSupervisor();string database=Path.Combine(directory,"catalog.sqlite");
        var store=new IndexStore(database,false,health);string root=Path.Combine(directory,"library");Directory.CreateDirectory(root);
        string file=Path.Combine(root,"proof.txt");File.WriteAllText(file,"transactional publication evidence");store.ConfigureAccess([root]);
        await store.UpdatePathsAsync([file],[root]);var revision=store.CaptureExtractionRevision(file,0,false)!;
        ComponentHealthSnapshot Read()=>health.Snapshot.Components.Single(c=>c.Component==ScoutComponent.PersistenceBody);
        void Sql(string sql){using var db=new SqliteConnection("Data Source="+database);db.Open();using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
        Sql("CREATE TRIGGER fixture_publish_failure BEFORE UPDATE OF body ON files WHEN NEW.body<>'' BEGIN SELECT RAISE(ABORT,'private persistence failure'); END;");
        await using(var extraction=new ExtractionCoordinator(store))
        {
            bool failed=false;try{await extraction.ExtractAsync(revision);}catch(SqliteException){failed=true;}
            check(failed&&Read() is {State:ComponentHealthState.Degraded,Failed:1,CurrentFailureClass:nameof(SqliteException)},"real SQLite commit failure is recorded through the production extraction/persistence route");
        }
        check(Read().State==ComponentHealthState.Degraded&&Read().Active==0&&store.SearchContent("transactional").Count==0,"disposing a short-lived persistence owner preserves its unresolved fault and the failed commit publishes no FTS body");
        Sql("DROP TRIGGER fixture_publish_failure;");File.WriteAllText(file,"replacement revision recovered evidence with changed bytes");await store.UpdatePathsAsync([file],[root]);
        // Exercise the actual persistence CAS boundary with a stale extraction. No
        // test hook changes its access or revision guards.
        using(var source=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            var type=typeof(PersistenceCoordinator).Assembly.GetType("Scout.Core.PreparedExtraction")!;
            using var prepared=(IDisposable)type.GetMethod("Create",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[revision,ContentReader.Capture().Read(file),source,null,"local-user"])!;
            await using var persistence=new PersistenceCoordinator(store);
            var task=(Task<ExtractionCommitResult>)typeof(PersistenceCoordinator).GetMethod("CommitAsync",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(persistence,[prepared,CancellationToken.None])!;
            var deferred=await task;
            check(deferred.State==ExtractionCommitState.RevisionChanged&&Read() is {State:ComponentHealthState.Degraded,Deferred:1},"actual revision CAS rejection defers publication without clearing a prior persistence failure");
        }
        var current=store.CaptureExtractionRevision(file,0,false)!;
        await using(var extraction=new ExtractionCoordinator(store))
        {
            var published=await extraction.ExtractAsync(current);
            check(published.State==ExtractionCommitState.Published&&store.SearchContent("recovered").Count==1&&Read() is {State:ComponentHealthState.Healthy,Failed:1,Recovered:1},"new owner and valid transactional publication recover persistence without losing its earlier failure history");
        }
        check(health.Snapshot.Active==0,"real persistence cleanup leaves no health operation active");
    }
}
