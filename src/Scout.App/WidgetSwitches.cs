using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Scout.Core;
namespace Scout;

/// <param name="MayTurnOff">Asked before turning it off; false leaves it on.</param>
internal sealed record WidgetSwitch(bool Value,Action<bool> Set,Func<bool>? MayTurnOff=null);
/// <param name="Switches">One for each column, or null where it does not apply. The first one turns the widget on and off,
/// and the others only count while it is on.</param>
internal sealed record WidgetLine(UiString? Name,string Title,params WidgetSwitch?[] Switches)
{
    /// <summary>How its account is, under the name and only while it is on.</summary>
    internal AccountLine? Account{get;init;}
    internal Func<FrameworkElement>? Badge{get;init;}
}

/// <summary>The widgets in Settings: a line for each one, with its switches under the same headings.</summary>
internal sealed class WidgetSwitches : Grid
{
    const double SwitchWidth=78;
    /// <summary>With large text the switches go under the name, which then has the whole line.</summary>
    readonly bool under=Glass.TextScale.IsLarge;
    Action refresh=()=>{};
    /// <summary>The icons and the accounts, which change by themselves.</summary>
    internal void Refresh()=>refresh();

    internal WidgetSwitches(IReadOnlyList<UiString> heads,IReadOnlyList<WidgetLine> lines)
    {
        ColumnDefinitions.Add(under?new(){Width=new GridLength(0)}:new());
        foreach(var _ in heads)ColumnDefinitions.Add(under?new():new(){Width=new GridLength(SwitchWidth)});
        RowDefinitions.Add(new(){Height=GridLength.Auto});
        for(int column=0;column<heads.Count;column++)
        {
            var head=new TextBlock{FontSize=12,TextAlignment=TextAlignment.Center,Margin=new Thickness(2,0,2,4)}.UseTheme(TextBlock.ForegroundProperty,"Muted");
            UiText.Bind(head,TextBlock.TextProperty,heads[column]);
            if(!under&&column==heads.Count-1)head.TextAlignment=TextAlignment.Right;
            Put(head,0,column+1);
        }
        foreach(var line in lines)
        {
            RowDefinitions.Add(new(){MinHeight=38,Height=GridLength.Auto});
            int nameRow=RowDefinitions.Count-1;
            if(under)RowDefinitions.Add(new(){MinHeight=38,Height=GridLength.Auto});
            int row=RowDefinitions.Count-1;
            var name=new TextBlock{Text=line.Title,FontSize=14.5,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,2,8,2)}.UseTheme(TextBlock.ForegroundProperty,"Ink");
            if(line.Name is {} title)UiText.Bind(name,TextBlock.TextProperty,title);
            var named=Named(line,name);
            Put(named.Cell,nameRow,0);
            if(under)SetColumnSpan(named.Cell,heads.Count+1);
            CheckBox? first=null;
            for(int column=0;column<line.Switches.Length;column++)
            {
                if(line.Switches[column] is not {} one)continue;
                var check=Switch(one);
                AutomationProperties.SetLabeledBy(check,name);
                AutomationProperties.SetHelpText(check,UiText.Get(heads[column]));
                AutomationProperties.SetName(check,(line.Name is {} own?UiText.Get(own):line.Title)+", "+UiText.Get(heads[column]));
                // The last column ends where the controls of every other row do.
                if(!under&&column==heads.Count-1){check.HorizontalAlignment=HorizontalAlignment.Right;check.Margin=new Thickness(0,0,-4,0);}
                Put(check,row,column+1);
                if(first is null)
                {
                    first=check;
                    if(named.Account is {} account)
                    {
                        void Show()=>account.Visibility=check.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
                        Show();check.Checked+=(_,_)=>Show();check.Unchecked+=(_,_)=>Show();
                    }
                    continue;
                }
                var main=first;
                void Follow()=>check.IsEnabled=main.IsChecked==true;
                Follow();
                // It asks the switch, not the event: a page the user kept on has already gone back.
                main.Checked+=(_,_)=>Follow();
                main.Unchecked+=(_,_)=>Follow();
            }
        }
    }

    (FrameworkElement Cell,FrameworkElement? Account) Named(WidgetLine line,TextBlock name)
    {
        StackPanel? account=null;
        if(line.Account is {} one)
        {
            one.Act.HorizontalAlignment=HorizontalAlignment.Left;one.Act.Margin=new Thickness(0,8,0,0);one.Refresh();
            account=new StackPanel{Margin=new Thickness(0,0,8,4),Children={one.State,one.Act}};
            refresh+=one.Refresh;
        }
        if(line.Badge is not {} make&&account is null)return(name,null);
        var words=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Children={name}};
        if(account is not null)words.Children.Add(account);
        var cell=new DockPanel{MinHeight=50,Margin=new Thickness(0,4,0,4)};
        if(line.Badge is {} badge)
        {
            var place=new ContentControl{Focusable=false,Content=badge()};
            refresh+=()=>place.Content=badge();
            DockPanel.SetDock(place,Dock.Left);cell.Children.Add(place);
        }
        cell.Children.Add(words);
        return(cell,account);
    }

    static CheckBox Switch(WidgetSwitch one)
    {
        var check=new CheckBox{IsChecked=one.Value,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        check.SetResourceReference(StyleProperty,"SettingsToggle");
        bool back=false;
        check.Checked+=(_,_)=>{if(!back)one.Set(true);};
        check.Unchecked+=(_,_)=>
        {
            if(one.MayTurnOff?.Invoke()==false){back=true;check.IsChecked=true;back=false;return;}
            one.Set(false);
        };
        return check;
    }

    void Put(UIElement item,int row,int column){SetRow(item,row);SetColumn(item,column);Children.Add(item);}
}
