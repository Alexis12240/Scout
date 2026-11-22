using Scout.Core;

static class LauncherChecks
{
    public static void Run(Action<bool,string> check)
    {
        Favorite[] favorites=[new("prefix","First","one","App",Alias:"go now"),new("exact","Second","two","App",Alias:"go")];
        check(LauncherSelection.Favorites(favorites,"go").Select(f=>f.Id).SequenceEqual(new[]{"exact","prefix"}),"Core launcher keeps exact aliases ahead of matching favorite prefixes");
        check(LauncherSelection.Favorites(favorites,"").Count==2,"empty launcher query keeps every pinned favorite");
        UsageItem[] suggestions=[new("Needle report","one","Archivo","",3,DateTime.UtcNow),new("Other","two","App","",3,DateTime.UtcNow)];
        check(LauncherSelection.Suggestions(suggestions,"needle").Select(s=>s.Target).SequenceEqual(new[]{"one"}),"automatic favorite text filtering stays in Core without launching a target");
        var apps=Enumerable.Range(0,70).Select(i=>new Hit("Application "+i.ToString("D2"),"app-"+i,"","","App")).ToArray();
        var uses=new Dictionary<string,int>();
        var initial=LauncherSelection.Applications(apps,"","Todo",uses,[apps[^1].Path]);
        check(initial.Count==7&&initial[0].Path==apps[^1].Path,"Core application selection preserves recent-use promotion and the seven-item empty launcher cap");
        check(LauncherSelection.Applications(apps,"","Apps",uses,[]).Count==60,"Apps mode retains its sixty-item cap");
        check(LauncherSelection.Applications(apps,"application","Todo",uses,[]).Count==10,"typed launcher query retains its ten-application cap");
        Hit[] shells=[new("PowerShell 7","pwsh","","","App"),new("Windows PowerShell","powershell","","","App")];
        check(LauncherSelection.Applications(shells,"pwsh","Apps",uses,[])[0].Path=="pwsh","PowerShell seven alias behavior survives UI policy extraction");
        check(LauncherSelection.Applications(apps,"","Archivos",uses,[]).Count==0,"application metadata cannot enter a documents-only search mode");
        var activity=new LauncherActivity(false,false,false,false,false,false,"Equilibrado");
        check(LauncherSelection.Commands("","Todo",false,activity,uses).Select(c=>c.Id).SequenceEqual(new[]{"scout-status","scout-favorites","scout-preferences","desktop","play-pause"}),"Core launcher preserves the exact five default command shortcuts and their order");
        var busy=activity with{Indexing=true};
        check(!LauncherSelection.Commands("indexar","Sistema",false,busy,uses).Any(c=>c.Id=="scout-index"),"command availability respects active indexing through a typed state snapshot");
        check(LauncherSelection.Commands("equilibrado","Sistema",false,activity,uses).Any(c=>c.Id=="scout-mode-balanced"&&c.Detail.StartsWith("Seleccionado")),"selected engine-mode annotation remains attached to its command metadata");
        check(LauncherSelection.Commands("","Apps",false,activity,uses).Count==0,"command selection respects the requested mode without calling WPF actions");

        Favorite[] bestFavorites=[
            new("fav-alias","Notas de trabajo","C:/docs/work.md",HitKinds.File,"docs","wk"),
            new("fav-title","MiProyecto","C:/projects/miproyecto",HitKinds.Folder,"projects","")
        ];
        Hit[] bestApps=[
            new("Notion","app:notion","Apps","",HitKinds.App),
            new("Visual Studio Code","app:vscode","Apps","",HitKinds.App),
            new("Calculo","app:calculo","Apps","",HitKinds.App)
        ];
        Hit[] bestDocs=[
            new("Notion.pdf","C:/docs/Notion.pdf","docs","",HitKinds.File),
            new("Presupuesto.xlsx","C:/docs/Presupuesto.xlsx","docs","",HitKinds.File),
            new("calculadora_notas_2025.pdf","C:/docs/calculadora_notas_2025.pdf","docs","",HitKinds.File),
            new("document-alpha.txt","C:/docs/document-alpha.txt","docs","",HitKinds.File),
            new("document-beta.txt","C:/docs/document-beta.txt","docs","",HitKinds.File)
        ];

        check(LauncherSelection.BestMatch("",bestFavorites,bestApps,CommandCatalog.All,bestDocs) is null,"BestMatch returns null for empty queries");
        check(LauncherSelection.BestMatch("   ",bestFavorites,bestApps,CommandCatalog.All,bestDocs) is null,"BestMatch returns null for whitespace queries");

        var aliasWinner=LauncherSelection.BestMatch("wk",bestFavorites,bestApps,CommandCatalog.All,bestDocs);
        check(aliasWinner is{Source:BestMatchSource.Favorite}&&aliasWinner.Hit.Path=="C:/docs/work.md","BestMatch picks exact favorite alias over other sources");

        var favoriteTitleWinner=LauncherSelection.BestMatch("miproyecto",bestFavorites,bestApps,CommandCatalog.All,bestDocs);
        check(favoriteTitleWinner is{Source:BestMatchSource.Favorite}&&favoriteTitleWinner.Hit.Path=="C:/projects/miproyecto","BestMatch picks exact favorite title");

        var windowsIntentWinner=LauncherSelection.BestMatch("calculadora",[],bestApps,CommandCatalog.All,bestDocs);
        check(windowsIntentWinner is{Source:BestMatchSource.Command}&&windowsIntentWinner.Hit.Path=="cmd:windows-calculator","BestMatch picks exact Windows command intent over weak app/document matches");

        var appVsDocWinner=LauncherSelection.BestMatch("notion",[],bestApps,CommandCatalog.All,bestDocs);
        check(appVsDocWinner is{Source:BestMatchSource.Application}&&appVsDocWinner.Hit.Path=="app:notion","BestMatch prefers exact application over exact document stem");

        var appAliasWinner=LauncherSelection.BestMatch("vscode",[],bestApps,CommandCatalog.All,bestDocs);
        check(appAliasWinner is{Source:BestMatchSource.Application}&&appAliasWinner.Hit.Path=="app:vscode","BestMatch promotes known high-score application alias");

        var exactDocWinner=LauncherSelection.BestMatch("presupuesto",[],bestApps,CommandCatalog.All,bestDocs);
        check(exactDocWinner is{Source:BestMatchSource.Document}&&exactDocWinner.Hit.Path=="C:/docs/Presupuesto.xlsx","BestMatch selects exact document when no stronger source matches");

        check(LauncherSelection.BestMatch("doc",bestFavorites,bestApps,CommandCatalog.All,bestDocs) is null,"BestMatch returns null for ambiguous prefix queries instead of guessing");
        check(LauncherSelection.BestMatch("noti",bestFavorites,bestApps,CommandCatalog.All,bestDocs) is null,"BestMatch ignores weak prefix/fuzzy matches");

        var englishCommandWinner=LauncherSelection.BestMatch("restart",[],bestApps,CommandCatalog.All,bestDocs);
        check(englishCommandWinner is{Source:BestMatchSource.Command}&&englishCommandWinner.Hit.Path=="cmd:restart","BestMatch promotes exact English command aliases");
        var suggestedWinner=LauncherSelection.BestMatch("administrados de tareas",[],bestApps,CommandCatalog.All,bestDocs);
        check(suggestedWinner is{Source:BestMatchSource.Command}&&suggestedWinner.Hit.Path=="cmd:taskmgr","BestMatch uses SuggestedIntent for tool typos");
        Hit[] tieApps=[new("Visual Studio Code","app:vscode","Apps","",HitKinds.App),new("Visual Studio Code - Insiders","app:vscode-insiders","Apps","",HitKinds.App)];
        var usageWinner=LauncherSelection.BestMatch("visual studio code - insiders",[],tieApps,CommandCatalog.All,bestDocs,new Dictionary<string,int>{{"app:vscode-insiders",5}});
        check(usageWinner is{Source:BestMatchSource.Application}&&usageWinner.Hit.Path=="app:vscode-insiders","BestMatch accepts caller usage weights");
    }
}
