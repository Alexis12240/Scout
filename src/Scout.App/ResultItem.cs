using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scout.Core;
namespace Scout;
internal sealed class ResultItem : System.ComponentModel.INotifyPropertyChanged
{
    public Hit Hit { get; }
    public string Title=>Command is null||Hit.Title!=Command.Title&&Hit.Title!=CommandLocalization.Title(Command,"en-US")?Hit.Title:CommandLocalization.Title(Command,UiText.Language);
    bool ExecutableFile=>Hit.Kind==HitKinds.File&&System.IO.Path.GetExtension(Hit.Path).ToLowerInvariant() is ".exe" or ".msi" or ".msix";
    public string Kind=>ExecutableFile?UiText.Get(UiStrings.SearchExecutableKind):(Command?.Id.StartsWith("win:")==true ? UiText.Get(UiStrings.KindSettings) : UiText.Display(Hit.Kind,HitKinds.Label));
    internal void RefreshLanguage(){foreach(var property in new[]{nameof(Title),nameof(Subtitle),nameof(Kind)})PropertyChanged?.Invoke(this,new(property));}
    public string Group { get; }
    readonly string subtitle;
    string? feedback;
    public string Subtitle=>feedback??(Command is null?CurrentSubtitle():Command.Category==CommandCategories.Scout?"Scout · "+CommandLocalization.Detail(Command,UiText.Language):CommandLocalization.Category(Command,UiText.Language));
    string CurrentSubtitle()
    {
        string raw=Hit.Media is not null
            ?System.Text.RegularExpressions.Regex.Replace(ResultText.MediaSubtitle(Hit),@"\s+"," ").Trim()
            :subtitle;
        return ExecutableFile?UiText.Get(UiStrings.SearchExecutableFile,raw):raw;
    }
    internal void SetFeedback(string value){feedback=value;PropertyChanged?.Invoke(this,new(nameof(Subtitle)));}
    internal bool SameState(ResultItem other)=>running==other.running&&string.Equals(feedback,other.feedback,StringComparison.Ordinal)&&string.Equals(Subtitle,other.Subtitle,StringComparison.Ordinal);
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
            if(iconWanted&&!iconRequested)
            {
                iconRequested=true;
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(new Action(LoadIcon),System.Windows.Threading.DispatcherPriority.Background);
            }
            return icon;
        }
    }
    public Visibility FallbackVisibility=>icon is null ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>Reloads an icon already shown; rows never bound load on first display.</summary>
    internal void RefreshIcon(){if(iconRequested)LoadIcon();}
    async void LoadIcon()
    {
        try { var custom=OverridePath?.Invoke(Hit.Path);icon=custom is not null?FileIcons.Custom(custom):null;if(icon is null)icon=await FileIcons.GetAsync(Hit.Path); }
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
        subtitle=command?.Category==CommandCategories.Scout?"Scout · "+command.Detail:command?.Category ?? (hit.Kind is HitKinds.File or HitKinds.Folder ? hit.Path : hit.Kind==HitKinds.Web ? "Google" : "");
        if(hit.Media is not null)
        {
            subtitle=ResultText.MediaSubtitle(hit);
        }
        // A result row has two lines. Embedded PDF newlines must not push its title outside the row.
        subtitle=System.Text.RegularExpressions.Regex.Replace(subtitle,@"\s+"," ").Trim();
        Glyph=command?.Glyph ?? (hit.Kind==HitKinds.Folder ? "\uE8B7" : hit.Kind==HitKinds.File ? "\uE8A5" : hit.Kind==HitKinds.Web ? "\uE774" : "\uE71D");
        if(hit.Kind==HitKinds.App)IsRunning=Running?.Invoke(hit.Path)==true;
        if(command is not null&&QuickToggles.ShowsState(command.Id))LoadState(command.Id);
        iconWanted=hit.Kind==HitKinds.App || hit.Kind==HitKinds.File || hit.Kind==HitKinds.Folder;
    }
}
