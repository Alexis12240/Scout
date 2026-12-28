using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Scout.Core;

namespace Scout;

/// <summary>
/// Binds <see cref="ResultActionPlan"/> to what each action does. The plan decides which
/// actions a result has and in what order; this file only runs them, so the action panel
/// and the launcher's keyboard shortcuts always offer the same actions.
/// </summary>
public partial class MainWindow
{
    List<PanelAction> ResultActions(ResultItem result)
    {
        var path=result.Hit.Path;
        bool favorite=settings.Favorites.Any(f=>f.Target.Equals(path,StringComparison.OrdinalIgnoreCase));
        bool canElevate=result.Hit.Kind==HitKinds.App&&Launcher.CanRunAsAdministrator(path);
        var subject=new ResultActionSubject(result.Hit.Kind,favorite,result.Group==ResultGroups.Frequent,canElevate);
        // When Enter already opens Scout's preview, a second "Preview" row would repeat it.
        bool openIsPreview=OpensInPreview(result.Hit);
        // In the big preview, neither of the two would do anything but close it.
        bool shown=previewOpen;
        return ResultActionPlan.For(subject).Where(entry=>!(entry.Action==ResultAction.Preview&&(openIsPreview||shown)||entry.Action==ResultAction.Open&&openIsPreview&&shown)).Select(entry=>Bind(entry,result,favorite)).ToList();
    }

