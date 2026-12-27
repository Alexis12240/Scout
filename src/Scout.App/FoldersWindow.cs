using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Scout.Core;
namespace Scout;
internal sealed class FoldersWindow : InternalPageWindow
{
    readonly ListBox list=new() { Margin=new Thickness(12), Background=System.Windows.Media.Brushes.Transparent,  BorderThickness=new Thickness(0) };
    readonly ListBox excluded=new(){Background=System.Windows.Media.Brushes.Transparent,BorderThickness=new Thickness(0)};
    internal List<string> Excluded=>excluded.Items.Cast<string>().ToList();
    internal List<string> Roots => list.Items.Cast<string>().ToList();
    internal FoldersWindow(IEnumerable<string> roots,IEnumerable<string> exclusions)
    {
        list.UseTheme(Control.ForegroundProperty,"Ink");excluded.UseTheme(Control.ForegroundProperty,"Ink");
        this.UseTheme(Control.ForegroundProperty,"Ink");
        Style=(Style)Application.Current.FindResource("ScoutWindow");
        Title=UiText.Get(UiStrings.ScoutProjectFolders); Width=660; Height=360; WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new DockPanel(); panel.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,"Ink"); Content=panel;
        var note=new TextBlock { Text=UiText.Get(UiStrings.SelectOnlyFoldersYou), TextWrapping=TextWrapping.Wrap, Margin=new Thickness(16) }.UseTheme(TextBlock.ForegroundProperty,"Ink");
        DockPanel.SetDock(note,Dock.Top); panel.Children.Add(note);
        var tabs=new TabControl().UseTheme(Control.ForegroundProperty,"Ink");tabs.Items.Add(new TabItem{Header=UiText.Get(UiStrings.FoldersSearch),Content=list});tabs.Items.Add(new TabItem{Header=UiText.Get(UiStrings.ExcludedFolders),Content=excluded});tabs.SelectedIndex=0;
        var buttons=new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right };
        DockPanel.SetDock(buttons,Dock.Bottom); panel.Children.Add(buttons);
        void Button(UiString text,RoutedEventHandler action,bool main=false) { var b=new Button { Content=UiText.Get(text) }; if(main)b.SetResourceReference(StyleProperty,"PrimaryButton"); b.Click+=action; buttons.Children.Add(b); }
        Button(UiStrings.AddFolder,(_,_)=>
        {
            var dialog=new OpenFolderDialog { Title=UiText.Get(UiStrings.ProjectFolder) };
            if(dialog.ShowDialog(DialogOwner)==true){var target=tabs.SelectedIndex==1?excluded:list;if(!target.Items.Cast<string>().Contains(dialog.FolderName,StringComparer.OrdinalIgnoreCase))target.Items.Add(dialog.FolderName);}
        });
        Button(UiStrings.Remove,(_,_)=> { var target=tabs.SelectedIndex==1?excluded:list;if(target.SelectedItem is string root)target.Items.Remove(root); });
        Button(UiStrings.AboutDone,(_,_)=>Complete(true),main:true); panel.Children.Add(tabs);
        foreach(var root in roots)list.Items.Add(root);foreach(var folder in exclusions)excluded.Items.Add(folder);
    }
}
