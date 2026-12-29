using Scout;
using Scout.Core;

static class LauncherQueryPlanChecks
{
    public static void Run(Action<bool, string> check)
    {
        var text = LauncherQueryPlan.Resolve("  informe anual  ", SearchModes.All);
        check(text.Query == "informe anual" && text.Mode == SearchModes.All && text.Observed,
            "plain query is trimmed, stays in All and is observed by search telemetry");
        check(text.Favorites && text.Applications && text.Commands && text.Documents && text.TrailingWeb && !text.WebOnly && !text.SemanticPrompt,
            "All mode uses favorites, apps, commands, files and the trailing web row");

        var web = LauncherQueryPlan.Resolve("web: gatos", SearchModes.All);
        check(web.Mode == SearchModes.Web && web.Query == "gatos" && web.WebOnly && web.Filter.Target == "web",
            "web: target filter switches to the web source with the remaining text");
        check(!web.Observed, "web-targeted queries are not recorded as file search telemetry");
        check(LauncherQueryPlan.Resolve("internet: gatos", SearchModes.All).Mode == SearchModes.Web
            && LauncherQueryPlan.Resolve("apps: code", SearchModes.All).Mode == SearchModes.Apps,
            "target filter aliases select their source regardless of the chosen mode");
        check(!web.Applications && !web.Commands && !web.Documents && !web.TrailingWeb && web.Favorites == false,
            "web search uses neither launcher rows nor files nor a duplicate trailing web row");

        var settings = LauncherQueryPlan.Resolve("configuracion de windows", SearchModes.All);
        check(settings.SettingsQuery && settings.Mode == SearchModes.System && settings.Commands && !settings.Applications && !settings.Documents,
            "Windows settings category query moves All to System commands only");
        check(!LauncherQueryPlan.Resolve("configuracion de windows", SearchModes.Files).Commands,
            "settings category query does not override an explicitly chosen Files mode");

        var sum = LauncherQueryPlan.Resolve("2+3", SearchModes.All);
        check(sum.Calculation.IsExpression && sum.LocalUtility && !sum.Documents && !sum.TrailingWeb && sum.Applications && !sum.ShouldUseSemantic,
            "a calculation answers by itself: no file search or web row, launcher rows remain");
        var incompleteSum = LauncherQueryPlan.Resolve("2 +", SearchModes.All);
        check(incompleteSum.Calculation.Status == QuickCalculationStatus.Incomplete && incompleteSum.LocalUtility && incompleteSum.Documents && incompleteSum.TrailingWeb && !incompleteSum.ShouldUseSemantic,
            "incomplete calculation keeps documents and trailing web visible while avoiding semantic inference");
        var invalidSum = LauncherQueryPlan.Resolve("2/0", SearchModes.All);
        check(invalidSum.Calculation.Status == QuickCalculationStatus.Invalid && invalidSum.LocalUtility && !invalidSum.Documents && !invalidSum.TrailingWeb && !invalidSum.ShouldUseSemantic,
            "invalid calculation renders its error card and suppresses documents and trailing web");
        var filesSum = LauncherQueryPlan.Resolve("2+3", SearchModes.Files);
        check(!filesSum.Calculation.IsExpression && filesSum.Documents && !filesSum.ShouldUseSemantic,
            "Files mode does not evaluate the calculator and searches the text as files");

        check(text.ShouldUseSemantic
            && LauncherQueryPlan.Resolve("tipo:pdf presupuesto", SearchModes.All).ShouldUseSemantic
            && !LauncherQueryPlan.Resolve("tipo:pdf", SearchModes.All).ShouldUseSemantic
            && !LauncherQueryPlan.Resolve("lupa", SearchModes.All).ShouldUseSemantic
            && !LauncherQueryPlan.Resolve("abrir wt", SearchModes.All).ShouldUseSemantic
            && !LauncherQueryPlan.Resolve("acerca de scout", SearchModes.All).ShouldUseSemantic
            && !LauncherQueryPlan.Resolve("cua", SearchModes.All).ShouldUseSemantic,
            "LauncherQueryPlan precomputes ShouldUseSemantic consistently without redundant parsing");

        string?[] seen = new string?[2]; int calls = 0;
        QuickCalculation Record(string? q) { seen[calls++] = q; return QuickCalculator.Evaluate(q); }
        LauncherQueryPlan.Resolve("hola", SearchModes.Apps, Record);
        LauncherQueryPlan.Resolve("hola", SearchModes.System, Record);
        check(calls == 2 && seen[0] is null && seen[1] == "hola", "calculator sees the query only in All and System modes");

        var typed = LauncherQueryPlan.Resolve("tipo:pdf", SearchModes.All);
        check(typed.Filter.HasFilters && typed.Mode == SearchModes.Files && typed.Query.Length == 0 && typed.Documents && !typed.Observed,
            "filter-only query switches to Files and searches by filter without text telemetry");

        var photos = LauncherQueryPlan.Resolve("viaje a la playa", SearchModes.Photos);
        check(photos is { Mode: SearchModes.Files, Query: "viaje a la playa", Documents: true, Applications: false, TrailingWeb: false, ShouldUseSemantic: true }
            && photos.Filter.Matches("C:/a/playa.jpg") && !photos.Filter.Matches("C:/a/playa.docx"),
            "plan: choosing Photos keeps the words and their meaning, and only photos pass");
        check(LauncherQueryPlan.Resolve("viaje", SearchModes.Documents).Filter.Matches("C:/a/viaje.xlsx")
            && !LauncherQueryPlan.Resolve("viaje", SearchModes.Documents).Filter.Matches("C:/a/viaje.mp4")
            && LauncherQueryPlan.Resolve("viaje", SearchModes.Videos).Filter.Matches("C:/a/viaje.mp4")
            && LauncherQueryPlan.Resolve("viaje", SearchModes.Audio).Filter.Matches("C:/a/viaje.mp3"),
            "plan: each kind of file lets its own through");
        check(LauncherQueryPlan.Resolve("tipo:pdf viaje", SearchModes.Photos).Filter.Matches("C:/a/viaje.pdf")
            && LauncherQueryPlan.Resolve("web: gatos", SearchModes.Photos).Mode == SearchModes.Web,
            "plan: what is typed wins over the chosen kind");
        var empty = LauncherQueryPlan.Resolve("", SearchModes.All);
        check(empty.Favorites && !empty.Documents && !empty.TrailingWeb && !empty.Observed,
            "empty All query shows home rows without file search or web row");

        check(LauncherQueryPlan.Resolve("viaje", SearchModes.Semantic) is { SemanticPrompt: true, Applications: false, Documents: false, Favorites: false }
            && !LauncherQueryPlan.Resolve("", SearchModes.Semantic).SemanticPrompt,
            "Semantic mode offers only the meaning prompt, and only for non-empty text");
        var semanticFiltered = LauncherQueryPlan.Resolve("tipo:pdf presupuesto", SearchModes.Semantic);
        check(semanticFiltered.Mode == SearchModes.Semantic && semanticFiltered.Filter.HasFilters && semanticFiltered.Query == "presupuesto" && semanticFiltered.SemanticPrompt,
            "Semantic mode is preserved when document filters accompany the query");
        var semanticNatural = LauncherQueryPlan.Resolve("archivos pdf presupuesto", SearchModes.Semantic);
        check(semanticNatural.Mode == SearchModes.Semantic && semanticNatural.Filter.HasFilters && semanticNatural.Query == "presupuesto" && semanticNatural.SemanticPrompt,
            "Semantic mode is preserved with standalone natural file-type filters");
        check(LauncherQueryPlan.Resolve("hola", SearchModes.Favorites) is { Favorites: true, Applications: false, Commands: false, Documents: false },
            "Favorites mode uses favorites and suggestions only");
    }
}
