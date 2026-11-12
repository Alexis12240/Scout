using Microsoft.Data.Sqlite;
using Scout.Core;

static class CrossDomainContentionChecks
{
    public static async Task Run(Action<bool,string> check)
    {
        string folder=Path.GetFullPath(Path.Combine(".evaluation","dispatch-contention-"+Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(folder);
        var graph=new DurableWorkGraph(Path.Combine(folder,"graph.sqlite"));
        WorkBudget Budget()=>new(1,long.MaxValue,long.MaxValue,long.MaxValue,long.MaxValue);
        WorkDispatch Work(string source,WorkDispatchRoute route)=>new(new(source,source,"fixture","fixture",10,0,new()),route);
        using var db=new SqliteConnection("Data Source="+graph.DatabasePath);db.Open();
        using(var command=db.CreateCommand()){command.CommandText="INSERT INTO work_dispatch_lane VALUES(1,3,1)";command.ExecuteNonQuery();}
        await using(var dispatcher=new CrossDomainDispatcher(graph,Budget))
        {
            var held=await dispatcher.EnterAsync(Work("held",WorkDispatchRoute.Catalog));
            using var tx=db.BeginTransaction();
            using(var command=db.CreateCommand()){command.Transaction=tx;command.CommandText="INSERT INTO work_scheduler_meta VALUES('fixture-lock',1)";command.ExecuteNonQuery();}
            var same=dispatcher.EnterAsync(Work("same",WorkDispatchRoute.Catalog));
            var other=dispatcher.EnterAsync(Work("other",WorkDispatchRoute.Extraction));
            using var cancellation=new CancellationTokenSource();
            var cancelled=dispatcher.EnterAsync(Work("cancelled",WorkDispatchRoute.Catalog),cancellation.Token);
            try
            {
                await Task.Run(held.Dispose).WaitAsync(TimeSpan.FromSeconds(1));
                await Task.Delay(150); // Give the serial fairness writer time to hit the external lock.
                var snapshot=await Task.Run(()=>dispatcher.Snapshot).WaitAsync(TimeSpan.FromSeconds(1));
                check(snapshot.Active==0&&snapshot.Waiting==3,"UI snapshot and turn release stay responsive while external SQLite writer holds fairness lock");
                await Task.Run(cancellation.Cancel).WaitAsync(TimeSpan.FromSeconds(1));
                try{await cancelled.WaitAsync(TimeSpan.FromSeconds(1));throw new Exception("cancelled turn was granted");}catch(OperationCanceledException){}
                check(!same.IsCompleted&&!other.IsCompleted&&dispatcher.Snapshot.Waiting==2,"cancellation stays responsive and no turn overtakes pending durable fairness write");
            }
            finally{tx.Commit();}
            var first=await Task.WhenAny(same,other).WaitAsync(TimeSpan.FromSeconds(5));
            check(first==other&&!same.IsCompleted,"persisted second catalog release gives the next comparable turn to another route");
            using(var command=db.CreateCommand()){command.CommandText="SELECT route||':'||burst FROM work_dispatch_lane WHERE id=1";check((string?)command.ExecuteScalar()=="3:2","next grant observes committed burst history before releasing the selected turn");}
            (await other).Dispose();(await same.WaitAsync(TimeSpan.FromSeconds(5))).Dispose();
        }
        var closing=new CrossDomainDispatcher(graph,Budget);
        var last=await closing.EnterAsync(Work("last",WorkDispatchRoute.Catalog));
        using(var tx=db.BeginTransaction())
        {
            using(var command=db.CreateCommand()){command.Transaction=tx;command.CommandText="UPDATE work_scheduler_meta SET value=2 WHERE key='fixture-lock'";command.ExecuteNonQuery();}
            await Task.Run(last.Dispose).WaitAsync(TimeSpan.FromSeconds(1));
            var start=Task.Factory.StartNew(()=>closing.DisposeAsync().AsTask(),CancellationToken.None,TaskCreationOptions.DenyChildAttach,TaskScheduler.Default);
            var drain=await start.WaitAsync(TimeSpan.FromSeconds(1));
            // DisposeAsync must return a pending drain rather than synchronously
            // waiting for SQLite; the drain itself retains the physical writer.
            check(!drain.IsCompleted&&closing.Snapshot.Active==0,"asynchronous close reports pending physical fairness drain without blocking caller");
            tx.Commit();await drain.WaitAsync(TimeSpan.FromSeconds(5));
            check(true,"physical fairness drain finishes after external writer releases database");
        }
    }
}
