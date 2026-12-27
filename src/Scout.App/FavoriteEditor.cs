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
        var panel=new StackPanel{Margin=new Thickness(10),MaxWidth=560};Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        TextBox Field(UiString label,string text){panel.Children.Add(new TextBlock{Text=UiText.Get(label),FontSize=12.5,Margin=new Thickness(0,12,0,4)}.UseTheme(TextBlock.ForegroundProperty,"Muted"));var box=new TextBox{Text=text};System.Windows.Automation.AutomationProperties.SetName(box,UiText.Get(label));panel.Children.Add(box);return box;}
        var title=Field(UiStrings.Name,value.Title);var alias=Field(UiStrings.AliasOptional,value.Alias);var hotkey=Field(UiStrings.GlobalShortcutOptional,value.Key==0?UiText.Get(UiStrings.NoShortcut):Hotkeys.Describe(value.Modifiers,value.Key,UiText.Language));hotkey.IsReadOnly=true;
        uint mods=value.Modifiers,key=value.Key;
        hotkey.GotKeyboardFocus+=(_,_)=>CaptureStarted?.Invoke();hotkey.LostKeyboardFocus+=(_,_)=>CaptureEnded?.Invoke();
        hotkey.PreviewKeyDown+=(_,e)=>
        {
            var k=e.Key==Key.System?e.SystemKey:e.Key;if(k==Key.Escape)return;e.Handled=true;
            if(k is Key.Back or Key.Delete){mods=key=0;hotkey.Text=UiText.Get(UiStrings.NoShortcut);return;}
            uint m=0;if(Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))m|=1;if(Keyboard.Modifiers.HasFlag(ModifierKeys.Control))m|=2;if(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))m|=4;if(Keyboard.Modifiers.HasFlag(ModifierKeys.Windows))m|=8;
            uint vk=(uint)KeyInterop.VirtualKeyFromKey(k);if(Hotkeys.Valid(m,vk)){mods=m;key=vk;hotkey.Text=Hotkeys.Describe(m,vk,UiText.Language);}
        };
        panel.Children.Add(new TextBlock{Text=UiText.Get(UiStrings.ClearShortcutBackspaceDelete),FontSize=12.5,Margin=new Thickness(0,6,0,0)}.UseTheme(TextBlock.ForegroundProperty,"Muted"));
        panel.Children.Add(new TextBlock{Text=PageRow.ShortPath.Of(value.Target,72),FontSize=12.5,ToolTip=value.Target,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,12,0,0)}.UseTheme(TextBlock.ForegroundProperty,"Muted"));
        var error=new TextBlock{TextWrapping=TextWrapping.Wrap}.UseTheme(TextBlock.ForegroundProperty,"WarningBrush");panel.Children.Add(error);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,28,0,0)};panel.Children.Add(buttons);
        var cancel=new Button{Content=UiText.Get(UiStrings.WindowBack),Margin=new Thickness(0,0,8,0)};cancel.SetResourceReference(StyleProperty,"QuietButton");cancel.Click+=(_,_)=>Cancelled?.Invoke();buttons.Children.Add(cancel);
        var save=new Button{Content=UiText.Get(UiStrings.SaveFavorite),Margin=new Thickness(0)};save.SetResourceReference(StyleProperty,"PrimaryButton");buttons.Children.Add(save);
        save.Click+=(_,_)=>{try{var candidate=value with{Title=title.Text.Trim(),Alias=alias.Text.Trim(),Modifiers=mods,Key=key};FavoriteRules.Validate(candidate,existing);Saved?.Invoke(candidate);}catch(Exception ex){error.Text=ex.Message;}};
        Loaded+=(_,_)=>title.Focus();
    }
}
internal sealed class FavoriteEditorPage : InternalPageWindow
{
    internal Favorite? Result;
    internal FavoriteEditorPage(Favorite value,IEnumerable<Favorite> existing,Action<bool> capture)
    {
        Title=UiText.Get(UiStrings.ScoutEditFavorite);
        var editor=new FavoriteEditor(value,existing){CaptureStarted=()=>capture(true),CaptureEnded=()=>capture(false)};
        editor.Saved=result=>{Result=result;Complete(true);};editor.Cancelled=()=>Complete(false);Content=editor;
    }
}
