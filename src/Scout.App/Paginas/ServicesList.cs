using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Scout.Core;
namespace Scout;

/// <summary>The web pages in the last step of the wizard, each one with its session and the button to sign in. Nothing in
/// it has to be done.</summary>
internal sealed class ServicesList : StackPanel
{
    readonly Func<WebWidgetDescriptor,BitmapSource?> icon;
    readonly List<(WebWidgetDescriptor Page,ContentControl Badge,AccountLine Line)> rows=[];

    internal ServicesList(IReadOnlyList<WebWidgetDescriptor> pages,Func<WebWidgetDescriptor,BitmapSource?> icon,Func<string,WebAccount> state,Action<WebWidgetDescriptor> enter)
    {
        this.icon=icon;
        var list=new StackPanel();
        foreach(var page in pages)
        {
            var line=new AccountLine(page.Title,()=>state(page.Id),()=>enter(page),signOut:false);
            var badge=new ContentControl{Focusable=false};
            var name=new TextBlock{Text=page.Title,FontSize=14.5,FontWeight=FontWeights.Medium,TextWrapping=TextWrapping.Wrap}.UseTheme(TextBlock.ForegroundProperty,"Ink");
            line.Act.MinWidth=112;
            DockPanel.SetDock(badge,Dock.Left);DockPanel.SetDock(line.Act,Dock.Right);
            var row=new DockPanel{MinHeight=48,Children={badge,line.Act,new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,4,12,4),Children={name,line.State}}}};
            if(list.Children.Count>0)list.Children.Add(new Border{Height=1,Background=System.Windows.Media.Brushes.White,Opacity=0.09});
            list.Children.Add(row);
            rows.Add((page,badge,line));
        }
        Children.Add(new Border{Child=list,CornerRadius=new CornerRadius(13),Padding=new Thickness(16,4,16,4)}.UseTheme(Border.BackgroundProperty,"GlassControlFill"));
        var where=new TextBlock{FontSize=12.5,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)}.UseTheme(TextBlock.ForegroundProperty,"Muted");
        UiText.Bind(where,TextBlock.TextProperty,UiStrings.ServicesWhere);
        Children.Add(where);
        Refresh();
    }

    internal void Refresh()
    {
        foreach(var (page,badge,line) in rows){badge.Content=PageBadge.Make(page,icon(page));line.Refresh();}
    }
}
