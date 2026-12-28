using System;
using System.Collections.Generic;
using System.Linq;
using Scout.Core;
namespace Scout;

/// <summary>What the user can put a shortcut to besides the actions of Scout: the pages that are on, the music and the commands of the search.</summary>
internal static class ShortcutCommands
{
    internal const string Timer="timer";
    // The ones that are asked for often. What turns the computer off or empties something is left in the search, where it is seen first.
    static readonly string[] Usual=
        ["play-pause","media-next","media-prev","screenshot","lock","desktop","window-snap-left","window-snap-right","explorer","downloads","documents","terminal","taskmgr",
         "scout-favorites","scout-folders","scout-storage","scout-status"];

    internal static IEnumerable<string> Offered(IEnumerable<string> pages)
    {
        foreach(var page in WebWidgetCatalog.ResolveEnabled(pages))yield return ShortcutMap.CommandPrefix+WidgetOrders.Command(new(WidgetOrder.Page,page),true);
        yield return ShortcutMap.CommandPrefix+Timer;
        foreach(string id in Usual)if(Find(id) is not null)yield return ShortcutMap.CommandPrefix+id;
    }

    static CommandSpec? Find(string id)=>CommandCatalog.All.FirstOrDefault(command=>command.Id==id);

    /// <summary>The command of a shortcut, or null when it is not one of the search.</summary>
    internal static CommandSpec? Command(string shortcut)=>Usual.Contains(Rest(shortcut))?Find(Rest(shortcut)):null;
    internal static WidgetOrders.Asked? Order(string shortcut)=>WidgetOrders.Of(Rest(shortcut));
    internal static string Rest(string shortcut)=>shortcut[ShortcutMap.CommandPrefix.Length..];

    internal static string Title(string shortcut)
    {
        if(Rest(shortcut)==Timer)return UiText.Get(UiStrings.ShortcutTimer);
        if(Order(shortcut)?.Page is {} page)return UiText.Get(UiStrings.ShortcutOpenPage,page.Title);
        return Command(shortcut) is {} command?command.TitleText is {} title?UiText.Get(title):command.Title:Rest(shortcut);
    }
}
