using Scout;
using Scout.Core;

static class BestMatchRowChecks
{
    sealed record Row(Hit Hit,string Group,CommandSpec? Command=null);

    sealed class StatefulRow
    {
        readonly string defaultSubtitle;
        public Hit Hit { get; }
        public string Group { get; }
        public CommandSpec? Command { get; }
        public bool IsRunning { get; set; }
        public string? Feedback { get; private set; }
        public string Subtitle=>Feedback??defaultSubtitle;

        public StatefulRow(Hit hit,string group,CommandSpec? command=null,bool isRunning=false,string? initialFeedback=null)
        {
            Hit=hit;
            Group=group;
            Command=command;
            defaultSubtitle=command?.Category??(hit.Kind is HitKinds.File or HitKinds.Folder ? hit.Path : "");
            IsRunning=isRunning;
            Feedback=initialFeedback;
        }

        public void SetFeedback(string value)=>Feedback=value;

        public bool SameState(StatefulRow other)
            =>IsRunning==other.IsRunning
            &&string.Equals(Feedback,other.Feedback,StringComparison.Ordinal)
            &&string.Equals(Subtitle,other.Subtitle,StringComparison.Ordinal);
    }

    static LauncherBestMatchRow<Row> Create()=>new(new(r=>r.Hit,r=>r.Group,r=>r.Command,(r,group)=>r with{Group=group}));

    static LauncherBestMatchRow<StatefulRow> CreateStateful(Func<Hit,bool> isRunning,Func<CommandSpec?,string?>? initialFeedback=null)
        =>new(new(
            r=>r.Hit,
            r=>r.Group,
            r=>r.Command,
            (r,group)=>new StatefulRow(r.Hit,group,r.Command,isRunning(r.Hit),initialFeedback?.Invoke(r.Command)),
            (cached,current)=>cached.SameState(current)));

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

        var twin=new Row(new("Visual Studio Code","D:/Portable/Code.exe","","",HitKinds.App),ResultGroups.Applications);
        check(Create().Apply([app,twin,doc],SearchModes.All,"visual studio code").All(r=>r.Group!=ResultGroups.BestMatch),"best match: two rows just as strong leave the group out");

        var timer=new CommandSpec(TimerText.Command,"Temporizador de 25 minutos",CommandCategories.Utilities,"TimerMaterialIcon","");
        var offer=new Row(new(timer.Title,"cmd:"+timer.Id,timer.Category,"",HitKinds.Command),ResultGroups.BestMatch,timer);
        var timed=Create().Apply([offer,app,doc],SearchModes.All,"visual studio code");
        check(timed.Count==3&&timed.Count(r=>r.Group==ResultGroups.BestMatch)==1&&ReferenceEquals(timed[0],offer),"best match: the offer of a timer keeps the tall row to itself");

        var song=new CommandSpec(MusicOrder.Command,"Visual Studio Code",CommandCategories.Utilities,"MusicNoteIcon","");
        var asked=new Row(new(song.Title,"cmd:"+song.Id,song.Category,"",HitKinds.Command),ResultGroups.BestMatch,song);
        check(Create().Apply([asked,app,doc],SearchModes.All,"visual studio code").Count(r=>r.Group==ResultGroups.BestMatch)==1,"best match: a song that was asked for keeps the tall row to itself");

        var settled=Create();
        settled.Apply([doc],SearchModes.All,"visual studio code");
        check(settled.Apply([doc,app],SearchModes.All,"visual studio code",moved:true).Count==2,"best match: once the selection moved, a late winner is not put on top");
        var weakDoc=new Row(new("visual studio code.txt","C:/Docs/visual studio code.txt","Docs","",HitKinds.File),ResultGroups.Documents);
        var held=Create();
        var shownBest=held.Apply([weakDoc],SearchModes.All,"visual studio code")[^1];
        var kept=held.Apply([weakDoc,app],SearchModes.All,"visual studio code",moved:true)[^1];
        check(shownBest.Group==ResultGroups.BestMatch&&ReferenceEquals(shownBest,kept),"best match: the row on screen keeps its place once the selection moved");
        check(held.Apply([weakDoc,app],SearchModes.All,"visual studio code")[^1].Hit==app.Hit,"best match: with the selection untouched the stronger row takes the place");
        held.Apply([weakDoc],SearchModes.All,"visual studio code");
        check(held.Apply([app],SearchModes.All,"visual studio code",moved:true)[^1].Hit==app.Hit,"best match: a row that is gone does not hold the place");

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

