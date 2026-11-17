using System;
using Scout.Core;

namespace Scout;

/// <summary>
/// Decides which result sources one launcher search uses: the effective mode
/// after typed filters, the <c>web:</c> prefix and settings-category queries,
/// the quick calculation, and whether files, the trailing web row and search
/// telemetry apply. Pure: the window still builds the rows (icons need WPF)
/// and runs the searches; it only asks this plan which ones.
/// </summary>
internal sealed record LauncherQueryPlan(
    string Query,
    SearchQuery Filter,
    string Mode,
    bool SettingsQuery,
    QuickCalculation Calculation,
    bool LocalUtility,
    bool Observed)
{
    bool Launcher => Mode is not (SearchModes.Semantic or SearchModes.Web);

    /// <summary>Favorites and frequent suggestions.</summary>
    public bool Favorites => Mode is SearchModes.All or SearchModes.Favorites;
    public bool SemanticPrompt => Mode == SearchModes.Semantic && Query.Length > 0;
    public bool WebOnly => Mode == SearchModes.Web;
    public bool Applications => Launcher && Mode is SearchModes.All or SearchModes.Apps;
    public bool Commands => Launcher && Mode is SearchModes.All or SearchModes.System;
    /// <summary>A calculation answers the query by itself; files are not searched.</summary>
    public bool Documents => Launcher && !Calculation.IsExpression && Mode is SearchModes.All or SearchModes.Files
        && (Query.Length > 0 || Filter.HasFilters);
    public bool TrailingWeb => Launcher && !Calculation.IsExpression && Mode == SearchModes.All && Query.Length > 0;

    /// <param name="input">The query box text.</param>
    /// <param name="mode">The mode chosen in the launcher.</param>
    /// <param name="evaluate">Calculator; defaults to <see cref="QuickCalculator.Evaluate(string?)"/>.</param>
    public static LauncherQueryPlan Resolve(string input, string mode, Func<string?, QuickCalculation>? evaluate = null)
    {
        evaluate ??= QuickCalculator.Evaluate;
        var filter = SearchQuery.Parse(input.Trim());
        string query = filter.Text;
        string selected = mode;
        if (filter.HasFilters)
            selected = filter.Target switch { "apps" => SearchModes.Apps, "system" => SearchModes.System, "web" => SearchModes.Web, _ => SearchModes.Files };
        // Telemetry covers file searches as typed, before a web: prefix redirects them.
        bool observed = query.Length > 0 && (selected is SearchModes.All or SearchModes.Files);
        if (query.StartsWith("web:", StringComparison.OrdinalIgnoreCase)) { selected = SearchModes.Web; query = query[4..].Trim(); }
        bool settingsQuery = SettingsCatalog.IsCategoryQuery(query);
        if (selected == SearchModes.All && settingsQuery) selected = SearchModes.System;
        var calculation = selected is SearchModes.All or SearchModes.System ? evaluate(query) : evaluate(null);
        bool localUtility = calculation.IsExpression
            || !filter.HasFilters && (WindowsSystemCommands.IsToolQuery(query) || ScoutActions.Intent(query) == "scout-updates");
        return new(query, filter, selected, settingsQuery, calculation, localUtility, observed);
    }
}
