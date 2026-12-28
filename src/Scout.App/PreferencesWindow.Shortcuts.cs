using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Scout.Core;
namespace Scout;

/// <summary>The shortcuts in Settings: a line for each one, which is pressed to change its keys, and the commands that the user adds.</summary>
internal sealed partial class PreferencesWindow
{
    internal ShortcutMap Shortcuts=new(null);
    ShortcutMap shortcutsBefore=new(null);
    List<Favorite> shortcutFavorites=[];
    readonly Dictionary<string,ShortcutLine> shortcutLines=new(StringComparer.Ordinal);
    ShortcutKeys? openingKeys;
    TextBlock? openingNote;
    readonly StackPanel myCommands=new();

    /// <summary>What is said under a shortcut, and the way out of it.</summary>
    sealed record ShortcutLine(ShortcutKeys Keys,Button? Where,TextBlock Note,WrapPanel Ways);

    KeyChord Opening=>new(Modifiers,VirtualKey);
    IEnumerable<KeyChord> TakenChords()=>ShortcutMap.Taken(Opening,shortcutFavorites);

    void ReadShortcuts(ScoutSettings settings)
    {
        shortcutFavorites=settings.Favorites;
        Shortcuts=new(settings.Shortcuts,TakenChords());
        shortcutsBefore=new(settings.Shortcuts,TakenChords());
    }

    void AddOpeningRow()
    {
        openingNote=Note();
        openingKeys=new(()=>UiText.Get(UiStrings.SettingsShortcut),Opening,mayBeEmpty:false){Name="HotkeyCapture",Capturing=Capture};
        openingKeys.Pressed=chord=>
        {
            openingNote.Visibility=Visibility.Collapsed;
            if(chord==Opening)return;
            string? trouble=!ShortcutMap.CanBeEverywhere(chord)?UiText.Get(UiStrings.SettingsShortcutInvalid):Belongs(chord,null);
            if(trouble is not null){Say(openingNote,trouble);return;}
            Modifiers=chord.Modifiers;VirtualKey=chord.Key;openingKeys.Chord=chord;
            MarkChanged();
        };
        Row(PreferenceSection.Shortcuts,UiStrings.SettingsShortcut,UiStrings.SettingsShortcutHint,"material:sliders",new WrapPanel{Children={openingKeys}},"teclado acceso rapido personalizado cambiar hotkey",openingNote);
    }

