using Scout;
using Scout.Core;

static class BestMatchRowChecks
{
    sealed record Row(Hit Hit,string Group,CommandSpec? Command=null);

    static LauncherBestMatchRow<Row> Create()=>new(new(r=>r.Hit,r=>r.Group,r=>r.Command,(r,group)=>r with{Group=group}));

    internal static void Run(Action<bool,string> check)
    {
        var app=new Row(new("Visual Studio Code","C:/Apps/Code.lnk","","",HitKinds.App),ResultGroups.Applications);
        var weakApp=new Row(new("Calendario","C:/Apps/Calendar.lnk","","",HitKinds.App),ResultGroups.Applications);
        var doc=new Row(new("presupuesto.xlsx","C:/Docs/presupuesto.xlsx","Docs","",HitKinds.File),ResultGroups.Documents);
        var favorite=new Row(new("Informe trimestral","C:/Docs/informe.docx","","Favorito · it",HitKinds.File),ResultGroups.Pinned);
        var command=CommandCatalog.All.First();
        var commandRow=new Row(new(command.Title,"cmd:"+command.Id,command.Category,command.Detail,HitKinds.Command),ResultGroups.Commands,command);

        var rows=Create().Apply([weakApp,app,doc],SearchModes.All,"visual studio code");
        check(rows.Count==4&&rows[^1].Group==ResultGroups.BestMatch&&rows[^1].Hit==app.Hit,"best match: an exact application title is repeated in the best-match group");

        var docRows=Create().Apply([weakApp,doc],SearchModes.All,"presupuesto");
        check(docRows[^1] is {Group:ResultGroups.BestMatch} top&&top.Hit.Path==doc.Hit.Path,"best match: a document wins when no application or command is strong");

        var aliasRows=Create().Apply([app,favorite,doc],SearchModes.All,"it");
        check(aliasRows[^1].Group==ResultGroups.BestMatch&&aliasRows[^1].Hit==favorite.Hit,"best match: a favorite alias read from its row wins");

        var commandRows=Create().Apply([weakApp,commandRow],SearchModes.All,command.Title);
        check(commandRows[^1].Group==ResultGroups.BestMatch&&ReferenceEquals(commandRows[^1].Command,command),"best match: a command keeps its command so Enter runs it");

        check(Create().Apply([app],SearchModes.Apps,"visual studio code").Count==1,"best match: only the All mode adds a best-match row");
        check(Create().Apply([app],SearchModes.All,"  ").Count==1,"best match: an empty query adds nothing");
        check(Create().Apply([weakApp],SearchModes.All,"zzqx").Count==1,"best match: no row is added when nothing is strong enough");

        var stable=Create();
        var first=stable.Apply([app,doc],SearchModes.All,"visual studio code")[^1];
        var second=stable.Apply([app,doc,weakApp],SearchModes.All,"visual studio code")[^1];
        check(ReferenceEquals(first,second),"best match: the same winner reuses its row across publication stages");
        var again=stable.Apply([app,doc,second],SearchModes.All,"visual studio code");
        check(again.Count(r=>r.Group==ResultGroups.BestMatch)==1,"best match: a previous best-match row is not counted as a candidate");

        var publisher=new ResultPublisher<Row>(new(r=>r.Hit.Path,r=>r.Group,r=>r.Hit.Kind,(a,b)=>a==b),q=>new Row(new("web",Queries.Google(q),"","",HitKinds.Web),ResultGroups.Web));
        var order=Comparer<string>.Create((a,b)=>Rank(a).CompareTo(Rank(b)));
        var plan=publisher.Plan(rows,new(SearchModes.All,0,"visual studio code"),order,null);
        check(plan.Items[0].Group==ResultGroups.BestMatch&&plan.Items.Count(r=>r.Hit.Path==app.Hit.Path)==1,"best match: after publication the winner is first and appears once");
    }

    static int Rank(string group)=>group switch{ResultGroups.BestMatch=>-2,ResultGroups.Applications=>3,ResultGroups.Documents=>10,ResultGroups.Web=>90,_=>5};
}
