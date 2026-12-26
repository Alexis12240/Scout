using System;
using System.Linq;
using System.Windows.Automation;
using Scout.Core;
using Scout.Glass;
namespace Scout;

/// <summary>What kind of thing to look for, in the order Tab walks it. Four at most: with more, the selector stops reading at a glance.</summary>
internal static class SearchFilters
{
    internal static readonly (string Mode,UiString Name)[] All=
        [(SearchModes.All,UiStrings.ModeAll),(SearchModes.Apps,UiStrings.ModeApps),(SearchModes.Files,UiStrings.ModeFiles),(SearchModes.Web,UiStrings.ModeWeb)];

    /// <summary>Where Tab goes from <paramref name="mode"/>, or null past either end.</summary>
    internal static string? Step(string mode,bool back)
    {
        int next=Array.FindIndex(All,filter=>filter.Mode==mode)+(back?-1:1);
        return next>=0&&next<All.Length?All[next].Mode:null;
    }
    internal static LiquidSegments Create()=>new(){Focusable=false};
    internal static void Name(LiquidSegments row)
    {
        row.SetItems(All.Select(filter=>(filter.Mode,UiText.Get(filter.Name))).ToArray());
        AutomationProperties.SetName(row,UiText.Get(UiStrings.SearchMode));
    }
}
