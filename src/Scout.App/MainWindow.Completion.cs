using System;
using System.Linq;
using System.Windows.Controls;
using Scout.Core;
using Scout.Glass;
namespace Scout;

// What the search bar offers to finish: applications, commands and the documents already found.
public partial class MainWindow
{
    static readonly string[] nothing=[];
    QueryCompletion? completion;

    void PrepareCompletion()
    {
        completion=new(QueryBox,RestOfTheWord);
        ((Grid)QueryBox.Parent).Children.Add(completion);
    }

    string RestOfTheWord(string typed)
    {
        if(!QueryBox.IsKeyboardFocusWithin||compact||webVisible||previewOpen||internalPageOpen||IsDictationActive||LevelPanel.IsVisible)return "";
        bool everything=mode==SearchModes.All,ofApps=everything||mode==SearchModes.Apps;
        var used=ofApps?apps.Where(app=>settings.UseCounts.ContainsKey(app.Path)).OrderByDescending(app=>settings.UseCounts[app.Path]).Select(app=>app.Title):nothing;
        return InlineCompletion.Rest(typed,used,ofApps?apps.Select(app=>app.Title):nothing,
            everything||mode==SearchModes.System?LauncherSelection.SearchableCommands.Select(command=>command.TitleText is {} title?UiText.Get(title):command.Title):nothing,
            results.Visible.Where(row=>row.Hit.Kind is HitKinds.File or HitKinds.Folder).Select(row=>row.Hit.Title));
    }
}