    void AddShortcutRows()
    {
        void Line(ShortcutAction action,UiString hint,string aliases="")
        {
            var line=MakeLine(action.Id,()=>UiText.Get(action.Name),action.CanBeEverywhere);
            Row(PreferenceSection.Shortcuts,action.Name,hint,"material:keyboard",Side(line),"atajo tecla teclado shortcut key "+aliases,line.Note);
            ((Panel)line.Note.Parent).Children.Add(line.Ways);
            AutomationProperties.SetName(line.Keys,UiText.Get(action.Name)+", "+ShortcutMap.Describe(line.Keys.Chord,UiText.Language));
        }
        Line(ShortcutMap.TalkAction,UiStrings.ShortcutTalkHint,"voz dictado microfono hey scout voice dictate");
        foreach(var action in ShortcutMap.InScout)Line(action,action.Id switch
        {
            ShortcutMap.Preferences=>UiStrings.ShortcutSettingsHint,
            ShortcutMap.Actions=>UiStrings.ShortcutActionsHint,
            _=>UiStrings.ShortcutToggleHint
        },action.Id==ShortcutMap.NowPlaying?"musica reproductor cancion music player":"");
        // Choosing one adds it. The first is only the name of the list.
        var add=new ComboBox{Name="ShortcutAdd",MinWidth=190,HorizontalAlignment=HorizontalAlignment.Right,VerticalContentAlignment=VerticalAlignment.Center,Margin=new Thickness(0,8,0,0)};
        void Offer()
        {
            AutomationProperties.SetName(add,UiText.Get(UiStrings.ShortcutAdd));
            add.Items.Clear();
            add.Items.Add(new ComboBoxItem{Content=UiText.Get(UiStrings.ShortcutAdd)});
            foreach(string id in ShortcutCommands.Offered(EnabledWebWidgets).Where(id=>Shortcuts.Commands.All(one=>one.Id!=id)))
                add.Items.Add(new ComboBoxItem{Content=ShortcutCommands.Title(id),Tag=id});
            add.SelectedIndex=0;add.IsEnabled=add.Items.Count>1;
        }
        refreshShortcutOffer=Offer;Offer();
        // With the list closed the arrows would add whatever they passed over.
        add.PreviewKeyDown+=(_,e)=>
        {
            if(add.IsDropDownOpen||e.Key is not (Key.Down or Key.Up or Key.Enter or Key.Space))return;
            e.Handled=true;add.IsDropDownOpen=true;
        };
        add.PreviewMouseWheel+=(_,e)=>{if(!add.IsDropDownOpen)e.Handled=true;};
        add.PreviewTextInput+=(_,e)=>{if(!add.IsDropDownOpen)e.Handled=true;};
        add.DropDownOpened+=(_,_)=>Offer();
        add.DropDownClosed+=(_,_)=>{if((add.SelectedItem as ComboBoxItem)?.Tag is string id)AddMine(id);};
        DrawMine();
        var mine=new StackPanel{Children={myCommands,add}};
        Row(PreferenceSection.Shortcuts,UiStrings.ShortcutMine,UiStrings.ShortcutMineHint,"material:keyboard",mine,"atajo comando agregar whatsapp spotify temporizador captura command add");
        foreach(var action in ShortcutMap.OnResult)Line(action,action.Id switch
        {
            ShortcutMap.Preview=>UiStrings.ShortcutPreviewHint,
            ShortcutMap.Reveal=>UiStrings.ShortcutRevealHint,
            ShortcutMap.CopyPath=>UiStrings.ShortcutCopyHint,
            ShortcutMap.Information=>UiStrings.ShortcutInformationHint,
            _=>UiStrings.ShortcutElevateHint
        });
        var restore=new Button{MinWidth=112};UiText.Bind(restore,ContentControl.ContentProperty,UiStrings.ShortcutRestoreAction);
        restore.Click+=(_,_)=>{Shortcuts=Shortcuts.Restored(TakenChords());shortcutsBefore=new(null,TakenChords());HideShortcutNotes();ShowShortcuts();MarkChanged();};
        Row(PreferenceSection.Shortcuts,UiStrings.ShortcutRestore,UiStrings.ShortcutRestoreHint,"material:refresh",restore,"restablecer fabrica reset default");
    }
    Action? refreshShortcutOffer;

    void AddMine(string id)
    {
        Shortcuts.Set(id,default);
        DrawMine();refreshShortcutOffer?.Invoke();
        MarkChanged();
        // Without keys it does nothing yet, so it asks for them right away.
        Dispatcher.BeginInvoke(new Action(()=>{if(shortcutLines.TryGetValue(id,out var line))line.Keys.Listen();}),System.Windows.Threading.DispatcherPriority.Input);
    }

