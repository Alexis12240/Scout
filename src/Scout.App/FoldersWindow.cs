using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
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
        var panel=new DockPanel{Margin=new Thickness(10)}; panel.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,"Ink"); Content=panel;
        var foot=new DockPanel{LastChildFill=false,Margin=new Thickness(0,12,0,0)};DockPanel.SetDock(foot,Dock.Bottom);panel.Children.Add(foot);
        var undo=new Button{Content=UiText.Get(UiStrings.PageUndo),Margin=new Thickness(8,0,0,0)};undo.SetResourceReference(StyleProperty,"QuietButton");DockPanel.SetDock(undo,Dock.Right);
        // Taking a folder out raises one doubt: whether its files go too.
        var after=new TextBlock{FontSize=12.5,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center}.UseTheme(TextBlock.ForegroundProperty,"Muted");System.Windows.Automation.AutomationProperties.SetLiveSetting(after,System.Windows.Automation.AutomationLiveSetting.Polite);
        var removed=new DockPanel{Margin=new Thickness(12,12,0,0),Visibility=Visibility.Collapsed,Children={undo,after}};DockPanel.SetDock(removed,Dock.Bottom);panel.Children.Add(removed);
        Action? back=null;undo.Click+=(_,_)=>{back?.Invoke();back=null;removed.Visibility=Visibility.Collapsed;};
        void Remove(ListBox from,string folder)
        {
            int index=from.Items.IndexOf(folder);if(index<0)return;from.Items.RemoveAt(index);
            back=()=>{if(!from.Items.Contains(folder))from.Items.Insert(Math.Min(index,from.Items.Count),folder);from.SelectedItem=folder;};
            after.Text=UiText.Get(from==list?UiStrings.PageFolderRemoved:UiStrings.PageExclusionRemoved,PageRow.ShortPath.Of(folder,36));removed.Visibility=Visibility.Visible;
            if(from.Items.Count>0){from.SelectedIndex=Math.Min(index,from.Items.Count-1);from.Focus();}
        }
        UIElement Page(ListBox folders,UiString what,UiString none)
        {
            folders.ItemTemplate=Row(folder=>Remove(folders,folder));folders.Margin=new Thickness(0);
            folders.PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Delete&&folders.SelectedItem is string folder){e.Handled=true;Remove(folders,folder);}};
            var note=new TextBlock{Text=UiText.Get(what),FontSize=12.5,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(12,12,12,8)}.UseTheme(TextBlock.ForegroundProperty,"Muted");DockPanel.SetDock(note,Dock.Top);
            var empty=new TextBlock{Text=UiText.Get(none),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(12,12,12,12)}.UseTheme(TextBlock.ForegroundProperty,"Ink");DockPanel.SetDock(empty,Dock.Top);
            void Count()=>empty.Visibility=folders.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
            ((System.Collections.Specialized.INotifyCollectionChanged)folders.Items).CollectionChanged+=(_,_)=>Count();Count();
            return new DockPanel{Children={note,empty,folders}};
        }
        var tabs=new TabControl().UseTheme(Control.ForegroundProperty,"Ink");
        tabs.Items.Add(new TabItem{Header=UiText.Get(UiStrings.FoldersSearch),Content=Page(list,UiStrings.SelectOnlyFoldersYou,UiStrings.PageNoFolders)});
        tabs.Items.Add(new TabItem{Header=UiText.Get(UiStrings.ExcludedFolders),Content=Page(excluded,UiStrings.PageExclusionHint,UiStrings.PageNoExclusions)});tabs.SelectedIndex=0;panel.Children.Add(tabs);
        var add=new Button{Content=UiText.Get(UiStrings.AddFolder),Margin=new Thickness(0)};DockPanel.SetDock(add,Dock.Left);foot.Children.Add(add);
        add.Click+=(_,_)=>
        {
            var dialog=new OpenFolderDialog{Title=UiText.Get(UiStrings.AddFolder)};if(dialog.ShowDialog(DialogOwner)!=true)return;
            var target=tabs.SelectedIndex==1?excluded:list;if(!target.Items.Cast<string>().Contains(dialog.FolderName,StringComparer.OrdinalIgnoreCase))target.Items.Add(dialog.FolderName);
            target.SelectedItem=target.Items.Cast<string>().First(folder=>folder.Equals(dialog.FolderName,StringComparison.OrdinalIgnoreCase));target.ScrollIntoView(target.SelectedItem);
        };
        var done=new Button{Content=UiText.Get(UiStrings.AboutDone),MinWidth=90,Margin=new Thickness(0)};done.SetResourceReference(StyleProperty,"PrimaryButton");done.Click+=(_,_)=>Complete(true);DockPanel.SetDock(done,Dock.Right);foot.Children.Add(done);
        foreach(var root in roots)list.Items.Add(root);foreach(var folder in exclusions)excluded.Items.Add(folder);
    }
    static DataTemplate Row(Action<string> remove)
    {
        var row=new FrameworkElementFactory(typeof(DockPanel));row.SetValue(MinHeightProperty,PageRow.Height);row.SetValue(MarginProperty,new Thickness(10,0,6,0));
        var icon=new FrameworkElementFactory(typeof(ContentPresenter));icon.SetValue(DockPanel.DockProperty,Dock.Left);icon.SetValue(WidthProperty,36d);icon.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
        icon.AddHandler(LoadedEvent,new RoutedEventHandler((sender,_)=>((ContentPresenter)sender).Content??=new Border{Width=24,HorizontalAlignment=HorizontalAlignment.Left,Child=UiIcons.CreateMaterialIcon("FolderMaterialIcon",22,"Muted")}));row.AppendChild(icon);
        var close=new FrameworkElementFactory(typeof(Button));close.SetValue(DockPanel.DockProperty,Dock.Right);close.SetResourceReference(StyleProperty,"IconButton");close.SetResourceReference(ContentControl.ContentProperty,"CloseIcon");close.SetValue(ToolTipProperty,UiText.Get(UiStrings.PageFolderKeeps));
        close.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty,new Binding{StringFormat=UiText.Get(UiStrings.Remove)+" {0}"});
        close.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent,new RoutedEventHandler((sender,_)=>{if(((FrameworkElement)sender).DataContext is string folder)remove(folder);}));row.AppendChild(close);
        var path=new FrameworkElementFactory(typeof(TextBlock));path.SetBinding(TextBlock.TextProperty,new Binding{Converter=new PageRow.ShortPath()});path.SetBinding(ToolTipProperty,new Binding());path.SetValue(TextBlock.FontSizeProperty,14.5);path.SetValue(TextBlock.FontWeightProperty,FontWeights.Medium);path.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);path.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);row.AppendChild(path);
        return new DataTemplate{VisualTree=row};
    }
}