    PanelAction Bind(ResultActionEntry entry,ResultItem result,bool favorite)
    {
        var path=result.Hit.Path;
        async void Guard(Func<Task> run){try{await run();}catch(Exception ex){NotifyFailure(PlainError.Text(ex,UiText.Language));}}
        // What it opens can take seconds to answer, so it opens off the window and Scout leaves when it has.
        void Outside(Action open,bool remember=false)=>Guard(()=>OpenAndLeave(path,()=>{open();return true;},remember?result:null));
        string Folder()=>result.Hit.Kind==HitKinds.Folder?path:Path.GetDirectoryName(path)??path;
        (UiString Label,string Icon,Action Run) binding=entry.Action switch
        {
            ResultAction.Open=>(PrimaryLabel(result),"ExternalIcon",async()=>await ExecuteItem(result)),
            ResultAction.Preview=>(UiStrings.MenuPreview,"EyeIcon",async()=>await SeeInScout(result)),
            ResultAction.Reveal=>(UiStrings.MenuLocation,"FolderIcon",()=>Outside(()=>Launcher.Reveal(RevealTarget(result)))),
            ResultAction.OpenWith=>(UiStrings.MenuOpenWith,"AppWindowIcon",()=>Outside(()=>Launcher.OpenWith(path),remember:true)),
            ResultAction.RunAsAdmin=>(UiStrings.MenuRunAsAdmin,"ShieldIcon",()=>Guard(()=>OpenAndLeave(path,()=>Launcher.RunAsAdministrator(path),result))),
            ResultAction.SearchInside=>(UiStrings.MenuSearchInside,"SearchIcon",()=>SearchInside(path)),
            ResultAction.OpenTerminal=>(UiStrings.MenuOpenTerminal,"TerminalIcon",()=>Outside(()=>PowerShellLauncher.OpenAt(Folder()))),
            ResultAction.OpenInBrowser=>(UiStrings.MenuOpenInBrowser,"GlobeIcon",()=>Outside(()=>Launcher.Open(path))),
            ResultAction.CopyPath=>(UiStrings.MenuCopyPath,"CopyIcon",()=>CopyWithUndo(path,UiStrings.ClipboardPathCopied).Observe("copy")),
            ResultAction.CopyFile=>(UiStrings.MenuCopyFile,"FileIcon",()=>Guard(async()=>{await SharedClipboard.SetFile(path);NotifyDone(UiText.Get(UiStrings.ClipboardFileCopied));})),
            ResultAction.CopyName=>(UiStrings.MenuCopyName,"TypeIcon",()=>CopyWithUndo(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)),UiStrings.ClipboardNameCopied).Observe("copy")),
            ResultAction.CopyLink=>(UiStrings.MenuCopyLink,"LinkIcon",()=>CopyWithUndo(path,UiStrings.ClipboardLinkCopied).Observe("copy")),
            ResultAction.Information=>(UiStrings.MenuInformation,"InfoIcon",()=>ShowResultDetails(result)),
            ResultAction.Properties=>(UiStrings.MenuProperties,"ListIcon",()=>Guard(()=>OffWindow.Run(()=>Launcher.ShowProperties(path)))),
            ResultAction.IndexState=>(UiStrings.MenuIndexState,"DatabaseIcon",async()=>await ShowDocumentInspection(path)),
            ResultAction.Pin=>(favorite?UiStrings.MenuEditFavorite:UiStrings.MenuPinFavorite,"PinIcon",async()=>await PinSelected(result)),
            ResultAction.RemoveFavorite=>(UiStrings.MenuRemoveFavorite,"TrashIcon",async()=>await RemoveFavorite(path)),
            ResultAction.HideSuggestion=>(UiStrings.MenuHideSuggestion,"CloseIcon",async()=>await HideSuggestion(path)),
            _=>throw new ArgumentOutOfRangeException(nameof(entry),entry.Action,null)
        };
        return new(UiText.Get(binding.Label),UiText.Get(entry.Group),binding.Icon,binding.Run,ShortcutText(entry.Gesture),ShortcutGesture(entry.Gesture),Destroys:entry.Action==ResultAction.RemoveFavorite);
    }

    /// <summary>Names what Enter does for this result, in the footer button and as the
    /// panel's first action, following <see cref="ExecuteItem"/>.</summary>
    internal static UiString PrimaryLabel(ResultItem item)
    {
        if(item.Command?.Id==TimerText.Command)return UiStrings.ActionStart;
        if(item.Command is {Id:MusicOrder.Command} song)return song.Glyph==MusicOrder.PlayIcon?UiStrings.Play:UiStrings.ActionSearch;
        if(WidgetOrders.Of(item.Command?.Id) is {} usual&&WidgetOrders.IsCommand(usual.Order))
            return usual.Order switch{WidgetOrder.Song or WidgetOrder.Answer=>UiStrings.MenuCopy,WidgetOrder.Web=>UiStrings.ActionSearch,WidgetOrder.Folder or WidgetOrder.Shortcuts or WidgetOrder.Switch or WidgetOrder.Memory or WidgetOrder.Latest or WidgetOrder.Captures or WidgetOrder.Reminders or WidgetOrder.Notes=>UiStrings.ActionOpen,_=>UiStrings.ActionRun};
        if(WidgetOrders.Of(item.Command?.Id) is {} order&&!WidgetOrders.IsMusic(order.Order)&&!WidgetOrders.IsTimer(order.Order))return UiStrings.ActionOpen;
        if(item.Command is not null)return UiStrings.ActionRun;
        if(item.Hit.Kind is HitKinds.Web or HitKinds.Semantic)return UiStrings.ActionSearch;
        if(item.Hit.Kind==HitKinds.Calculator)return UiStrings.MenuCopy;
        if(OpensInPreview(item.Hit))return UiStrings.MenuPreview;
        return UiStrings.ActionOpen;
    }

    /// <summary>Enter shows folders and previewable files in Scout, not in another app.</summary>
    static bool OpensInPreview(Hit hit) => hit.Kind == HitKinds.Folder || hit.Kind == HitKinds.File && IsPreviewableFile(hit.Path);

    /// <summary>An app is revealed at the program its shortcut starts, not at the Start menu shortcut.</summary>
    static string RevealTarget(ResultItem result)
    {
        if(result.Hit.Kind!=HitKinds.App)return result.Hit.Path;
        var target=ShortcutMetadata.CachedTarget(result.Hit.Path);
        return target.Length>0&&File.Exists(target)?target:result.Hit.Path;
    }

    /// <summary>Scopes the query to a folder with the same <c>in:</c> filter a user can type.</summary>
    void SearchInside(string folder)
    {
        QueryBox.Text="in:\""+folder+"\" ";QueryBox.CaretIndex=QueryBox.Text.Length;QueryBox.Focus();
    }

    /// <summary>The plan names each action by the keys it came with; what is shown and answers are the ones of the user.</summary>
    string ShortcutText(string gesture)=>gesture.Contains('+')?Said(ResultShortcut(gesture)):gesture=="Enter"?"↵":gesture;

    KeyGesture? ShortcutGesture(string gesture)
        =>gesture.Contains('+')&&shortcuts[ResultShortcut(gesture)].Chord is {IsEmpty:false} chord?new KeyGesture(KeyInterop.KeyFromVirtualKey((int)chord.Key),(ModifierKeys)chord.Modifiers):null;
}
