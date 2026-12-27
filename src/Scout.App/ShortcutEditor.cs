using System;

using System.Windows;

using System.Windows.Automation;

using System.Windows.Controls;

using System.Windows.Input;

using Scout.Core;

namespace Scout;



public sealed class ShortcutEditor : Button

{

    internal Action<bool>? Capturing;

    internal Action<uint,uint>? Changed;

    internal bool Listening {get;private set;}

    uint modifiers,key;

    public ShortcutEditor()

    {

        Name="HotkeyCapture";
        SetResourceReference(StyleProperty,"SecondaryButton");
        // It waits for keys, so it looks like a field.
        SetResourceReference(BackgroundProperty,"FieldBrush");SetResourceReference(BorderBrushProperty,"FieldLineBrush");

        HorizontalContentAlignment=HorizontalAlignment.Center;

        Padding=new Thickness(14,6,14,6);

        MinHeight=32;

        Click+=(_,_)=>{if(Listening)Stop();else BeginCapture();};

        LostKeyboardFocus+=(_,_)=>Stop();

        Unloaded+=(_,_)=>Stop();

        PreviewKeyDown+=Record;

    }

    internal void SetValue(uint mods,uint vk)

    {

        modifiers=mods;key=vk;

        // With large text the shortcut fills the line; the row above already says how to change it.
        if(!Listening)Display(Hotkeys.Describe(modifiers,key,UiText.Language)+(Glass.TextScale.IsLarge?"":"   ·   "+UiText.Get(UiStrings.EditShortcut)));

    }

    void Display(string label)

    {

        Content=new TextBlock{Text=label,TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap};

        AutomationProperties.SetName(this,label);

    }

    internal void BeginCapture()

    {

        if(Listening||!IsVisible||(!IsKeyboardFocused&&!Focus()))return;

        Listening=true;

        Display(UiText.Get(UiStrings.CapturePrompt));

        Capturing?.Invoke(true);

    }

    void Stop()

    {

        if(!Listening)return;

        Listening=false;

        Capturing?.Invoke(false);

        SetValue(modifiers,key);

    }

    void Record(object sender,KeyEventArgs e)

    {

        if(!Listening)return;

        var pressed=e.Key==Key.System?e.SystemKey:e.Key;

        if(pressed==Key.Tab){Stop();return;}

        e.Handled=true;

        if(pressed==Key.Escape){Stop();return;}

        if(e.IsRepeat||pressed is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)return;

        uint mods=(uint)Keyboard.Modifiers;

        uint vk=(uint)KeyInterop.VirtualKeyFromKey(pressed);

        if(!Hotkeys.Valid(mods,vk)||!Hotkeys.IsNonWindows(mods))

        {

            Display(UiText.Get(UiStrings.SettingsShortcutInvalid));

            return;

        }

        Stop();

        SetValue(mods,vk);

        Changed?.Invoke(mods,vk);

    }

}

