using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Scout.Core;
namespace Scout;

/// <summary>The invitation to sign in, once, when the setup wizard ends. Nothing in it has to be done.</summary>
internal sealed class ServicesCard : StackPanel
{
    readonly IReadOnlyList<WebWidgetDescriptor> pages;
    readonly Func<WebWidgetDescriptor,BitmapSource?> icon;
    readonly Func<string,WebAccount> state;
    readonly List<(WebWidgetDescriptor Page,ContentControl Badge,AccountLine Line)> rows=[];
    readonly Button leave=new(){Margin=new Thickness(0)};
    readonly TextBlock where=new(){FontSize=12.5,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};

    /// <param name="chosen">Whether these are the ones the user turned on, or all of them because none was.</param>
    internal ServicesCard(IReadOnlyList<WebWidgetDescriptor> pages,bool chosen,Func<WebWidgetDescriptor,BitmapSource?> icon,Func<string,WebAccount> state,Action<WebWidgetDescriptor> enter,Action finished)
    {
        this.pages=pages;this.icon=icon;this.state=state;
        MaxWidth=560;VerticalAlignment=VerticalAlignment.Center;Margin=new Thickness(16,8,16,16);
        var title=new TextBlock{FontSize=20,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap}.UseTheme(TextBlock.ForegroundProperty,"Ink");
        UiText.Bind(title,TextBlock.TextProperty,chosen?UiStrings.ServicesChosen:UiStrings.ServicesAny);
        AutomationProperties.SetHeadingLevel(title,AutomationHeadingLevel.Level1);
        var why=new TextBlock{FontSize=12.5,LineHeight=19,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)}.UseTheme(TextBlock.ForegroundProperty,"Muted");
        UiText.Bind(why,TextBlock.TextProperty,UiStrings.ServicesWhy);
        Children.Add(title);Children.Add(why);

        var list=new StackPanel();
        foreach(var page in pages)
        {
            var line=new AccountLine(page.Title,()=>state(page.Id),()=>enter(page),signOut:false);
            var badge=new ContentControl{Focusable=false};
            var name=new TextBlock{Text=page.Title,FontSize=14.5,FontWeight=FontWeights.Medium,TextWrapping=TextWrapping.Wrap}.UseTheme(TextBlock.ForegroundProperty,"Ink");
            line.Act.MinWidth=112;
            DockPanel.SetDock(badge,Dock.Left);DockPanel.SetDock(line.Act,Dock.Right);
            var row=new DockPanel{MinHeight=56,Children={badge,line.Act,new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,8,12,8),Children={name,line.State}}}};
            if(list.Children.Count>0)list.Children.Add(new Border{Height=1,Background=System.Windows.Media.Brushes.White,Opacity=0.09});
            list.Children.Add(row);
            rows.Add((page,badge,line));
        }
        Children.Add(new Border{Child=list,CornerRadius=new CornerRadius(13),Padding=new Thickness(16,4,16,4),Margin=new Thickness(0,16,0,20)}.UseTheme(Border.BackgroundProperty,"GlassControlFill"));

        where.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        leave.Click+=(_,_)=>finished();
        Children.Add(new DockPanel{Children={leave,where}});
        Refresh();
    }

    internal void Refresh()
    {
        foreach(var (page,badge,line) in rows){badge.Content=PageBadge.Make(page,icon(page));line.Refresh();}
        bool some=pages.Any(page=>state(page.Id) is WebAccount.In or WebAccount.Opened),all=pages.All(page=>state(page.Id) is WebAccount.In or WebAccount.Opened);
        leave.Content=UiText.Get(some?UiStrings.ServicesDone:UiStrings.ServicesLater);
        leave.SetResourceReference(StyleProperty,some?"LargePrimaryButton":"LargeQuietButton");
        // The main action goes on the right; the way out that does nothing, on the left.
        DockPanel.SetDock(leave,some?Dock.Right:Dock.Left);
        where.TextAlignment=some?TextAlignment.Left:TextAlignment.Right;
        where.Margin=some?new Thickness(0,0,16,0):new Thickness(16,0,0,0);
        where.Text=UiText.Get(some&&!all?UiStrings.ServicesRest:UiStrings.ServicesWhere);
    }
}
