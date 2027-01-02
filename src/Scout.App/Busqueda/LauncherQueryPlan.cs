using System;
using System.Linq;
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
    bool Observed,
    bool ShouldUseSemantic = false,
    AssistantIntent? AssistantIntent = null,
    bool OwnPlace = false)
{
    bool Launcher => Mode is not (SearchModes.Semantic or SearchModes.Web);
    bool CalculationSuppressesResults => Calculation.Status is QuickCalculationStatus.Success or QuickCalculationStatus.Invalid;

    /// <summary>Favorites and frequent suggestions.</summary>
    public bool Favorites => Mode is SearchModes.All or SearchModes.Favorites;
    public bool SemanticPrompt => Mode == SearchModes.Semantic && Query.Length > 0;
    public bool WebOnly => Mode == SearchModes.Web;
    public bool Applications => Launcher && Mode is SearchModes.All or SearchModes.Apps;
    public bool Commands => Launcher && Mode is SearchModes.All or SearchModes.System;
    /// <summary>A completed or invalid calculation answers the query by itself; incomplete typing keeps files visible.</summary>
    /// <summary>When Scout is asked to open something of its own, there is no file to look for.</summary>
    public bool Documents => Launcher && !OwnPlace && !CalculationSuppressesResults && Mode is SearchModes.All or SearchModes.Files
        && (Query.Length > 0 || Filter.HasFilters);
    public bool TrailingWeb => Launcher && !CalculationSuppressesResults && Mode == SearchModes.All && Query.Length > 0;

    /// <param name="input">The query box text.</param>
    /// <param name="mode">The mode chosen in the launcher.</param>
    /// <param name="evaluate">Calculator; defaults to <see cref="QuickCalculator.Evaluate(string?)"/>.</param>
    public static LauncherQueryPlan Resolve(string input, string mode, Func<string?, QuickCalculation>? evaluate = null)
    {
        bool customEvaluator = evaluate is not null;
        evaluate ??= QuickCalculator.Evaluate;
        var filter = SearchQuery.Parse(input.Trim());
        // A chosen kind of file is the same as typing it; a type that was typed wins.
        if (SearchModes.FileType(mode) is { } type)
        {
            if (!filter.Filters.Any(f => f.Kind is "type" or "ext")) filter = filter with { Filters = [.. filter.Filters, new SearchFilter("type", type)] };
            mode = SearchModes.Files;
        }
        string query = filter.Text;
        string selected = mode;
        if (filter.HasFilters)
            selected = filter.Target switch
            {
                "apps" => SearchModes.Apps,
                "system" => SearchModes.System,
                "web" => SearchModes.Web,
                _ => mode == SearchModes.Semantic ? SearchModes.Semantic : SearchModes.Files
            };
        // Telemetry covers file searches as typed, before a web: prefix or pasted URL redirects them.
        bool observed = query.Length > 0 && (selected is SearchModes.All or SearchModes.Files);
        if (query.StartsWith("web:", StringComparison.OrdinalIgnoreCase)) { selected = SearchModes.Web; query = query[4..].Trim(); }
        else if (selected == SearchModes.All && Queries.IsWeb(input.Trim())) { selected = SearchModes.Web; query = input.Trim(); observed = false; }
        bool settingsQuery = SettingsCatalog.IsCategoryQuery(query);
        if (selected == SearchModes.All && settingsQuery) selected = SearchModes.System;
        bool evaluatedQuery = selected is SearchModes.All or SearchModes.System;
        var calculation = evaluatedQuery ? evaluate(query) : evaluate(null);
        bool localUtility = calculation.IsExpression;
        bool? hasSystemIntent = null;
        bool? hasScoutIntent = null;
        AssistantIntent? assistantIntent = null;
        if (!localUtility && !filter.HasFilters)
        {
            bool isTool = WindowsSystemCommands.IsToolQuery(query, out string? suggestedTool);
            hasSystemIntent = suggestedTool is not null;
            if (isTool)
            {
                localUtility = true;
            }
            else
            {
                string? scoutIntent = ScoutActions.Intent(query);
                hasScoutIntent = scoutIntent is not null;
                localUtility = scoutIntent is "scout-updates" or "scout-news";
            }

            if (!settingsQuery && selected is SearchModes.All or SearchModes.Apps or SearchModes.System)
            {
                assistantIntent = AssistantIntentResolver.Resolve(query, filter);
                if (assistantIntent is { Kind: AssistantIntentKind.AppLaunch, AppQuery: { Length: > 0 } appQuery })
                {
                    if (selected == SearchModes.All)
                    {
                        selected = SearchModes.Apps;
                    }
                    if (selected == SearchModes.Apps)
                    {
                        query = appQuery;
                        localUtility = true;
                        observed = false;
                    }
                }
                else if (assistantIntent is { Kind: AssistantIntentKind.Command or AssistantIntentKind.QuickToggle })
                {
                    localUtility = true;
                    hasSystemIntent = true;
                }
            }
        }
        bool shouldUseSemantic = !localUtility
            && selected is SearchModes.All or SearchModes.Files
            && query.Length > 0
            && HybridSearch.ShouldUseSemantic(
                query,
                parsedQuery: filter,
                isCalculatorExpression: evaluatedQuery && !customEvaluator ? calculation.IsExpression : null,
                hasSystemIntent: hasSystemIntent,
                hasScoutIntent: hasScoutIntent);
        bool ownPlace = selected == SearchModes.All && !filter.HasFilters && ScoutPlaces.Find(input) is { Firm: true };
        shouldUseSemantic &= !ownPlace;
        return new(query, filter, selected, settingsQuery, calculation, localUtility, observed, shouldUseSemantic, assistantIntent, ownPlace);
    }
}
