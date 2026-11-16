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
    public string Kind=>Hit.Kind=="App" ? "Aplicación" : Hit.Kind=="Sistema" ? "Comando" : Hit.Kind;
    public string Group { get; }
    public string Subtitle { get; }
    public string Glyph { get; }
    public string IconBackground { get; }
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    ImageSource? icon;
    public ImageSource? Icon => icon;
    public Visibility FallbackVisibility=>icon is null ? Visibility.Visible : Visibility.Collapsed;
    async void LoadIcon() { icon=await FileIcons.GetAsync(Hit.Path); PropertyChanged?.Invoke(this,new(nameof(Icon)));PropertyChanged?.Invoke(this,new(nameof(FallbackVisibility))); }
    public CommandSpec? Command { get; }
    public ResultItem(Hit hit,string group,CommandSpec? command=null)
    {
        Hit=hit;Group=group;Command=command;
        Subtitle=command?.Category ?? (hit.Kind=="Archivo" ? hit.Project : hit.Kind=="Web" ? "Google" : "");
        Glyph=command?.Glyph ?? (hit.Kind=="Archivo" ? "\uE8A5" : hit.Kind=="Web" ? "\uE774" : "\uE71D");
        IconBackground=hit.Kind=="App" ? "#323437" : hit.Kind=="Web" ? "#2A3B37" : "#34343A";
        if(hit.Kind=="App" || hit.Kind=="Archivo")LoadIcon();
    }
}
