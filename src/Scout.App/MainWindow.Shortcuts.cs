using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Scout.Core;

namespace Scout;

/// <summary>
/// The shortcuts of the user, in Scout and in all of Windows. <see cref="ShortcutMap"/> says which keys are whose.
/// While Control is held, the bar shows the key of each icon.
/// </summary>
public partial class MainWindow
{
    ShortcutMap shortcuts=new(null);

    /// <summary>Reads them again and asks Windows for the ones that answer everywhere.</summary>
    /// <returns>The ones that another application already had.</returns>
    IReadOnlyList<string> ApplyShortcuts()
    {
        shortcuts=new(settings.Shortcuts,ShortcutMap.Taken(new(settings.HotkeyModifiers,settings.HotkeyKey),settings.Favorites));
        NameShortcuts();
        return hotkeys.ReplaceShortcuts(shortcuts.Bindings.Where(one=>one.Everywhere&&ShortcutMap.CanBeEverywhere(one.Chord)));
    }

    string Said(string shortcut)=>ShortcutMap.Describe(shortcuts[shortcut].Chord,UiText.Language);

    internal bool Pressed(KeyEventArgs e,string shortcut)=>shortcuts[shortcut].Chord is {IsEmpty:false} chord&&chord==ChordOf(e);
    static KeyChord ChordOf(KeyEventArgs e)=>new((uint)Keyboard.Modifiers,(uint)KeyInterop.VirtualKeyFromKey(ShortcutKeys.PressedKey(e)));

    /// <summary>The icons of the bar say their keys when the pointer stops on them.</summary>
    void NameShortcuts()
    {
        void Name(FrameworkElement button,string shortcut,UiString name)
            =>button.ToolTip=shortcuts[shortcut].Chord.IsEmpty?UiText.Get(name):Said(shortcut)+" · "+UiText.Get(name);
        Name(WidgetsButton,ShortcutMap.Widgets,UiStrings.MenuWidgets);
        ActionsKeyText.Text=Said(ShortcutMap.Actions);ActionsKey.Visibility=ActionsKeyText.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        Name(NowPlayingToggleButton,ShortcutMap.NowPlaying,UiStrings.NowPlayingTitle);
    }

    /// <summary>To talk to Scout and the commands that the user added, with Scout in front.</summary>
    bool TryOwnShortcut(KeyEventArgs e)
    {
        if(shortcuts.Owner(ChordOf(e)) is not {} id||id!=ShortcutMap.Talk&&!ShortcutMap.IsCommand(id))return false;
        e.Handled=true;
        if(!e.IsRepeat)RunShortcut(id).Observe("shortcut");
        return true;
    }

    /// <summary>One that may come from another program, so Scout comes first when it is what the shortcut shows.</summary>
    async Task RunShortcut(string id)
    {
        if(exiting)return;
        bool here=IsVisible&&leaving==0;
        void Come(){if(!here)ShowScout();}
        switch(id)
        {
            case ShortcutMap.Widgets:
                Come();actionPanel?.Close();
                if(here||widgetsPanel is null)await ToggleWidgets();
                return;
            case ShortcutMap.NowPlaying:
                Come();
                if(here||!NowPlayingStrip.IsExpanded)ToggleNowPlaying();
                return;
            case ShortcutMap.Talk:
                // Without the bar, a small capsule listens. The same keys again end it, wherever it is.
                if(!here&&!IsDictationActive){StartTalk();WatchTalkKeys();return;}
                if(here){actionPanel?.Close();CloseInternalPage();}
                Dictate_Click(this,new RoutedEventArgs());
                WatchTalkKeys();
                return;
        }
        if(!ShortcutMap.IsCommand(id))return;
        if(ShortcutCommands.Rest(id)==ShortcutCommands.Timer)
        {
            Come();CloseInternalPage();
            QueryBox.Text=UiText.Get(UiStrings.ShortcutTimer).ToLowerInvariant()+" ";QueryBox.CaretIndex=QueryBox.Text.Length;QueryBox.Focus();
        }
        else if(ShortcutCommands.Order(id) is {} order)
        {
            if(order.Page is null)return;
            Come();await RunWidgetOrder(order);
        }
        else if(ShortcutCommands.Command(id) is {} command)
        {
            var target=Native.Capture();if(Native.ValidExternal(target))previous=target;
            await ExecuteItem(new ResultItem(new(command.Title,"cmd:"+command.Id,command.Category,command.Detail,HitKinds.Command),ResultGroups.Pinned,command));
        }
    }

