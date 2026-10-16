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
    public string Kind=>Command?.Id.StartsWith("win:")==true ? "Configuración" : Hit.Kind=="App" ? "Aplicación" : Hit.Kind=="Sistema" ? "Comando" : Hit.Kind;
    public string Group { get; }
    public string Subtitle { get; }
    public string Glyph { get; }
    public string IconBackground { get; }
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    ImageSource? icon;
    public ImageSource? Icon => icon;
    public Visibility FallbackVisibility=>icon is null ? Visibility.Visible : Visibility.Collapsed;
    async void LoadIcon() { var custom=OverridePath?.Invoke(Hit.Path);icon=custom is not null ? FileIcons.Custom(custom) : await FileIcons.GetAsync(Hit.Path); PropertyChanged?.Invoke(this,new(nameof(Icon)));PropertyChanged?.Invoke(this,new(nameof(FallbackVisibility))); }
    bool running;
    public bool IsRunning { get=>running;set{if(running==value)return;running=value;PropertyChanged?.Invoke(this,new(nameof(RunningVisibility)));} }
    public Visibility RunningVisibility=>running ? Visibility.Visible : Visibility.Collapsed;
    internal static Func<string,string?>? OverridePath;
    internal static Func<string,bool>? Running;
    public CommandSpec? Command { get; }
    public ResultItem(Hit hit,string group,CommandSpec? command=null)
    {
        Hit=hit;Group=group;Command=command;
        Subtitle=command?.Category=="Scout"?"Scout · "+command.Detail:command?.Category ?? (hit.Kind=="Archivo" ? hit.Project : hit.Kind=="Web" ? "Google" : "");
        Glyph=command?.Glyph ?? (hit.Kind=="Carpeta" ? "\uE8B7" : hit.Kind=="Archivo" ? "\uE8A5" : hit.Kind=="Web" ? "\uE774" : "\uE71D");
        IconBackground=hit.Kind is "App" or "Archivo" ? "Transparent" : hit.Kind=="Web" ? "#2A3B37" : "#34343A";
        if(hit.Kind=="App")IsRunning=Running?.Invoke(hit.Path)==true;
        if(hit.Kind=="App" || hit.Kind=="Archivo" || hit.Kind=="Carpeta")LoadIcon();
    }
}
