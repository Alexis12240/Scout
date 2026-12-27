using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>One vector per file name: it finds what the text does not say, in the three ways of searching, and it
/// fills an index that already existed without touching what was in it.</summary>
internal static class NameVectorChecks
{
    internal static async Task RunAsync(string directory,Action<bool,string> check)
    {
        check(SemanticStore.NameInput(@"C:\Papeles\Acta_de-nacimiento.v2.pdf","Registro civil")=="title: Acta de nacimiento.v2 | text: Registro civil"
            &&SemanticStore.NameInput("/casa/.env","x")=="title: .env | text: x"
            &&SemanticStore.NameInput("___.txt",new string('a',299)+"😀b")=="title: ___ | text: "+new string('a',299),
            "the model reads the file name as words, without extension, and never half a character");

        const string profile="names";const int dimension=2;string path=Path.Combine(directory,"names.sqlite");
        using var writer=new SemanticStore(path);
        IndexedDocument Doc(int n,long stamp=1)=>new($"C:/names/{n:D2}_file.txt",$"{n:D2}_file.txt",n%2==0?"even":"odd",stamp,1);
        for(int i=0;i<40;i++)writer.Put(Doc(i),profile,[$"text {i}",$"more {i}"],[[.1f+i*.001f,1],[.05f,1]],dimension);
        using var resident=new SemanticStore(path);using var quantized=new SemanticStore(path,searchCacheBytes:1);using var direct=new SemanticStore(path,searchCacheBytes:0);
        List<SemanticHit> Search(SemanticStore store,string? root=null,int limit=100)=>store.Search([1,0],profile,dimension,root,default,null,limit);
        bool Agree(string? root=null)
        {
            var expected=Search(direct,root);var a=Search(resident,root);var b=Search(quantized,root);
            static bool Same(List<SemanticHit> x,List<SemanticHit> y)=>x.Count==y.Count&&x.Zip(y).All(p=>p.First.Hit==p.Second.Hit&&Math.Abs(p.First.Score-p.Second.Score)<1e-6);
            return Same(expected,a)&&Same(expected,b);
        }
        var before=Search(resident);
        check(before[0].Hit.Path==Doc(39).Path&&Agree()&&quantized.QuantizedCacheState.HasQuantizedHeader&&writer.UnnamedCount(profile,dimension)==40,"without name vectors the order is the one of the text");

        // File 03 is the only one whose name means what is asked for.
        int calls=0,asked=0;float[] Vector(string input)=>input.StartsWith("title: 03 file |",StringComparison.Ordinal)?[1,0]:[0,1];
        Task<float[][]> Embed(string[] inputs,CancellationToken token){calls++;asked+=inputs.Length;return Task.FromResult(inputs.Select(Vector).ToArray());}
        long builds=resident.SearchCacheState.SnapshotBuilds,refreshes=resident.SearchSnapshotRefreshes;
        using(var stop=new CancellationTokenSource())
        {
            int turns=0;
            try{await SemanticNamePass.RunAsync(writer,profile,dimension,Embed,_=>{if(++turns==2)stop.Cancel();return Task.CompletedTask;},null,null,stop.Token);throw new Exception("Expected cancellation");}
            catch(OperationCanceledException){}
        }
        check(asked==SemanticNamePass.BatchSize&&writer.UnnamedCount(profile,dimension)==40-SemanticNamePass.BatchSize,"stopping halfway keeps the names already learned");
        var rest=await SemanticNamePass.RunAsync(writer,profile,dimension,Embed,_=>Task.CompletedTask,null,null,default);
        check(asked==40&&rest is {Saved:24,Remaining:0}&&writer.UnnamedCount(profile,dimension)==0,"the next pass goes on with the missing ones and asks for none twice");
        var again=await SemanticNamePass.RunAsync(writer,profile,dimension,Embed,_=>Task.CompletedTask,null,null,default);
        check(asked==40&&again==default,"a complete index does not start the model");

        var named=Search(resident);
        check(named[0].Hit.Path==Doc(3).Path&&named[0].Score>.999f&&named[0].Hit.Preview=="text 3"&&named[0].Standout>5,"a file is found by what its name means, and shows its own text");
        check(named.Skip(1).Select(h=>h.Hit).SequenceEqual(before.Where(h=>h.Hit.Path!=Doc(3).Path).Select(h=>h.Hit)),"a name that says nothing about the query changes nothing");
        check(Agree()&&Agree("odd")&&!Search(resident,"even").Any(h=>h.Hit.Path==Doc(3).Path)&&Search(quantized,limit:1).Single().Hit.Path==Doc(3).Path,"the three ways of searching agree, folder filter included");
        check(resident.SearchCacheState.SnapshotBuilds==builds&&resident.SearchSnapshotRefreshes==refreshes,"learning names does not reload the vectors of the text");

        writer.Put(Doc(3,2),profile,["rewritten"],[[0,1]],dimension);
        check(Search(resident)[0].Hit.Path==Doc(39).Path&&Agree()&&writer.Unnamed(profile,dimension,"",9).Single().Input=="title: 03 file | text: rewritten","a changed file loses its old name vector until the new one is ready");
        var stale=writer.Unnamed(profile,dimension,"",9);writer.Put(Doc(3,3),profile,["rewritten again"],[[0,1]],dimension);
        check(writer.PutNames(profile,dimension,stale,[[1,0]])==0,"a name learned from an older version is not saved");
        var limited=await SemanticNamePass.RunAsync(writer,profile,dimension,Embed,_=>Task.CompletedTask,null,TimeSpan.Zero,default);
        check(limited is {Saved:0,Remaining:1},"without time left it says what remains");
        var broken=await SemanticNamePass.RunAsync(writer,profile,dimension,(inputs,_)=>Task.FromResult(inputs.Select(_=>new[]{float.NaN,0f}).ToArray()),_=>Task.CompletedTask,null,null,default);
        check(broken.Saved==0&&writer.UnnamedCount(profile,dimension)==1,"a vector that is not a number is skipped and the pass ends");
        await SemanticNamePass.RunAsync(writer,profile,dimension,Embed,_=>Task.CompletedTask,null,null,default);
        check(Search(resident)[0].Hit.Path==Doc(3).Path&&Agree(),"the changed file is found again by its name");

        using var db=new SqliteConnection("Data Source="+path+";Foreign Keys=True");db.Open();
        long Execute(string sql){using var c=db.CreateCommand();c.CommandText=sql;return Convert.ToInt64(c.ExecuteScalar()??0L);}
        Execute("DELETE FROM semantic_documents WHERE path='"+Doc(3).Path+"'");
        check(Execute("SELECT count(*) FROM semantic_names")==39&&Agree()&&Search(resident).Count==39,"a removed file takes its name vector with it");

        // An index of the previous version has no names: it opens, answers the same and can be completed.
        Execute("DROP TABLE semantic_names;DROP TABLE semantic_names_revision");
        using var old=new SemanticStore(path,readOnly:true);var plain=Search(old);
        check(plain.Count==39&&plain[0].Hit.Path==Doc(39).Path,"an index of a previous version still answers when opened only to read");
        using var upgraded=new SemanticStore(path);
        check(upgraded.UnnamedCount(profile,dimension)==39&&Search(upgraded).SequenceEqual(plain)&&upgraded.State() is {Documents:39,Chunks:78},"opening it to write adds the table and keeps every text vector");
    }
}