    // Half a second: whoever already knows the keys never sees them.
    static readonly TimeSpan KeyHintDelay=TimeSpan.FromMilliseconds(500);
    DispatcherTimer? keyHintTimer;
    Canvas? keyHints;

    /// <summary>Control alone and still. With any other key it was a shortcut, and the labels are not needed.</summary>
    void WatchKeyHints(KeyEventArgs e)
    {
        if(ShortcutKeys.PressedKey(e) is not (Key.LeftCtrl or Key.RightCtrl)||Keyboard.Modifiers!=ModifierKeys.Control){HideKeyHints();return;}
        if(e.IsRepeat||internalPageOpen||webVisible)return;
        if(keyHintTimer is null)
        {
            keyHintTimer=new(DispatcherPriority.Input){Interval=KeyHintDelay};
            keyHintTimer.Tick+=(_,_)=>{keyHintTimer.Stop();if(Keyboard.Modifiers==ModifierKeys.Control)ShowKeyHints();};
            PreviewKeyUp+=(_,_)=>HideKeyHints();
            PreviewMouseDown+=(_,_)=>HideKeyHints();
            Deactivated+=(_,_)=>HideKeyHints();
        }
        keyHintTimer.Stop();keyHintTimer.Start();
    }

    void ShowKeyHints()
    {
        if(exiting||!IsVisible||leaving!=0||internalPageOpen||webVisible)return;
        if(keyHints is null)
        {
            keyHints=new Canvas{IsHitTestVisible=false};
            Grid.SetColumnSpan(keyHints,HeaderDragRegion.ColumnDefinitions.Count);
            HeaderDragRegion.Children.Add(keyHints);
        }
        keyHints.Children.Clear();
        double last=double.NegativeInfinity;
        foreach(var (button,text) in new (FrameworkElement,string)[]
        {
            (NowPlayingToggleButton,Short(ShortcutMap.NowPlaying)),(WidgetsButton,Short(ShortcutMap.Widgets)),(DictateButton,Short(ShortcutMap.Talk)),
            (SettingsButton,Short(ShortcutMap.Preferences)),(CloseLauncher,"Esc")
        })
        {
            if(text.Length==0||!button.IsVisible)continue;
            var cap=new Border
            {
                CornerRadius=new CornerRadius(5),Padding=new Thickness(4,0,4,1),MinWidth=16,
                Child=new TextBlock{Text=text,FontSize=12,TextAlignment=TextAlignment.Center}.UseTheme(TextBlock.ForegroundProperty,"Ink")
            };
            cap.SetResourceReference(Border.BackgroundProperty,"ButtonFill");
            cap.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            var size=cap.DesiredSize;
            var under=button.TranslatePoint(new Point(button.ActualWidth/2,button.ActualHeight),HeaderDragRegion);
            // They never touch each other, nor go out of the bar.
            double left=Math.Max(last+3,under.X-size.Width/2);
            last=left+size.Width;
            Canvas.SetLeft(cap,left);Canvas.SetTop(cap,Math.Min(under.Y,HeaderDragRegion.ActualHeight-size.Height-3));
            keyHints.Children.Add(cap);
        }
        keyHints.Visibility=Visibility.Visible;
        keyHints.BeginAnimation(OpacityProperty,Glass.Motion.Fade(1,0));

        // Control is already down, so only the rest is said.
        string Short(string shortcut)
        {
            var chord=shortcuts[shortcut].Chord;
            return chord.IsEmpty?"":ShortcutMap.Describe((chord.Modifiers&Hotkeys.Control)!=0?chord with{Modifiers=chord.Modifiers&~Hotkeys.Control}:chord,UiText.Language)
                .Replace(ScoutLocalization.Text(UiStrings.ShortcutShiftKey,UiText.Language)+" ","⇧").Replace(ScoutLocalization.Text(UiStrings.HotkeySpace,UiText.Language),"␣");
        }
    }

    void HideKeyHints()
    {
        keyHintTimer?.Stop();
        if(keyHints is {Visibility:Visibility.Visible} shown){shown.Visibility=Visibility.Collapsed;shown.BeginAnimation(OpacityProperty,null);}
    }
}
