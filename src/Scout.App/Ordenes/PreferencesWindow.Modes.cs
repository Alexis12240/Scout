using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Scout.Core;
namespace Scout;

/// <summary>The modes in Settings: a name and, below it, what it does, written as it would be asked for. Under them, what Scout understood.</summary>
internal sealed partial class PreferencesWindow
{
    /// <summary>Whether an application with that name can be opened.</summary>
    internal static Func<string,bool> CanOpen=_=>true;
    internal List<OrderMode> Modes=[];
    readonly StackPanel modeRows=new();
    Button? addMode;

    void ReadModes(ScoutSettings settings)=>Modes=[..settings.Modes.Select(mode=>new OrderMode{Name=mode.Name,Does=mode.Does})];
    /// <summary>Without a name or anything to do it was never finished.</summary>
    List<OrderMode> KeptModes()=>[..Modes.Where(mode=>mode.Name.Trim().Length>0||mode.Does.Trim().Length>0).Select(mode=>new OrderMode{Name=mode.Name.Trim(),Does=mode.Does.Trim()})];

    void AddModeRows()
    {
        addMode=new Button{Name="ModeAdd",MinWidth=150,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
        UiText.Bind(addMode,ContentControl.ContentProperty,UiStrings.ModeAdd);
        addMode.Click+=(_,_)=>
        {
            // The first ones come already written, to be changed.
            bool study=Modes.Count==0,sleep=Modes.Count==1;
            Modes.Add(new(){Name=study?UiText.Get(UiStrings.ModeStudy):sleep?UiText.Get(UiStrings.ModeSleep):"",Does=study?UiText.Get(UiStrings.ModeStudyDoes):sleep?UiText.Get(UiStrings.ModeSleepDoes):""});
            DrawModes();MarkChanged();
            if(((Panel)modeRows.Children[^1]).Children.OfType<Grid>().FirstOrDefault()?.Children.OfType<TextBox>().FirstOrDefault() is {} name){name.Focus();name.SelectAll();}
        };
        DrawModes();
        Row(PreferenceSection.Voice,UiStrings.SettingsModes,UiStrings.SettingsModesHint,"material:sparkles",new StackPanel{Children={modeRows,addMode}},"modo rutina ordenes comandos estudio dormir trabajo routine orders mode study sleep");
    }

    void DrawModes()
    {
        modeRows.Children.Clear();
        foreach(var mode in Modes.ToList())
        {
            var note=Note();
            var name=new TextBox{Text=mode.Name,MinHeight=36,MaxLength=OrderModes.LongestName,VerticalContentAlignment=VerticalAlignment.Center};
            var does=new TextBox{Text=mode.Does,MinHeight=36,MaxLength=OrderPlan.Longest,TextWrapping=TextWrapping.Wrap,VerticalContentAlignment=VerticalAlignment.Center,Margin=new Thickness(0,6,0,0)};
            AutomationProperties.SetName(name,UiText.Get(UiStrings.ModeName));AutomationProperties.SetName(does,UiText.Get(UiStrings.ModeDoes));
            name.ToolTip=UiText.Get(UiStrings.ModeName);does.ToolTip=UiText.Get(UiStrings.ModeDoes);
            var remove=new Button{Style=(Style)FindResource("IconButton"),Margin=new Thickness(4,0,0,0),VerticalAlignment=VerticalAlignment.Center,
                Content=FindResource("CloseMaterialIcon"),ContentTemplate=(DataTemplate)FindResource("MaterialSymbolIconTemplate")};
            void Tell()
            {
                string removes=UiText.Get(UiStrings.ShortcutRemove,mode.Name);
                remove.ToolTip=removes;AutomationProperties.SetName(remove,removes);
                note.Text=Understood(mode);
                note.Visibility=note.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
            }
            note.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
            name.TextChanged+=(_,_)=>{mode.Name=name.Text;Tell();MarkChanged();};
            does.TextChanged+=(_,_)=>{mode.Does=does.Text;Tell();MarkChanged();};
            remove.Click+=(_,_)=>{Modes.Remove(mode);DrawModes();MarkChanged();addMode!.Focus();};
            var top=new Grid();top.ColumnDefinitions.Add(new());top.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            Grid.SetColumn(remove,1);top.Children.Add(name);top.Children.Add(remove);
            Tell();
            modeRows.Children.Add(new StackPanel{Margin=new Thickness(0,0,0,14),Children={top,does,note}});
        }
        if(addMode is not null)addMode.IsEnabled=Modes.Count<OrderModes.Most;
    }

    /// <summary>What it will do, or the part that is not an order.</summary>
    static string Understood(OrderMode mode)
    {
        if(mode.Does.Trim().Length==0)return "";
        var plan=new OrderPlan(CanOpen);
        if(OrderModes.Steps(mode,plan) is {} steps)return UiText.Get(UiStrings.ModeUnderstood,string.Join(" · ",steps));
        return UiText.Get(UiStrings.ModeNotUnderstood,plan.Unknown(OrderModes.Lines(mode.Does)));
    }
}
