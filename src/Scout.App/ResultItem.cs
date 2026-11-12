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
    public string Title=>Hit.Title;
    public string Kind=>UiText.TranslateLabel(Command?.Id.StartsWith("win:")==true ? "Configuración" : Hit.Kind=="App" ? "Aplicación" : Hit.Kind=="Sistema" ? "Comando" : Hit.Kind);
    internal void RefreshLanguage()=>PropertyChanged?.Invoke(this,new(nameof(Kind)));
    public string Group { get; }
    readonly string subtitle;
    string? feedback;
    public string Subtitle=>feedback??subtitle;
    internal void SetFeedback(string value){feedback=value;PropertyChanged?.Invoke(this,new(nameof(Subtitle)));}
    public string Glyph { get; }
    public Brush IconBackground { get; }
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    ImageSource? icon;
    public ImageSource? Icon => icon;
    public Visibility FallbackVisibility=>icon is null ? Visibility.Visible : Visibility.Collapsed;
    async void LoadIcon()
    {
        try { var custom=OverridePath?.Invoke(Hit.Path);icon=custom is not null ? FileIcons.Custom(custom) : await FileIcons.GetAsync(Hit.Path); }
        catch(Exception error) when(error is System.IO.IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.COMException) { icon=null; }
        PropertyChanged?.Invoke(this,new(nameof(Icon)));PropertyChanged?.Invoke(this,new(nameof(FallbackVisibility)));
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
        subtitle=command?.Category=="Scout"?"Scout · "+command.Detail:command?.Category ?? (hit.Kind is "Archivo" or "Carpeta" ? hit.Path : hit.Kind=="Web" ? "Google" : "");
        if(hit.Media is not null)
        {
            int detail=hit.Preview.IndexOf(" · cobertura ",StringComparison.Ordinal);
            subtitle=detail>=0?hit.Preview[..detail]:hit.Preview;
        }
        // A result row has two lines. Embedded PDF newlines must not push its title outside the row.
        subtitle=System.Text.RegularExpressions.Regex.Replace(subtitle,@"\s+"," ").Trim();
        Glyph=command?.Glyph ?? (hit.Kind=="Carpeta" ? "\uE8B7" : hit.Kind=="Archivo" ? "\uE8A5" : hit.Kind=="Web" ? "\uE774" : "\uE71D");
        IconBackground=hit.Kind is "App" or "Archivo" ? Brushes.Transparent : ThemePalette.Brush("IconSurfaceBrush");
        if(hit.Kind=="App")IsRunning=Running?.Invoke(hit.Path)==true;
        if(hit.Kind=="App" || hit.Kind=="Archivo" || hit.Kind=="Carpeta")LoadIcon();
    }
}
