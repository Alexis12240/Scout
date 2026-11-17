namespace Scout.Core;

public sealed record LauncherActivity(bool SemanticBusy,bool SemanticPaused,bool Indexing,bool Paused,bool Querying,bool ModelLoaded,string SemanticMode);

/// <summary>Launcher eligibility and ordering over captured metadata; execution,
/// icons, shell integration and control publication stay in platform adapters.</summary>
public static class LauncherSelection
{
    public static IReadOnlyList<Favorite> Favorites(IEnumerable<Favorite> favorites,string query)
        =>favorites.Where(f=>query.Length==0||(!string.IsNullOrWhiteSpace(f.Alias)&&FavoriteRules.Alias(f.Alias).StartsWith(FavoriteRules.Alias(query)))||Ranking.Score(f.Title,query)>int.MinValue)
            .OrderByDescending(f=>query.Length>0&&FavoriteRules.Alias(f.Alias)==FavoriteRules.Alias(query)).ToArray();
    public static IReadOnlyList<UsageItem> Suggestions(IEnumerable<UsageItem> suggestions,string query)
        =>suggestions.Where(u=>query.Length==0||Ranking.Score(u.Title,query)>int.MinValue).ToArray();
    public static IReadOnlyList<Hit> Applications(IEnumerable<Hit> applications,string query,string mode,IReadOnlyDictionary<string,int> uses,IReadOnlyCollection<string> recent)
    {
        if(mode is not (SearchModes.All or SearchModes.Apps))return [];
        int Score(Hit h)
        {
            var score=ApplicationSearch.Score(h.Title,query,uses.GetValueOrDefault(h.Path));
            if(h.Title=="PowerShell 7"&&Ranking.Normalize(query)=="pwsh")return 1500;
            if(score==int.MinValue)return score;
            if(h.Title=="PowerShell 7"&&(query.Length==0||Ranking.Normalize(query).Contains("powershell")))score+=180;
            if(query.Length==0&&new[]{"chatgpt","matlab","arduino","notepad","bloc de notas","visual studio code"}.Any(n=>Ranking.Normalize(h.Title).StartsWith(n)))score+=150;
            if(query.Length==0&&recent.Contains(h.Path))score+=250;return score;
        }
        return applications.Select(h=>(Hit:h,Score:Score(h))).Where(x=>x.Score!=int.MinValue)
            .OrderByDescending(x=>x.Score).ThenBy(x=>x.Hit.Title).Take(mode==SearchModes.Apps?60:query.Length==0?7:10).Select(x=>x.Hit).ToArray();
    }
    public static IReadOnlyList<CommandSpec> Commands(string query,string mode,bool settingsQuery,LauncherActivity activity,IReadOnlyDictionary<string,int> uses)
    {
        if(mode is not (SearchModes.All or SearchModes.System))return [];
        var exactTool=WindowsSystemCommands.SuggestedIntent(query);
        var matches=CommandCatalog.All.Where(c=>ScoutActions.Available(c.Id,activity.SemanticBusy,activity.SemanticPaused,activity.Indexing,activity.Paused,activity.Querying,activity.ModelLoaded))
            .Select(c=>ScoutActions.Mode(c.Id)==activity.SemanticMode?c with{Detail="Seleccionado · "+c.Detail}:c)
            .Where(c=>!settingsQuery||c.Id.StartsWith("win:")||c.Id=="settings"||c.Category==CommandCategories.Scout)
            .Where(c=>!new[]{"settings-sound","settings-display","settings-wifi","settings-bluetooth","settings-power","settings-apps"}.Contains(c.Id))
            .Select(c=>(Command:c,Score:c.Id==exactTool?2500:ScoutActions.Score(c,query,uses.GetValueOrDefault("cmd:"+c.Id))))
            .Where(x=>x.Score!=int.MinValue)
            .OrderByDescending(x=>x.Command.Id==exactTool)
            .ThenByDescending(x=>WindowsSystemCommands.IsSettingsIntent(query)&&x.Command.Id.StartsWith("win:",StringComparison.Ordinal))
            .ThenByDescending(x=>x.Score).ThenBy(x=>x.Command.Title).Select(x=>x.Command);
        if(mode==SearchModes.All&&query.Length==0)return new[]{"scout-status","scout-favorites","scout-preferences","desktop","play-pause"}.Select(id=>CommandCatalog.All.Single(c=>c.Id==id)).ToArray();
        return mode==SearchModes.All?matches.Take(12).ToArray():matches.ToArray();
    }
}
