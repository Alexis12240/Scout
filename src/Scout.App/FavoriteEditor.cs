using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Scout.Core;
namespace Scout;
internal sealed class FavoriteEditor : UserControl
{
    internal Action<Favorite>? Saved;
    internal Action? Cancelled,CaptureStarted,CaptureEnded;
    internal FavoriteEditor(Favorite value,IEnumerable<Favorite> existing)
    {
        var panel=new StackPanel{Margin=new Thickness(10)};Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        TextBox Field(string label,string text){panel.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,8,0,4)});var box=new TextBox{Text=text};panel.Children.Add(box);return box;}
        var title=Field("Nombre",value.Title);var alias=Field("Alias (opcional)",value.Alias);var hotkey=Field("Atajo global (opcional)",value.Key==0?"Sin atajo":Hotkeys.Describe(value.Modifiers,value.Key));hotkey.IsReadOnly=true;
        uint mods=value.Modifiers,key=value.Key;
        hotkey.GotKeyboardFocus+=(_,_)=>CaptureStarted?.Invoke();hotkey.LostKeyboardFocus+=(_,_)=>CaptureEnded?.Invoke();
        hotkey.PreviewKeyDown+=(_,e)=>
        {
            var k=e.Key==Key.System?e.SystemKey:e.Key;if(k==Key.Escape)return;e.Handled=true;
            if(k is Key.Back or Key.Delete){mods=key=0;hotkey.Text="Sin atajo";return;}
            uint m=0;if(Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))m|=1;if(Keyboard.Modifiers.HasFlag(ModifierKeys.Control))m|=2;if(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))m|=4;if(Keyboard.Modifiers.HasFlag(ModifierKeys.Windows))m|=8;
            uint vk=(uint)KeyInterop.VirtualKeyFromKey(k);if(Hotkeys.Valid(m,vk)){mods=m;key=vk;hotkey.Text=Hotkeys.Describe(m,vk);}
        };
        panel.Children.Add(new TextBlock{Text="Borrar el atajo: Retroceso o Suprimir.",Foreground=(Brush)FindResource("Muted"),FontSize=11,Margin=new Thickness(0,6,0,0)});
        panel.Children.Add(new TextBlock{Text=value.Target,TextTrimming=TextTrimming.CharacterEllipsis,Foreground=(Brush)FindResource("Muted"),Margin=new Thickness(0,12,0,8)});
        var error=new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=ThemePalette.Brush("WarningBrush")};panel.Children.Add(error);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};panel.Children.Add(buttons);
        var cancel=new Button{Content="Volver"};cancel.Click+=(_,_)=>Cancelled?.Invoke();buttons.Children.Add(cancel);
        var save=new Button{Content="Guardar favorito"};buttons.Children.Add(save);
        save.Click+=(_,_)=>{try{var candidate=value with{Title=title.Text.Trim(),Alias=alias.Text.Trim(),Modifiers=mods,Key=key};FavoriteRules.Validate(candidate,existing);Saved?.Invoke(candidate);}catch(Exception ex){error.Text=ex.Message;}};
        Loaded+=(_,_)=>title.Focus();
    }
}
internal sealed class FavoriteEditorPage : InternalPageWindow
{
    internal Favorite? Result;
    internal FavoriteEditorPage(Favorite value,IEnumerable<Favorite> existing,Action<bool> capture)
    {
        Title="Scout · Editar favorito";
        var editor=new FavoriteEditor(value,existing){CaptureStarted=()=>capture(true),CaptureEnded=()=>capture(false)};
        editor.Saved=result=>{Result=result;Complete(true);};editor.Cancelled=()=>Complete(false);Content=editor;
    }
}
