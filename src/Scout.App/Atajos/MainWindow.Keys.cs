using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Scout.Core;

namespace Scout;

/// <summary>
/// The shortcuts that Scout announces beside each action of a result. They count wherever the keyboard is: in the bar,
/// in the list, in the document at its side or in the big preview, where there is one result and the footer still names them.
/// </summary>
public partial class MainWindow
{
    static readonly string[] ResultKeys=[ResultActionPlan.RevealGesture,ResultActionPlan.ElevateGesture,ResultActionPlan.CopyGesture,ResultActionPlan.InformationGesture];

    static string ResultShortcut(string gesture)=>gesture switch
    {
        ResultActionPlan.PreviewGesture=>ShortcutMap.Preview,
        ResultActionPlan.RevealGesture=>ShortcutMap.Reveal,
        ResultActionPlan.CopyGesture=>ShortcutMap.CopyPath,
        ResultActionPlan.InformationGesture=>ShortcutMap.Information,
        ResultActionPlan.ElevateGesture=>ShortcutMap.Elevate,
        _=>""
    };

    string? ResultGesture(KeyEventArgs e)=>ResultKeys.FirstOrDefault(gesture=>Pressed(e,ResultShortcut(gesture)));

    /// <summary>The result that is on screen: the one of the big preview, which may not be in the list, or the selected one.</summary>
    ResultItem? ResultInHand()
    {
        var selected=Results.SelectedItem as ResultItem;
        if(!previewOpen)return compact?null:selected;
        if(previewPath is null||string.Equals(selected?.Hit.Path,previewPath,StringComparison.OrdinalIgnoreCase))return selected;
        return new ResultItem(new Hit(System.IO.Path.GetFileName(previewPath),previewPath,"","",HitKinds.File),ResultGroups.Documents);
    }

    /// <summary>Launcher shortcut for the result in hand, matched against the same plan the panel shows.</summary>
    bool TryRunResultShortcut(KeyEventArgs e)
    {
        if(ResultGesture(e) is not {} gesture)return false;
        // Where Enter has no second use, with other keys it is still Enter: it opens the result, or the suggestions of the small bar.
        if(e.Key==Key.Enter&&(ResultInHand() is not {} item||Announced(item,gesture) is null))return false;
        e.Handled=true;
        if(!e.IsRepeat)RunResultShortcut(gesture).Observe("result-shortcut");
        return true;
    }

    async Task RunResultShortcut(string gesture)
    {
        // As with Enter, what was just written counts, not the results of the letter before.
        if(!previewOpen&&!compact&&searchTimer.IsEnabled){searchTimer.Stop();await RefreshResults();}
        // The details that are already open leave with the same keys.
        if(gesture==ResultActionPlan.InformationGesture&&previewOpen&&preview is null){ClosePreview();return;}
        if(ResultInHand() is not {} item){Notify(UiText.Get(UiStrings.ShortcutNeedsResult));return;}
        if(Announced(item,gesture) is {} chosen)chosen.Run();
        else Notify(UiText.Get(UiStrings.ShortcutNotForResult,ShortcutText(gesture)));
    }

    PanelAction? Announced(ResultItem item,string gesture)=>ResultActions(item).FirstOrDefault(action=>action.Shortcut==ShortcutText(gesture));
}
