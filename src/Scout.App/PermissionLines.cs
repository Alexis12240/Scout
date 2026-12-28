using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Scout.Core;
namespace Scout;

/// <summary>What each page may do, in Settings: a line for each site, with a switch only for what it asked for.</summary>
/// <param name="dress">What Settings does to every switch.</param>
internal sealed class PermissionLines(Func<IReadOnlyList<PageAnswer>> now,Action<string,PageAsk,bool?> change,Action<CheckBox> dress) : Grid
{
    const double SwitchWidth=78;
    static readonly (PageAsk What,UiString Head)[] Columns=[(PageAsk.Copied,UiStrings.SettingsPermissionCopied),(PageAsk.Notices,UiStrings.SettingsWidgetTells)];
    (string,PageAsk,bool?)[]? shown;

    internal void Refresh()
    {
        var answers=now();
        var wanted=answers.Select(one=>(one.Site,one.What,one.Allowed)).ToArray();
        // The switch that was just pressed already shows it, and keeps the focus.
        if(shown?.SequenceEqual(wanted)==true)return;
        shown=wanted;
        Children.Clear();RowDefinitions.Clear();ColumnDefinitions.Clear();
        // As in WidgetSwitches: with large text the switches go under the name.
        bool under=answers.Count>0&&Glass.TextScale.IsLarge;
        ColumnDefinitions.Add(under?new(){Width=new GridLength(0)}:new());
        if(answers.Count==0)
        {
            var none=new TextBlock{FontSize=12.5,TextWrapping=TextWrapping.Wrap}.UseTheme(TextBlock.ForegroundProperty,"Muted");
            UiText.Bind(none,TextBlock.TextProperty,UiStrings.SettingsPermissionsNone);
            Children.Add(none);
            return;
        }
        RowDefinitions.Add(new(){Height=GridLength.Auto});
        foreach(var (_,text) in Columns)
        {
            ColumnDefinitions.Add(under?new():new(){Width=new GridLength(SwitchWidth)});
            var head=new TextBlock{FontSize=12,TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(2,0,2,4)}.UseTheme(TextBlock.ForegroundProperty,"Muted");
            UiText.Bind(head,TextBlock.TextProperty,text);
            if(!under&&ColumnDefinitions.Count==Columns.Length+1)head.TextAlignment=TextAlignment.Right;
            Put(head,0,ColumnDefinitions.Count-1);
        }
        foreach(var site in answers.GroupBy(one=>one.Site))
        {
            RowDefinitions.Add(new(){MinHeight=50,Height=GridLength.Auto});
            int nameRow=RowDefinitions.Count-1;
            if(under)RowDefinitions.Add(new(){MinHeight=38,Height=GridLength.Auto});
            int row=RowDefinitions.Count-1;
            string domain=WebAddress.Domain(site.Key);
            var name=new TextBlock{Text=domain,FontSize=14.5,TextWrapping=TextWrapping.Wrap}.UseTheme(TextBlock.ForegroundProperty,"Ink");
            // It has no shape at rest, so its words start where the name does.
            var again=new Button{HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(-14,4,0,0)};
            again.SetResourceReference(StyleProperty,"QuietButton");
            UiText.Bind(again,ContentControl.ContentProperty,UiStrings.SettingsPermissionAgain);
            AutomationProperties.SetName(again,UiText.Get(UiStrings.SettingsPermissionAgain)+", "+domain);
            again.Click+=(_,_)=>
            {
                bool keyboard=again.IsKeyboardFocused;
                foreach(var one in site)change(one.Site,one.What,null);
                Refresh();
                // The line is gone, and the keyboard should not go with it.
                if(keyboard)Children.OfType<CheckBox>().FirstOrDefault()?.Focus();
            };
            var named=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,4,8,8),Children={name,again}};
            Put(named,nameRow,0);
            if(under)SetColumnSpan(named,Columns.Length+1);
            for(int column=0;column<Columns.Length;column++)
            {
                var (what,head)=Columns[column];
                if(site.FirstOrDefault(one=>one.What==what) is not {Allowed:{} allowed})continue;
                var check=new CheckBox{IsChecked=allowed,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
                check.SetResourceReference(StyleProperty,"SettingsToggle");
                dress(check);
                // The last column ends where the controls of every other row do.
                if(!under&&column==Columns.Length-1){check.HorizontalAlignment=HorizontalAlignment.Right;check.Margin=new Thickness(0,0,-4,0);}
                AutomationProperties.SetName(check,domain+", "+UiText.Get(head));
                void Set(bool on)
                {
                    int at=Array.FindIndex(shown!,one=>one.Item1==site.Key&&one.Item2==what);
                    if(at>=0)shown![at].Item3=on;
                    change(site.Key,what,on);
                }
                check.Checked+=(_,_)=>Set(true);check.Unchecked+=(_,_)=>Set(false);
                Put(check,row,column+1);
            }
        }
    }

    void Put(UIElement item,int row,int column){SetRow(item,row);SetColumn(item,column);Children.Add(item);}
}
