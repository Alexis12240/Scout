using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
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
        return ResultActionPlan.For(subject).Where(entry=>!(openIsPreview&&entry.Action==ResultAction.Preview)).Select(entry=>Bind(entry,result,favorite)).ToList();
    }

    PanelAction Bind(ResultActionEntry entry,ResultItem result,bool favorite)
    {
        var path=result.Hit.Path;
        void Guard(Action run){try{run();}catch(Exception ex){Notify(ex.Message);}}
        void Copy(Action copy,UiString done)=>Guard(()=>{copy();Notify(UiText.Get(done));});
        string Folder()=>result.Hit.Kind==HitKinds.Folder?path:Path.GetDirectoryName(path)??path;
        (UiString Label,string Icon,Action Run) binding=entry.Action switch
        {
            ResultAction.Open=>(PrimaryLabel(result),"ExternalIcon",async()=>await ExecuteItem(result)),
            ResultAction.Preview=>(UiStrings.MenuPreview,"EyeIcon",async()=>await ShowPreview()),
            ResultAction.Reveal=>(UiStrings.MenuLocation,"FolderIcon",()=>Guard(()=>{Launcher.Reveal(RevealTarget(result));Hide();})),
            ResultAction.OpenWith=>(UiStrings.MenuOpenWith,"AppWindowIcon",()=>Guard(()=>{Launcher.OpenWith(path);Remember(result);Hide();})),
            ResultAction.RunAsAdmin=>(UiStrings.MenuRunAsAdmin,"ShieldIcon",()=>Guard(()=>{if(Launcher.RunAsAdministrator(path)){Remember(result);Hide();}})),
            ResultAction.SearchInside=>(UiStrings.MenuSearchInside,"SearchIcon",()=>SearchInside(path)),
            ResultAction.OpenTerminal=>(UiStrings.MenuOpenTerminal,"TerminalIcon",()=>Guard(()=>{PowerShellLauncher.OpenAt(Folder());Hide();})),
            ResultAction.OpenInBrowser=>(UiStrings.MenuOpenInBrowser,"GlobeIcon",()=>Guard(()=>{Launcher.Open(path);Hide();})),
            ResultAction.CopyPath=>(UiStrings.MenuCopyPath,"CopyIcon",()=>Copy(()=>Clipboard.SetText(path),UiStrings.ClipboardPathCopied)),
            ResultAction.CopyFile=>(UiStrings.MenuCopyFile,"FileIcon",()=>Copy(()=>Clipboard.SetFileDropList(new StringCollection{path}),UiStrings.ClipboardFileCopied)),
            ResultAction.CopyName=>(UiStrings.MenuCopyName,"TypeIcon",()=>Copy(()=>Clipboard.SetText(Path.GetFileName(Path.TrimEndingDirectorySeparator(path))),UiStrings.ClipboardNameCopied)),
            ResultAction.CopyLink=>(UiStrings.MenuCopyLink,"LinkIcon",()=>Copy(()=>Clipboard.SetText(path),UiStrings.ClipboardLinkCopied)),
            ResultAction.Information=>(UiStrings.MenuInformation,"InfoIcon",()=>ShowResultDetails(result)),
            ResultAction.Properties=>(UiStrings.MenuProperties,"ListIcon",()=>Guard(()=>Launcher.ShowProperties(path))),
            ResultAction.IndexState=>(UiStrings.MenuIndexState,"DatabaseIcon",async()=>await ShowDocumentInspection(path)),
            ResultAction.Pin=>(favorite?UiStrings.MenuEditFavorite:UiStrings.MenuPinFavorite,"PinIcon",async()=>await PinSelected(result)),
            ResultAction.RemoveFavorite=>(UiStrings.MenuRemoveFavorite,"CloseIcon",async()=>{if(CommitFavorites(settings.Favorites.Where(f=>!f.Target.Equals(path,StringComparison.OrdinalIgnoreCase)).ToList()))await RefreshResults();}),
            ResultAction.HideSuggestion=>(UiStrings.MenuHideSuggestion,"CloseIcon",async()=>{settings.HiddenSuggestions.Add(path);settings.Save();await RefreshResults();}),
            _=>throw new ArgumentOutOfRangeException(nameof(entry),entry.Action,null)
        };
        return new(UiText.Get(binding.Label),UiText.Get(entry.Group),binding.Icon,binding.Run,ShortcutText(entry.Gesture),ShortcutGesture(entry.Gesture));
    }

    /// <summary>Names what Enter does for this result, in the footer button and as the
    /// panel's first action, following <see cref="ExecuteItem"/>.</summary>
    static UiString PrimaryLabel(ResultItem item)
    {
        if(item.Command is not null)return UiStrings.ActionRun;
        if(item.Hit.Kind is HitKinds.Web or HitKinds.Semantic)return UiStrings.ActionSearch;
        if(item.Hit.Kind==HitKinds.Calculator)return UiStrings.MenuCopy;
        if(OpensInPreview(item.Hit))return UiStrings.MenuPreview;
        return UiStrings.ActionOpen;
    }

    /// <summary>Enter opens PDF and local HTML documents in Scout's own preview, not in another app.</summary>
    static bool OpensInPreview(Hit hit)=>hit.Kind==HitKinds.File&&(Path.GetExtension(hit.Path).Equals(".pdf",StringComparison.OrdinalIgnoreCase)||LocalHtmlDocument.Supports(hit.Path));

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

    /// <summary>Launcher shortcut for the selected result, matched against the same plan the panel shows.</summary>
    bool TryRunResultShortcut(KeyEventArgs e)
    {
        if(Keyboard.Modifiers==ModifierKeys.None||compact||Results.SelectedItem is not ResultItem selected)return false;
        if(ResultActions(selected).FirstOrDefault(action=>action.Matches(e)) is not { } action)return false;
        e.Handled=true;action.Run();return true;
    }

    static string ShortcutText(string gesture)=>gesture switch
    {
        "" => "",
        ResultActionPlan.PreviewGesture=>UiText.Get(UiStrings.ShortcutPreview),
        _=>string.Join(" ",gesture.Split('+').Select(key=>key=="Enter"?"↵":key))
    };

    static KeyGesture? ShortcutGesture(string gesture)=>gesture.Contains('+')?(KeyGesture?)new KeyGestureConverter().ConvertFromInvariantString(gesture):null;
}
