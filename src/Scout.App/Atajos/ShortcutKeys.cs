using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Scout.Core;
namespace Scout;

/// <summary>The keys of one shortcut, each one with its label. It is pressed to change them, and then it takes the next ones.</summary>
internal sealed class ShortcutKeys : Button
{
    /// <summary>While it listens, the keys of Scout are free so any of them can be chosen.</summary>
    internal Action<bool>? Capturing;
    /// <summary>What was pressed, still without checking it. Empty when the user took the shortcut away.</summary>
    internal Action<KeyChord>? Pressed;
    internal bool Listening{get;private set;}
    readonly bool mayBeEmpty;
    readonly Func<string> title;
    KeyChord chord;

    /// <param name="title">What the keys do, for the screen reader.</param>
    internal ShortcutKeys(Func<string> title,KeyChord chord,bool mayBeEmpty=true)
    {
        this.title=title;this.mayBeEmpty=mayBeEmpty;this.chord=chord;
        SetResourceReference(StyleProperty,"QuietButton");
        MinHeight=32;MinWidth=92;Padding=new Thickness(6,3,6,3);Margin=new Thickness(0);
        HorizontalContentAlignment=HorizontalAlignment.Center;
        Click+=(_,_)=>{if(Listening)Stop();else Listen();};
        LostKeyboardFocus+=(_,_)=>Stop();
        Unloaded+=(_,_)=>Stop();
        PreviewKeyDown+=Take;
        Draw();
    }

    internal KeyChord Chord{get=>chord;set{chord=value;Draw();}}

    internal void Listen()
    {
        if(Listening||!IsVisible||!IsKeyboardFocused&&!Focus())return;
        Listening=true;
        Draw();
        Capturing?.Invoke(true);
    }

    void Stop()
    {
        if(!Listening)return;
        Listening=false;
        Capturing?.Invoke(false);
        Draw();
    }

    void Take(object sender,KeyEventArgs e)
    {
        if(!Listening)return;
        var key=PressedKey(e);
        if(key==Key.Tab){Stop();return;}
        e.Handled=true;
        if(key==Key.Escape){Stop();return;}
        if(e.IsRepeat||IsModifier(key))return;
        var now=new KeyChord((uint)Keyboard.Modifiers,(uint)KeyInterop.VirtualKeyFromKey(key));
        if(now.Modifiers==0&&key is Key.Back or Key.Delete)
        {
            if(!mayBeEmpty)return;
            now=default;
        }
        // First the keys of Scout come back, and then the change replaces them.
        Stop();
        Pressed?.Invoke(now);
    }

    /// <summary>With Alt, Windows gives the key in another place.</summary>
    internal static Key PressedKey(KeyEventArgs e)=>e.Key==Key.System?e.SystemKey:e.Key;
    internal static bool IsModifier(Key key)=>key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;

    void Draw()
    {
        SetResourceReference(BackgroundProperty,Listening?"ButtonFill":"ButtonLabelFill");
        var caps=ShortcutMap.Caps(chord,UiText.Language);
        string said=Listening?UiText.Get(UiStrings.ShortcutPress):caps.Count==0?UiText.Get(UiStrings.ShortcutNone):string.Join(" ",caps);
        AutomationProperties.SetName(this,title()+", "+said);
        if(Listening||caps.Count==0)
        {
            Content=new TextBlock{Text=said,FontSize=12.5,TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center}.UseTheme(TextBlock.ForegroundProperty,Listening?"Ink":"Muted");
            return;
        }
        var row=new StackPanel{Orientation=Orientation.Horizontal};
        foreach(string cap in caps)row.Children.Add(Cap(cap,row.Children.Count>0));
        Content=row;
    }

    /// <summary>The label of one key: white at 10 %, apart from the text.</summary>
    internal static Border Cap(string text,bool after=false)
    {
        var cap=new Border
        {
            CornerRadius=new CornerRadius(6),Padding=new Thickness(7,2,7,2),MinWidth=22,Margin=new Thickness(after?4:0,0,0,0),
            Child=new TextBlock{Text=text,FontSize=12,TextAlignment=TextAlignment.Center}.UseTheme(TextBlock.ForegroundProperty,"Ink")
        };
        cap.SetResourceReference(Border.BackgroundProperty,"ButtonLabelFill");
        return cap;
    }
}
