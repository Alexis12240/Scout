using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Scout.Core;
namespace Scout;
internal sealed class FavoritesWindow : InternalPageWindow
{
    readonly ListBox list=new(){DisplayMemberPath="Title",MinHeight=70,Background=Brushes.Transparent,BorderThickness=new Thickness(0)};
    readonly List<Favorite> favorites;
    readonly HashSet<string> hidden;
    internal List<Favorite> Favorites=>favorites.ToList();
    internal List<string> HiddenSuggestions=>hidden.ToList();
    internal Action<bool>? Capture;
    Action? back;
    internal override bool GoBack(){if(back is null)return false;var action=back;back=null;action();return true;}
    internal FavoritesWindow(IEnumerable<Favorite> source,IEnumerable<UsageItem> suggested,IEnumerable<Hit> applications,IEnumerable<string> hiddenSuggestions,bool automatic)
    {
        favorites=source.ToList();hidden=new(hiddenSuggestions,StringComparer.OrdinalIgnoreCase);var usage=suggested.ToList();var apps=applications.ToList();
        Style=(Style)Application.Current.FindResource("ScoutWindow");Title=UiText.Get(UiStrings.ScoutFavorites);Width=650;Height=480;
        this.UseTheme(Control.ForegroundProperty,"Ink");
        list.UseTheme(Control.ForegroundProperty,"Ink");
        var host=new Grid();host.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,"Ink");Content=host;
        var panel=new DockPanel{Margin=new Thickness(10)};host.Children.Add(panel);
        var note=new TextBlock{Text=UiText.Get(UiStrings.PinnedItemsKeepYour),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)}.UseTheme(TextBlock.ForegroundProperty,"Ink");DockPanel.SetDock(note,Dock.Top);panel.Children.Add(note);
        var saveRow=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,10,0,0)};DockPanel.SetDock(saveRow,Dock.Bottom);panel.Children.Add(saveRow);
        var save=new Button{Content=UiText.Get(UiStrings.AboutDone)};save.SetResourceReference(StyleProperty,"PrimaryButton");save.Click+=(_,_)=>Complete(true);saveRow.Children.Add(save);
        var notice=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)}.UseTheme(TextBlock.ForegroundProperty,"WarningBrush");DockPanel.SetDock(notice,Dock.Bottom);panel.Children.Add(notice);
        var tabs=new TabControl();panel.Children.Add(tabs);
        var pinnedPage=new DockPanel{Margin=new Thickness(0,12,0,0)};tabs.Items.Add(new TabItem{Header=UiText.Get(UiStrings.GroupPinned),Content=pinnedPage});
        var buttons=new WrapPanel{Margin=new Thickness(0,12,0,0)};DockPanel.SetDock(buttons,Dock.Bottom);pinnedPage.Children.Add(buttons);
        var pinnedEmpty=new TextBlock{Text=UiText.Get(UiStrings.NoPinnedFavoritesYet),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(12,20,12,12)}.UseTheme(TextBlock.ForegroundProperty,"Muted");DockPanel.SetDock(pinnedEmpty,Dock.Top);pinnedPage.Children.Add(pinnedEmpty);pinnedPage.Children.Add(list);
        var frequentPage=new DockPanel{Margin=new Thickness(0,12,0,0)};tabs.Items.Add(new TabItem{Header=UiText.Get(UiStrings.GroupAutomaticFavorites),Content=frequentPage});
        var frequentButtons=new WrapPanel{Margin=new Thickness(0,12,0,0)};DockPanel.SetDock(frequentButtons,Dock.Bottom);frequentPage.Children.Add(frequentButtons);
        var frequentEmpty=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(12,20,12,12)}.UseTheme(TextBlock.ForegroundProperty,"Muted");DockPanel.SetDock(frequentEmpty,Dock.Top);frequentPage.Children.Add(frequentEmpty);
        var frequent=new ListBox{Background=Brushes.Transparent,BorderThickness=new Thickness(0)}.UseTheme(Control.ForegroundProperty,"Ink");
        var row=new FrameworkElementFactory(typeof(StackPanel));var title=new FrameworkElementFactory(typeof(TextBlock));title.SetBinding(TextBlock.TextProperty,new Binding("Title"));title.SetResourceReference(TextBlock.ForegroundProperty,"Ink");row.AppendChild(title);var count=new FrameworkElementFactory(typeof(TextBlock));count.SetBinding(TextBlock.TextProperty,new Binding("Uses"){StringFormat=UiText.Get(UiStrings.LaunchesFromScout)});count.SetValue(TextBlock.FontSizeProperty,11d);count.SetResourceReference(TextBlock.ForegroundProperty,"Muted");row.AppendChild(count);frequent.ItemTemplate=new DataTemplate{VisualTree=row};frequentPage.Children.Add(frequent);
        Button Add(Panel target,UiString label,Action run){var button=new Button{Content=UiText.Get(label)};button.Click+=(_,_)=>{try{notice.Text="";run();}catch(Exception ex){notice.Text=ex.Message;}};target.Children.Add(button);return button;}
        Button? edit=null,remove=null,up=null,down=null,pin=null,dismiss=null;
        void Selection()
        {
            bool selected=list.SelectedItem is Favorite;if(edit is not null)edit.IsEnabled=selected;if(remove is not null)remove.IsEnabled=selected;
            if(up is not null)up.IsEnabled=selected&&list.SelectedIndex>0;if(down is not null)down.IsEnabled=selected&&list.SelectedIndex<favorites.Count-1;
            if(pin is not null)pin.IsEnabled=frequent.SelectedItem is UsageItem;if(dismiss is not null)dismiss.IsEnabled=frequent.SelectedItem is UsageItem;
        }
        void Refresh(int index=0)
        {
            list.ItemsSource=null;list.ItemsSource=favorites;list.SelectedIndex=favorites.Count==0?-1:Math.Clamp(index,0,favorites.Count-1);
            pinnedEmpty.Visibility=favorites.Count==0?Visibility.Visible:Visibility.Collapsed;list.Visibility=favorites.Count==0?Visibility.Collapsed:Visibility.Visible;
            var suggestedItems=usage.Where(item=>!hidden.Contains(item.Target)&&!favorites.Any(f=>f.Target.Equals(item.Target,StringComparison.OrdinalIgnoreCase))).ToList();
            frequent.ItemsSource=suggestedItems;frequent.SelectedIndex=suggestedItems.Count==0?-1:0;
            frequentEmpty.Visibility=suggestedItems.Count==0?Visibility.Visible:Visibility.Collapsed;
            frequentEmpty.Text=automatic?UiText.Get(UiStrings.NoSuggestionsYetOpen):UiText.Get(UiStrings.AutomaticLearningOffEnable);
            Selection();
        }
        void Edit(Favorite value,bool fresh)
        {
            var editor=new FavoriteEditor(value,favorites){CaptureStarted=()=>Capture?.Invoke(true),CaptureEnded=()=>Capture?.Invoke(false)};
            panel.Visibility=Visibility.Collapsed;host.Children.Add(editor);
            void Back(){back=null;Capture?.Invoke(false);host.Children.Remove(editor);panel.Visibility=Visibility.Visible;list.Focus();}
            back=Back;editor.Cancelled=Back;
            editor.Saved=edited=>{if(fresh)favorites.Add(edited);else favorites[favorites.FindIndex(f=>f.Id==value.Id)]=edited;Back();Refresh(favorites.FindIndex(f=>f.Id==edited.Id));tabs.SelectedIndex=0;};
        }
        edit=Add(buttons,UiStrings.Edit,()=>{if(list.SelectedItem is Favorite f)Edit(f,false);});
        list.MouseDoubleClick+=(_,_)=>{if(list.SelectedItem is Favorite f)Edit(f,false);};
        remove=Add(buttons,UiStrings.Remove,()=>{if(list.SelectedItem is Favorite f){favorites.Remove(f);Refresh();}});
        void Move(int delta){int i=list.SelectedIndex,j=i+delta;if(i<0||j<0||j>=favorites.Count)return;(favorites[i],favorites[j])=(favorites[j],favorites[i]);Refresh(j);}
        up=Add(buttons,UiStrings.MoveUp,()=>Move(-1));down=Add(buttons,UiStrings.MoveDown,()=>Move(1));
        void Choose<T>(UiString caption,IEnumerable<T> values,Func<T,string> label,Action<T> selected,Func<T,string,int>? score=null)
        {
            var chooser=new DockPanel{Margin=new Thickness(10)};panel.Visibility=Visibility.Collapsed;host.Children.Add(chooser);
            var search=new TextBox{Margin=new Thickness(0,0,0,10),ToolTip=UiText.Get(UiStrings.TypeToFilterCaption,UiText.Get(caption))};System.Windows.Automation.AutomationProperties.SetName(search,UiText.Get(UiStrings.SearchCaption,UiText.Get(caption)));DockPanel.SetDock(search,Dock.Top);chooser.Children.Add(search);
            var chooserButtons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};DockPanel.SetDock(chooserButtons,Dock.Bottom);chooser.Children.Add(chooserButtons);
            var choice=new ListBox{Background=Brushes.Transparent,BorderThickness=new Thickness(0),DisplayMemberPath="Label"}.UseTheme(Control.ForegroundProperty,"Ink");chooser.Children.Add(choice);
            var options=values.ToList();
            void Filter(){var query=search.Text.Trim();var matches=options.Select(value=>new Choice<T>(value,label(value),score?.Invoke(value,query)??Ranking.Score(label(value),query))).Where(item=>item.Score!=int.MinValue).OrderByDescending(item=>item.Score).ToList();choice.ItemsSource=matches;choice.SelectedIndex=matches.Count==0?-1:0;}
            var cancel=new Button{Content=UiText.Get(UiStrings.WindowBack)};cancel.SetResourceReference(StyleProperty,"QuietButton");chooserButtons.Children.Add(cancel);void Back(){back=null;host.Children.Remove(chooser);panel.Visibility=Visibility.Visible;}back=Back;cancel.Click+=(_,_)=>Back();
            var select=new Button{Content=UiText.Get(UiStrings.Choose)};chooserButtons.Children.Add(select);choice.SelectionChanged+=(_,_)=>select.IsEnabled=choice.SelectedItem is Choice<T>;
            void Select(){if(choice.SelectedItem is Choice<T> value){Back();selected(value.Value);}}
            select.Click+=(_,_)=>Select();choice.MouseDoubleClick+=(_,_)=>Select();search.TextChanged+=(_,_)=>Filter();search.KeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Enter){e.Handled=true;Select();}};Filter();search.Focus();
        }
        Add(buttons,UiStrings.KindApplication,()=>Choose(UiStrings.Applications,apps,app=>app.Title,app=>Edit(new(Guid.NewGuid().ToString(),app.Title,app.Path,HitKinds.App,app.Project),true),(app,query)=>ApplicationSearch.Score(app.Title,query)));
        Add(buttons,UiStrings.KindFile,()=>{var picker=new Microsoft.Win32.OpenFileDialog();if(picker.ShowDialog(DialogOwner)==true)Edit(new(Guid.NewGuid().ToString(),System.IO.Path.GetFileName(picker.FileName),picker.FileName,HitKinds.File),true);});
        Add(buttons,UiStrings.KindFolder,()=>{var picker=new Microsoft.Win32.OpenFolderDialog();if(picker.ShowDialog(DialogOwner)==true)Edit(new(Guid.NewGuid().ToString(),System.IO.Path.GetFileName(picker.FolderName),picker.FolderName,HitKinds.Folder),true);});
        Add(buttons,UiStrings.KindCommand,()=>Choose(UiStrings.Commands,CommandCatalog.All,command=>CommandLocalization.Title(command,UiText.Language),command=>Edit(new(Guid.NewGuid().ToString(),CommandLocalization.Title(command,UiText.Language),"cmd:"+command.Id,HitKinds.Command,command.Category),true),(command,query)=>ActionLanguageCatalog.Score(command,query,0)));
        pin=Add(frequentButtons,UiStrings.PinFavorites,()=>{if(frequent.SelectedItem is UsageItem item)Edit(new(Guid.NewGuid().ToString(),item.Title,item.Target,item.Kind,item.Project),true);});
        dismiss=Add(frequentButtons,UiStrings.HideSuggestion,()=>{if(frequent.SelectedItem is UsageItem item){hidden.Add(item.Target);Refresh();}});
        list.SelectionChanged+=(_,_)=>Selection();frequent.SelectionChanged+=(_,_)=>Selection();Refresh();
    }
    sealed record Choice<T>(T Value,string Label,int Score);
}