    static TextBlock Note()=>new(){FontSize=12.5,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0),Visibility=Visibility.Collapsed};
    static void Say(TextBlock note,string text)
    {
        note.Text=text;note.Visibility=Visibility.Visible;note.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
        AutomationProperties.SetLiveSetting(note,AutomationLiveSetting.Polite);
        System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(note)?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }
    void Capture(bool on){if(on)CaptureStarted?.Invoke();else CaptureEnded?.Invoke();}

    ShortcutLine MakeLine(string id,Func<string> title,bool everywhere)
    {
        var keys=new ShortcutKeys(title,Shortcuts[id].Chord){Capturing=Capture};
        Button? where=null;
        if(everywhere)
        {
            where=new Button{MinHeight=32,MinWidth=112,FontSize=12.5,Padding=new Thickness(10,3,10,3),Margin=new Thickness(0,0,8,0)};
            where.SetResourceReference(StyleProperty,"QuietButton");
            where.Click+=(_,_)=>ChangeWhere(id);
        }
        var line=new ShortcutLine(keys,where,Note(),new WrapPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,6,0,0)});
        shortcutLines[id]=line;
        keys.Pressed=chord=>Assign(id,chord);
        ShowLine(id);
        return line;
    }
    static FrameworkElement Side(ShortcutLine line)
    {
        var side=new WrapPanel();
        if(line.Where is not null)side.Children.Add(line.Where);
        side.Children.Add(line.Keys);
        return side;
    }

    void DrawMine()
    {
        myCommands.Children.Clear();
        foreach(string gone in shortcutLines.Keys.Where(ShortcutMap.IsCommand).ToList())shortcutLines.Remove(gone);
        foreach(var one in Shortcuts.Commands.ToList())
        {
            string id=one.Id,title=ShortcutCommands.Title(id);
            var line=MakeLine(id,()=>title,true);
            var name=new TextBlock{Text=title,FontSize=14.5,TextWrapping=TextWrapping.Wrap}.UseTheme(TextBlock.ForegroundProperty,"Ink");
            var remove=new Button{Style=(Style)FindResource("IconButton"),Margin=new Thickness(4,0,0,0),VerticalAlignment=VerticalAlignment.Center,
                Content=FindResource("CloseMaterialIcon"),ContentTemplate=(DataTemplate)FindResource("MaterialSymbolIconTemplate"),ToolTip=UiText.Get(UiStrings.ShortcutRemove,title)};
            AutomationProperties.SetName(remove,UiText.Get(UiStrings.ShortcutRemove,title));
            remove.Click+=(_,_)=>{Shortcuts.Remove(id);DrawMine();refreshShortcutOffer?.Invoke();MarkChanged();};
            var side=(WrapPanel)Side(line);side.Children.Add(remove);side.VerticalAlignment=VerticalAlignment.Center;
            var words=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,12,0),Children={name,line.Note,line.Ways}};
            var row=new Grid{MinHeight=44};
            if(Glass.TextScale.IsLarge){row.RowDefinitions.Add(new(){Height=GridLength.Auto});row.RowDefinitions.Add(new(){Height=GridLength.Auto});Grid.SetRow(side,1);side.HorizontalAlignment=HorizontalAlignment.Right;}
            else{row.ColumnDefinitions.Add(new());row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});Grid.SetColumn(side,1);}
            row.Children.Add(words);row.Children.Add(side);
            myCommands.Children.Add(row);
        }
    }

    void ShowLine(string id)
    {
        if(!shortcutLines.TryGetValue(id,out var line))return;
        var one=Shortcuts[id];
        line.Keys.Chord=one.Chord;
        if(line.Where is null)return;
        line.Where.Content=UiText.Get(one.Everywhere?UiStrings.ShortcutEverywhere:UiStrings.ShortcutOnlyInScout);
        line.Where.SetResourceReference(ForegroundProperty,one.Everywhere?"Ink":"Muted");
    }
    void ShowShortcuts(){foreach(string id in shortcutLines.Keys.ToList())ShowLine(id);}
    void HideShortcutNotes(){foreach(var line in shortcutLines.Values){line.Note.Visibility=line.Ways.Visibility=Visibility.Collapsed;line.Ways.Children.Clear();}}
    void RefreshShortcutLanguage(){if(openingKeys is not null)openingKeys.Chord=Opening;ShowShortcuts();DrawMine();refreshShortcutOffer?.Invoke();}

    string NameOf(string id)=>ShortcutMap.Find(id) is {} action?UiText.Get(action.Name):ShortcutCommands.Title(id);
    static string Said(KeyChord chord)=>ShortcutMap.Describe(chord,UiText.Language);

    /// <summary>Who has these keys already, said, or null. The shortcuts of this page can be swapped; the rest cannot.</summary>
    string? Belongs(KeyChord chord,string? except)
    {
        if(Shortcuts.Owner(chord,except) is {} other)return UiText.Get(UiStrings.ShortcutTaken,Said(chord),NameOf(other));
        if(except is not null&&chord==Opening)return UiText.Get(UiStrings.ShortcutTaken,Said(chord),UiText.Get(UiStrings.SettingsShortcut));
        return shortcutFavorites.FirstOrDefault(one=>one.Key!=0&&new KeyChord(one.Modifiers,one.Key)==chord) is {} favorite?UiText.Get(UiStrings.ShortcutTakenFavorite,Said(chord),favorite.Title):null;
    }

    void Assign(string id,KeyChord chord)
    {
        HideShortcutNotes();
        if(!shortcutLines.TryGetValue(id,out var line))return;
        if(chord==Shortcuts[id].Chord)return;
        if(!chord.IsEmpty)
        {
            string? trouble=ShortcutMap.Check(chord) switch
            {
                ShortcutProblem.Writes=>UiText.Get(UiStrings.ShortcutWrites),
                ShortcutProblem.Reserved=>UiText.Get(UiStrings.ShortcutReserved,Said(chord)),
                ShortcutProblem.WritesSymbols=>UiText.Get(UiStrings.ShortcutWritesSymbols),
                ShortcutProblem.Unsupported=>UiText.Get(UiStrings.ShortcutUnsupported),
                _=>Belongs(chord,id)
            };
            if(trouble is not null)
            {
                Say(line.Note,trouble);
                if(ShortcutMap.Check(chord)==ShortcutProblem.None&&Shortcuts.Owner(chord,id) is {} other)OfferSwap(line,id,other);
                return;
            }
        }
        bool was=Shortcuts[id].Everywhere;
        Shortcuts.Set(id,chord);
        Settled(id,line,was);
    }

    void OfferSwap(ShortcutLine line,string id,string other)
    {
        var swap=new Button{Content=UiText.Get(UiStrings.ShortcutSwap),MinHeight=32,Padding=new Thickness(12,3,12,3),Margin=new Thickness(0,0,4,4)};
        var cancel=new Button{Content=UiText.Get(UiStrings.Cancel),MinHeight=32,Padding=new Thickness(12,3,12,3),Margin=new Thickness(0,0,0,4)};cancel.SetResourceReference(StyleProperty,"QuietButton");
        swap.Click+=(_,_)=>{bool was=Shortcuts[id].Everywhere;HideShortcutNotes();Shortcuts.Swap(id,other);ShowLine(other);Settled(id,line,was);line.Keys.Focus();};
        cancel.Click+=(_,_)=>{HideShortcutNotes();line.Keys.Focus();};
        line.Ways.Children.Add(swap);line.Ways.Children.Add(cancel);line.Ways.Visibility=Visibility.Visible;
    }

    void ChangeWhere(string id)
    {
        HideShortcutNotes();
        var one=Shortcuts[id];
        if(!one.Everywhere&&!one.Chord.IsEmpty&&!ShortcutMap.CanBeEverywhere(one.Chord)){Say(shortcutLines[id].Note,UiText.Get(UiStrings.ShortcutNotEverywhere));return;}
        Shortcuts.SetEverywhere(id,!one.Everywhere);
        Settled(id,shortcutLines[id],one.Everywhere);
    }

    void Settled(string id,ShortcutLine line,bool was)
    {
        ShowLine(id);
        var one=Shortcuts[id];
        if(was&&!one.Everywhere&&!one.Chord.IsEmpty&&!ShortcutMap.CanBeEverywhere(one.Chord))Say(line.Note,UiText.Get(UiStrings.ShortcutNotEverywhere));
        else if(one.Everywhere&&ShortcutMap.TakesFromOthers(one.Chord))Say(line.Note,UiText.Get(UiStrings.ShortcutTakesFromOthers,Said(one.Chord)));
        MarkChanged();
    }

    /// <summary>Another application had them first. With Scout open they still answer.</summary>
    internal void ShowBusyShortcuts(IEnumerable<string> ids)
    {
        foreach(string id in ids)
            if(shortcutLines.TryGetValue(id,out var line))Say(line.Note,UiText.Get(UiStrings.ShortcutBusy,Said(Shortcuts[id].Chord)));
    }
}
