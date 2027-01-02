using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scout.Core;
namespace Scout;
internal sealed partial class ResultItem : System.ComponentModel.INotifyPropertyChanged, IResultRowMetadata
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    public Hit Hit { get; }
    /// <summary>Where the result is; a command has an internal name instead, which says nothing to the user.</summary>
    public string? HoverPath=>Command is null?Hit.Path:null;
    string IResultRowMetadata.Title=>Hit.Title;
    CommandSpec? IResultRowMetadata.Command=>Command;
    public string Title=>Command is null||Hit.Title!=Command.Title&&Hit.Title!=CommandLocalization.Title(Command,"en-US")?Hit.Title:CommandLocalization.Title(Command,UiText.Language);
    bool ExecutableFile=>Hit.Kind==HitKinds.File&&System.IO.Path.GetExtension(Hit.Path).ToLowerInvariant() is ".exe" or ".msi" or ".msix";
    public string Kind=>ExecutableFile?UiText.Get(UiStrings.SearchExecutableKind):(Command?.Id.StartsWith("win:")==true ? UiText.Get(UiStrings.KindSettings) : UiText.Display(Hit.Kind,HitKinds.Label));
    internal void RefreshLanguage()
    {
        foreach(var property in new[]{nameof(Title),nameof(Subtitle),nameof(BestDetail),nameof(BestAction),nameof(Kind),nameof(ToggleChecked),nameof(StateBadgeText),nameof(HasStateBadge),nameof(VectorIcon)})
            PropertyChanged?.Invoke(this,new(property));
        if(Command is not null&&QuickToggles.ShowsState(Command.Id))LoadState(Command.Id);
    }
    internal void RefreshVectorIcon(){PropertyChanged?.Invoke(this,new(nameof(VectorIcon)));PropertyChanged?.Invoke(this,new(nameof(FilledIcon)));}
    string ActiveKey=>UiIcons.PreferredKey(UiIcons.KeyForHit(Hit,Command));
    public bool FilledIcon=>UiIcons.IsMaterialSymbol(ActiveKey);
    public Geometry VectorIcon=>FilledIcon?UiIcons.Resolve(ActiveKey):UiIcons.Resolve(Hit,Command);
    public string Group { get; }
    /// <summary>The best match has its own, taller row.</summary>
    public bool IsBest=>Group==ResultGroups.BestMatch;
    public string BestAction=>UiText.Get(MainWindow.PrimaryLabel(this));
    /// <summary>A switch already is the action, so it goes without a button.</summary>
    public Visibility BestActionVisibility=>IsToggle?Visibility.Collapsed:Visibility.Visible;
    string? changedOn;
    bool changedRequested;
    /// <summary>Where it is and, for a file, when it last changed. The date is read off the window's thread.</summary>
    public string BestDetail
    {
        get
        {
            if(!changedRequested&&Hit.Kind==HitKinds.File&&feedback is null){changedRequested=true;LoadChanged();}
            return changedOn is null?Subtitle:Subtitle.Length==0?changedOn:Subtitle+" · "+changedOn;
        }
    }
    async void LoadChanged()
    {
        string path=Hit.Path;
        var changed=await System.Threading.Tasks.Task.Run(()=>
        {
            // A missing file reports 1601 instead of failing.
            try{var time=System.IO.File.GetLastWriteTime(path);return time.Year>1980?time:(DateTime?)null;}
            catch(Exception error) when(error is System.IO.IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return null;}
        });
        if(changed is not {} date)return;
        changedOn=date.ToString("d MMM yyyy",System.Globalization.CultureInfo.GetCultureInfo(UiText.Language));
        PropertyChanged?.Invoke(this,new(nameof(BestDetail)));
    }
    readonly string subtitle;
    string? feedback;
    bool? toggleChecked;
    string? stateBadgeText;
    public bool IsToggle=>Command is not null&&QuickToggles.IsToggle(Command.Id);
    internal bool IsScoutToggle=>Command is not null&&Command.Id.StartsWith("scout-",StringComparison.Ordinal)&&QuickToggles.IsToggle(Command.Id);
    public bool? ToggleChecked=>toggleChecked;
    public string StateBadgeText=>stateBadgeText??"";
    public bool HasStateBadge=>!IsToggle&&!string.IsNullOrEmpty(stateBadgeText);
    public Visibility ToggleVisibility=>IsToggle?Visibility.Visible:Visibility.Collapsed;
    public Visibility StateBadgeVisibility=>HasStateBadge?Visibility.Visible:Visibility.Collapsed;
    public Visibility KindVisibility=>IsToggle||HasStateBadge?Visibility.Collapsed:Visibility.Visible;
    public string Subtitle=>feedback??(Command is null?CurrentSubtitle():Command.Category==CommandCategories.Scout?"Scout · "+CommandLocalization.Detail(Command,UiText.Language):CommandLocalization.Category(Command,UiText.Language));
    string CurrentSubtitle()
    {
        string raw=Hit.Media is not null
            ?WhitespaceRegex().Replace(ResultText.MediaSubtitle(Hit)," ").Trim()
            :subtitle;
        return ExecutableFile?UiText.Get(UiStrings.SearchExecutableFile,raw):raw;
    }
    internal void SetFeedback(string value)
    {
        feedback=value;
        if(Command is not null)
        {
            if(QuickToggles.IsToggle(Command.Id)&&TryParseToggleState(Command.Id,value,out var parsed))
                SetToggleState(parsed);
            else if(QuickToggles.IsStateBadge(Command.Id))
                SetStateBadge(value);
        }
        PropertyChanged?.Invoke(this,new(nameof(Subtitle)));PropertyChanged?.Invoke(this,new(nameof(BestDetail)));
    }
    internal void SetToggleState(bool? value)
    {
        if(toggleChecked==value)return;
        toggleChecked=value;
        PropertyChanged?.Invoke(this,new(nameof(ToggleChecked)));
    }
    internal void SetStateBadge(string? value)
    {
        string? normalized=string.IsNullOrWhiteSpace(value)?null:value;
        if(string.Equals(stateBadgeText,normalized,StringComparison.Ordinal))return;
        stateBadgeText=normalized;
        PropertyChanged?.Invoke(this,new(nameof(StateBadgeText)));
        PropertyChanged?.Invoke(this,new(nameof(HasStateBadge)));
        PropertyChanged?.Invoke(this,new(nameof(StateBadgeVisibility)));
        PropertyChanged?.Invoke(this,new(nameof(KindVisibility)));
    }
    internal void RefreshScoutToggleState(bool paused,bool semanticEnabled,bool semanticBusy,bool semanticPaused)
    {
        if(Command is null)return;
        switch(Command.Id)
        {
            case "scout-pause":SetToggleState(paused);break;
            case "scout-resume":SetToggleState(!paused);break;
            case "scout-semantic-start":SetToggleState(semanticEnabled&&semanticBusy&&!semanticPaused);break;
            case "scout-semantic-pause":SetToggleState(semanticPaused);break;
            case "scout-semantic-resume":SetToggleState(semanticBusy&&!semanticPaused);break;
        }
    }
    static bool TryParseToggleState(string id,string state,out bool? value)
    {
        if(id==QuickToggles.Theme)
        {
            if(string.Equals(state,UiText.Get(UiStrings.QuickToggleDark),StringComparison.Ordinal)){value=true;return true;}
            if(string.Equals(state,UiText.Get(UiStrings.QuickToggleLight),StringComparison.Ordinal)){value=false;return true;}
        }
        else
        {
            if(string.Equals(state,UiText.Get(UiStrings.QuickToggleOn),StringComparison.Ordinal)){value=true;return true;}
            if(string.Equals(state,UiText.Get(UiStrings.QuickToggleOff),StringComparison.Ordinal)){value=false;return true;}
        }
        if(string.Equals(state,UiText.Get(UiStrings.QuickToggleUnavailable),StringComparison.Ordinal))
        {
            value=null;return true;
        }
        value=null;
        return false;
    }
    internal bool SameState(ResultItem other)=>running==other.running&&toggleChecked==other.toggleChecked&&string.Equals(stateBadgeText,other.stateBadgeText,StringComparison.Ordinal)&&string.Equals(feedback,other.feedback,StringComparison.Ordinal)&&string.Equals(Subtitle,other.Subtitle,StringComparison.Ordinal);
    public string Glyph { get; }
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    ImageSource? icon;
    bool iconWanted,iconRequested;
    /// <summary>Icons load when a row is first bound, so a publication of ~100 rows only
    /// pays for the virtualized rows on screen. The load is posted at Background
    /// priority so a cached icon never notifies inside the binding that asked for it.</summary>
    public ImageSource? Icon
    {
        get
        {
            if(icon is null&&iconWanted&&!iconRequested)
            {
                iconRequested=true;
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(new Action(LoadIcon),System.Windows.Threading.DispatcherPriority.Background);
            }
            return icon;
        }
    }
    public Visibility FallbackVisibility=>icon is null ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>A picture that is not the one of a file, such as the icon of a web page.</summary>
    internal void ShowIcon(ImageSource picture){icon=picture;PropertyChanged?.Invoke(this,new(nameof(Icon)));PropertyChanged?.Invoke(this,new(nameof(FallbackVisibility)));}
    /// <summary>The same row in another group. What an order says about itself and the icon of its page go along; the
    /// rest of the rows ask for theirs again.</summary>
    internal ResultItem InGroup(string group)
    {
        var copy=new ResultItem(Hit,group,Command);
        if(WidgetOrders.Of(Command?.Id) is null)return copy;
        if(feedback is not null)copy.SetFeedback(feedback);
        if(icon is not null)copy.ShowIcon(icon);
        return copy;
    }
    /// <summary>Reloads an icon already shown; rows never bound load on first display.</summary>
    internal void RefreshIcon(){if(iconRequested)LoadIcon();}
    async void LoadIcon()
    {
        try { var custom=OverridePath?.Invoke(Hit.Path);icon=custom is not null?FileIcons.Custom(custom):null;if(icon is null)icon=await FileIcons.GetAsync(Hit.Path,Hit.Kind==HitKinds.Folder); }
        catch(Exception error) when(error is System.IO.IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.COMException) { icon=null; }
        PropertyChanged?.Invoke(this,new(nameof(Icon)));PropertyChanged?.Invoke(this,new(nameof(FallbackVisibility)));
    }
    /// <summary>Quick-setting rows show their current state, like the Windows panel.</summary>
    async void LoadState(string id)
    {
        // A state that cannot be read leaves the row's normal subtitle.
        try{string? state=await QuickSettings.StateAsync(id);if(state is not null&&feedback is null)SetFeedback(state);}
        catch(Exception){}
    }
    bool running;
    public bool IsRunning { get=>running;set{if(running==value)return;running=value;PropertyChanged?.Invoke(this,new(nameof(RunningVisibility)));} }
    public Visibility RunningVisibility=>running ? Visibility.Visible : Visibility.Collapsed;
    internal static Func<string,string?>? OverridePath;
    internal static Func<string,bool>? Running;
    public CommandSpec? Command { get; }
    public ResultItem(Hit hit,string group,CommandSpec? command=null)
    {
        Hit=hit;Group=group;Command=command;
        subtitle=command?.Category==CommandCategories.Scout?"Scout · "+command.Detail:command?.Category ?? (group==ResultGroups.Opened ? hit.Project : hit.Kind is HitKinds.File or HitKinds.Folder ? hit.Path : hit.Kind==HitKinds.Web ? "Google" : "");
        if(hit.Media is not null)
        {
            subtitle=ResultText.MediaSubtitle(hit);
        }
        // A result row has two lines. Embedded PDF newlines must not push its title outside the row.
        subtitle=WhitespaceRegex().Replace(subtitle," ").Trim();
        Glyph=command?.Glyph ?? (hit.Kind==HitKinds.Folder ? "\uE8B7" : hit.Kind==HitKinds.File ? "\uE8A5" : hit.Kind==HitKinds.Web ? "\uE774" : "\uE71D");
        if(hit.Kind==HitKinds.App)IsRunning=Running?.Invoke(hit.Path)==true;
        if(command is not null&&QuickToggles.ShowsState(command.Id))LoadState(command.Id);
        iconWanted=hit.Kind==HitKinds.App || hit.Kind==HitKinds.File || hit.Kind==HitKinds.Folder;
        if(iconWanted&&OverridePath?.Invoke(hit.Path) is null&&FileIcons.TryGetCached(hit.Path,hit.Kind==HitKinds.Folder) is{} cached)
        {
            icon=cached;
            iconRequested=true;
        }
    }
}