        RunStatefulChecks(check,order);
    }

    static void RunStatefulChecks(Action<bool,string> check,IComparer<string> order)
    {
        var codeHit=new Hit("Visual Studio Code","C:/Apps/Code.lnk","","",HitKinds.App);
        var calendarHit=new Hit("Calendario","C:/Apps/Calendar.lnk","","",HitKinds.App);
        var docHit=new Hit("presupuesto.xlsx","C:/Docs/presupuesto.xlsx","Docs","",HitKinds.File);
        var muteCommand=CommandCatalog.All.First(c=>c.Id=="mute");
        var muteHit=new Hit(muteCommand.Title,"cmd:"+muteCommand.Id,muteCommand.Category,muteCommand.Detail,HitKinds.Command);
        var themeCommand=CommandCatalog.All.First(c=>c.Id==QuickToggles.Theme);
        var themeHit=new Hit(themeCommand.Title,"cmd:"+themeCommand.Id,themeCommand.Category,themeCommand.Detail,HitKinds.Command);

        bool codeRunning=false;
        var appBestMatch=CreateStateful(h=>h.Path==codeHit.Path&&codeRunning);

        var stage1App=new StatefulRow(codeHit,ResultGroups.Applications,isRunning:codeRunning);
        var stage1Doc=new StatefulRow(docHit,ResultGroups.Documents);
        var firstAppBest=appBestMatch.Apply([stage1App,stage1Doc],SearchModes.All,"visual studio code")[^1];
        var stage2App=new StatefulRow(codeHit,ResultGroups.Applications,isRunning:codeRunning);
        var stage2Weak=new StatefulRow(calendarHit,ResultGroups.Applications);
        var secondAppBest=appBestMatch.Apply([stage2App,stage1Doc,stage2Weak],SearchModes.All,"visual studio code")[^1];
        check(ReferenceEquals(firstAppBest,secondAppBest)&&!secondAppBest.IsRunning,"best match: same-state stateful rows still reuse the exact instance across stages");

        codeRunning=true;
        var runningAppSource=new StatefulRow(codeHit,ResultGroups.Applications,isRunning:codeRunning);
        var startedAppBest=appBestMatch.Apply([runningAppSource,stage1Doc],SearchModes.All,"visual studio code")[^1];
        check(!ReferenceEquals(firstAppBest,startedAppBest)&&startedAppBest.IsRunning,"best match: an app starting between queries produces a fresh row with IsRunning=true");

        var runningStage2Source=new StatefulRow(codeHit,ResultGroups.Applications,isRunning:codeRunning);
        var startedStage2Best=appBestMatch.Apply([runningStage2Source,stage1Doc,stage2Weak],SearchModes.All,"visual studio code")[^1];
        check(ReferenceEquals(startedAppBest,startedStage2Best)&&startedStage2Best.IsRunning,"best match: a running app reuses its row across stages while IsRunning stays true");

        codeRunning=false;
        var stoppedAppSource=new StatefulRow(codeHit,ResultGroups.Applications,isRunning:codeRunning);
        var stoppedAppBest=appBestMatch.Apply([stoppedAppSource,stage1Doc],SearchModes.All,"visual studio code")[^1];
        check(!ReferenceEquals(startedAppBest,stoppedAppBest)&&!stoppedAppBest.IsRunning,"best match: an app closing between queries produces a fresh row with IsRunning=false");

        appBestMatch.Apply([stoppedAppSource],SearchModes.All,"");
        var afterEmptyBest=appBestMatch.Apply([new StatefulRow(codeHit,ResultGroups.Applications,isRunning:codeRunning)],SearchModes.All,"visual studio code")[^1];
        check(!ReferenceEquals(stoppedAppBest,afterEmptyBest),"best match: an empty query clears the cached row before a later search");

        appBestMatch.Apply([stoppedAppSource],SearchModes.Apps,"visual studio code");
        var afterModeBest=appBestMatch.Apply([new StatefulRow(codeHit,ResultGroups.Applications,isRunning:codeRunning)],SearchModes.All,"visual studio code")[^1];
        check(!ReferenceEquals(afterEmptyBest,afterModeBest),"best match: switching out of All mode clears the cached row");

        appBestMatch.Apply([stage2Weak],SearchModes.All,"zzqx");
        var afterNoMatchBest=appBestMatch.Apply([new StatefulRow(codeHit,ResultGroups.Applications,isRunning:codeRunning)],SearchModes.All,"visual studio code")[^1];
        check(!ReferenceEquals(afterModeBest,afterNoMatchBest),"best match: a query with no best match clears the cached row");

        var cmdBestMatch=CreateStateful(_=>false);
        var muteSource1=new StatefulRow(muteHit,ResultGroups.Commands,muteCommand);
        var muteBest1=cmdBestMatch.Apply([muteSource1],SearchModes.All,muteCommand.Title)[^1];
        muteBest1.SetFeedback("Silenciado (viejo)");
        var muteSource2=new StatefulRow(muteHit,ResultGroups.Commands,muteCommand);
        var muteBest2=cmdBestMatch.Apply([muteSource2],SearchModes.All,muteCommand.Title)[^1];
        check(!ReferenceEquals(muteBest1,muteBest2)&&muteBest2.Subtitle==muteSource2.Subtitle&&muteBest2.Feedback is null,"best match: stale command feedback does not leak onto a later query");

        muteBest2.SetFeedback(muteSource2.Subtitle);
        var muteSource3=new StatefulRow(muteHit,ResultGroups.Commands,muteCommand);
        var muteBest3=cmdBestMatch.Apply([muteSource3],SearchModes.All,muteCommand.Title)[^1];
        check(!ReferenceEquals(muteBest2,muteBest3)&&muteBest3.Feedback is null,"best match: explicit feedback matching the default subtitle still refreshes when source has no feedback");

        string themeState="Oscuro";
        var toggleBestMatch=CreateStateful(_=>false,c=>c?.Id==QuickToggles.Theme?themeState:null);
        var themeSource1=new StatefulRow(themeHit,ResultGroups.Commands,themeCommand,initialFeedback:themeState);
        var themeBest1=toggleBestMatch.Apply([themeSource1],SearchModes.All,themeCommand.Title)[^1];
        var themeSourceStage2=new StatefulRow(themeHit,ResultGroups.Commands,themeCommand,initialFeedback:themeState);
        var themeBestStage2=toggleBestMatch.Apply([themeSourceStage2,stage1Doc],SearchModes.All,themeCommand.Title)[^1];
        check(ReferenceEquals(themeBest1,themeBestStage2)&&themeBestStage2.Subtitle=="Oscuro","best match: unchanged quick-toggle state reuses its row across stages");

        themeState="Claro";
        var themeSource2=new StatefulRow(themeHit,ResultGroups.Commands,themeCommand,initialFeedback:themeState);
        var themeBest2=toggleBestMatch.Apply([themeSource2],SearchModes.All,themeCommand.Title)[^1];
        check(!ReferenceEquals(themeBest1,themeBest2)&&themeBest2.Subtitle=="Claro","best match: changed quick-toggle state produces a fresh row with updated subtitle");

        var liveBestMatch=CreateStateful(_=>false);
        var livePublisher=new ResultPublisher<StatefulRow>(
            new(r=>r.Hit.Path,r=>r.Group,r=>r.Hit.Kind,(a,b)=>a.Hit==b.Hit&&a.Group==b.Group&&ReferenceEquals(a.Command,b.Command)),
            q=>new StatefulRow(new("web",Queries.Google(q),"","",HitKinds.Web),ResultGroups.Web));
        var activeMuteSource=new StatefulRow(muteHit,ResultGroups.Commands,muteCommand);
        var stage1Plan=livePublisher.Plan(liveBestMatch.Apply([activeMuteSource],SearchModes.All,muteCommand.Title),new(SearchModes.All,0,muteCommand.Title),order,null);
        livePublisher.Apply(stage1Plan);
        var visibleMute=livePublisher.Visible[0];
        visibleMute.SetFeedback("Silenciado");
        var stage2Plan=livePublisher.Plan(liveBestMatch.Apply([activeMuteSource,stage1Doc],SearchModes.All,muteCommand.Title),new(SearchModes.All,0,muteCommand.Title),order,visibleMute);
        livePublisher.Apply(stage2Plan);
        check(ReferenceEquals(livePublisher.Visible[0],visibleMute)&&livePublisher.Visible[0].Subtitle=="Silenciado","best match: in-row feedback on the visible row survives later stages of the same query");

        livePublisher.Apply(livePublisher.Plan(liveBestMatch.Apply([],SearchModes.All,""),new(SearchModes.All,0,""),order,null));
        var nextMuteSource=new StatefulRow(muteHit,ResultGroups.Commands,muteCommand);
        var nextPlan=livePublisher.Plan(liveBestMatch.Apply([nextMuteSource],SearchModes.All,muteCommand.Title),new(SearchModes.All,0,muteCommand.Title),order,null);
        livePublisher.Apply(nextPlan);
        check(!ReferenceEquals(livePublisher.Visible[0],visibleMute)&&livePublisher.Visible[0].Subtitle==nextMuteSource.Subtitle,"best match: a new query after clearing gets a clean row without prior in-row feedback");

        var hibernateCommand=CommandCatalog.All.Single(c=>c.Id=="hibernate");
        var hibernateRow=new StatefulRow(new(hibernateCommand.Title,"cmd:"+hibernateCommand.Id,hibernateCommand.Category,hibernateCommand.Detail,HitKinds.Command),ResultGroups.Commands,hibernateCommand);
        var hiberFileRow=new StatefulRow(new("hiber.txt","C:/Docs/hiber.txt","Docs","",HitKinds.File),ResultGroups.Documents);
        var hiberPlan=livePublisher.Plan(liveBestMatch.Apply([hibernateRow,hiberFileRow],SearchModes.All,"hiber"),new(SearchModes.All,0,"hiber"),order,null);
        check(hiberPlan.Items[0].Hit.Path=="cmd:hibernate","best match: typing 'hiber' keeps Hibernar at index 0 even when hiber.txt exists");
    }

    static int Rank(string group)=>group switch{ResultGroups.BestMatch=>-2,ResultGroups.Applications=>3,ResultGroups.Documents=>10,ResultGroups.Web=>90,_=>5};
}
