using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Scout.Core;
namespace Scout;
internal sealed class FavoritesWindow : InternalPageWindow
{
    readonly ListBox list=new(){MinHeight=70,Background=Brushes.Transparent,BorderThickness=new Thickness(0)};
    ListBoxItem? moving;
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
        var foot=new DockPanel{LastChildFill=false,Margin=new Thickness(0,12,0,0)};DockPanel.SetDock(foot,Dock.Bottom);panel.Children.Add(foot);
        var add=new Button{Content=PageRow.Add(UiText.Get(UiStrings.PageAdd)),Margin=new Thickness(0)};System.Windows.Automation.AutomationProperties.SetName(add,UiText.Get(UiStrings.PageAdd));DockPanel.SetDock(add,Dock.Left);foot.Children.Add(add);
        var save=new Button{Content=UiText.Get(UiStrings.AboutDone),MinWidth=90,Margin=new Thickness(0)};save.SetResourceReference(StyleProperty,"PrimaryButton");save.Click+=(_,_)=>Complete(true);DockPanel.SetDock(save,Dock.Right);foot.Children.Add(save);
        var notice=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)}.UseTheme(TextBlock.ForegroundProperty,"WarningBrush");DockPanel.SetDock(notice,Dock.Bottom);panel.Children.Add(notice);
        var tabs=PageSegments.Create();panel.Children.Add(tabs);
        var pinnedPage=new DockPanel{Margin=new Thickness(0,12,0,0)};tabs.Items.Add(new TabItem{Header=UiText.Get(UiStrings.GroupPinned),Content=pinnedPage});
        var pinnedEmpty=new TextBlock{Text=UiText.Get(UiStrings.NoPinnedFavoritesYet),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(12,20,12,12)}.UseTheme(TextBlock.ForegroundProperty,"Muted");DockPanel.SetDock(pinnedEmpty,Dock.Top);pinnedPage.Children.Add(pinnedEmpty);pinnedPage.Children.Add(list);
        var frequentPage=new DockPanel{Margin=new Thickness(0,12,0,0)};tabs.Items.Add(new TabItem{Header=UiText.Get(UiStrings.GroupAutomaticFavorites),Content=frequentPage});
        var frequentEmpty=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(12,20,12,12)}.UseTheme(TextBlock.ForegroundProperty,"Muted");DockPanel.SetDock(frequentEmpty,Dock.Top);frequentPage.Children.Add(frequentEmpty);
        var frequent=new ListBox{Background=Brushes.Transparent,BorderThickness=new Thickness(0)}.UseTheme(Control.ForegroundProperty,"Ink");
        frequentPage.Children.Add(frequent);
        void Try(Action run){try{notice.Text="";run();}catch(Exception ex){notice.Text=ex.Message;}}
        ListBoxItem Pinned(Favorite favorite)
        {
            var command=favorite.Target.StartsWith("cmd:",StringComparison.Ordinal)?CommandCatalog.All.FirstOrDefault(c=>"cmd:"+c.Id==favorite.Target):null;
            var keys=new[]{favorite.Alias,favorite.Key==0?"":Hotkeys.Describe(favorite.Modifiers,favorite.Key,UiText.Language)}.Where(part=>part.Length>0);
            var grip=PageRow.Grip(UiText.Get(UiStrings.PageMoveHelp));
            var item=PageRow.Create(favorite,PageRow.Icon(new(favorite.Title,favorite.Target,favorite.Project,"",favorite.Kind),command),favorite.Title,string.Join(" · ",keys),
                PageRow.Action(UiText.Get(UiStrings.Edit),UiIcons.CreateMaterialIcon("SettingsMaterialIcon",18),()=>Try(()=>Edit(favorite,false))),
                PageRow.Action(UiText.Get(UiStrings.Remove),UiIcons.CreateMaterialIcon("TrashMaterialIcon",18),()=>Try(()=>Remove(favorite))),grip);
            grip.MouseLeftButtonDown+=(_,e)=>{e.Handled=true;item.IsSelected=true;item.Focus();moving=item;if(!list.CaptureMouse())moving=null;};
            return item;
        }
        ListBoxItem Suggested(UsageItem usage)=>PageRow.Create(usage,PageRow.Icon(new(usage.Title,usage.Target,usage.Project,"",usage.Kind)),usage.Title,UiText.Get(UiStrings.LaunchesFromScout,usage.Uses),
            PageRow.Action(UiText.Get(UiStrings.PinFavorites),UiIcons.CreateMaterialIcon("StarMaterialIcon",18),()=>Try(()=>Edit(new(Guid.NewGuid().ToString(),usage.Title,usage.Target,usage.Kind,usage.Project),true))),
            PageRow.Action(UiText.Get(UiStrings.HideSuggestion),UiIcons.CreateMaterialIcon("CloseMaterialIcon",18),()=>Try(()=>{hidden.Add(usage.Target);Refresh(list.SelectedIndex);})));
        void Refresh(int index=0)
        {
            list.Items.Clear();foreach(var favorite in favorites)list.Items.Add(Pinned(favorite));list.SelectedIndex=favorites.Count==0?-1:Math.Clamp(index,0,favorites.Count-1);
            pinnedEmpty.Visibility=favorites.Count==0?Visibility.Visible:Visibility.Collapsed;list.Visibility=favorites.Count==0?Visibility.Collapsed:Visibility.Visible;
            frequent.Items.Clear();foreach(var item in usage.Where(item=>!hidden.Contains(item.Target)&&!favorites.Any(f=>f.Target.Equals(item.Target,StringComparison.OrdinalIgnoreCase))))frequent.Items.Add(Suggested(item));
            bool none=frequent.Items.Count==0;frequent.SelectedIndex=none?-1:0;
            frequentEmpty.Visibility=none?Visibility.Visible:Visibility.Collapsed;
            frequentEmpty.Text=automatic?UiText.Get(UiStrings.NoSuggestionsYetOpen):UiText.Get(UiStrings.AutomaticLearningOffEnable);
        }
        void Remove(Favorite favorite){int index=favorites.IndexOf(favorite);if(index<0)return;favorites.RemoveAt(index);Refresh(index);FocusRow();}
        void FocusRow(){if(list.SelectedItem is ListBoxItem item)item.Focus();else add.Focus();}
        // The row itself travels, so it keeps its focus and its buttons on the way.
        void Move(int delta)
        {
            int from=list.SelectedIndex,to=from+delta;if(from<0||to<0||to>=favorites.Count)return;
            (favorites[from],favorites[to])=(favorites[to],favorites[from]);
            var other=list.Items[to];list.Items.RemoveAt(to);list.Items.Insert(from,other);list.ScrollIntoView(list.SelectedItem);
        }
        void Edit(Favorite value,bool fresh)
        {
            var editor=new FavoriteEditor(value,favorites){CaptureStarted=()=>Capture?.Invoke(true),CaptureEnded=()=>Capture?.Invoke(false)};
            panel.Visibility=Visibility.Collapsed;host.Children.Add(editor);
            void Back(){back=null;Capture?.Invoke(false);host.Children.Remove(editor);panel.Visibility=Visibility.Visible;FocusRow();}
            back=Back;editor.Cancelled=Back;
            editor.Saved=edited=>{if(fresh)favorites.Add(edited);else favorites[favorites.FindIndex(f=>f.Id==value.Id)]=edited;Back();Refresh(favorites.FindIndex(f=>f.Id==edited.Id));tabs.SelectedIndex=0;FocusRow();};
        }
        list.MouseDoubleClick+=(_,e)=>{if(list.SelectedItem is ListBoxItem {Tag:Favorite f} item&&item.IsMouseOver)Edit(f,false);};
        list.PreviewKeyDown+=(_,e)=>
        {
            if(list.SelectedItem is not ListBoxItem {Tag:Favorite f} item||!item.IsKeyboardFocused)return;
            var key=e.Key==Key.System?e.SystemKey:e.Key;
            if(Keyboard.Modifiers==ModifierKeys.Alt&&key is (Key.Up or Key.Down)){e.Handled=true;Move(key==Key.Up?-1:1);}
            else if(Keyboard.Modifiers==ModifierKeys.None&&key==Key.Delete){e.Handled=true;Remove(f);}
            else if(Keyboard.Modifiers==ModifierKeys.None&&key is (Key.Enter or Key.F2)){e.Handled=true;Edit(f,false);}
        };
        // Dragging: the row changes place when the pointer passes the middle of its neighbour.
        list.PreviewMouseMove+=(_,e)=>
        {
            if(moving is null)return;e.Handled=true;
            if(e.LeftButton!=MouseButtonState.Pressed){list.ReleaseMouseCapture();return;}
            int index=list.SelectedIndex;double y=e.GetPosition(list).Y;
            double Middle(int at)=>list.Items[at] is ListBoxItem row&&row.IsVisible?row.TranslatePoint(new Point(0,row.ActualHeight/2),list).Y:double.NaN;
            if(index>0&&y<Middle(index-1))Move(-1);else if(index>=0&&index<list.Items.Count-1&&y>Middle(index+1))Move(1);
        };
        list.PreviewMouseLeftButtonUp+=(_,e)=>{if(moving is null)return;e.Handled=true;list.ReleaseMouseCapture();};
        list.LostMouseCapture+=(_,_)=>moving=null;
        void Choose<T>(UiString caption,IEnumerable<T> values,Func<T,string> label,Action<T> selected,Func<T,string,int>? score=null)
        {
            var chooser=new DockPanel{Margin=new Thickness(10)};panel.Visibility=Visibility.Collapsed;host.Children.Add(chooser);
            var search=new TextBox{Margin=new Thickness(0,0,0,10),ToolTip=UiText.Get(UiStrings.TypeToFilterCaption,UiText.Get(caption))};System.Windows.Automation.AutomationProperties.SetName(search,UiText.Get(UiStrings.SearchCaption,UiText.Get(caption)));DockPanel.SetDock(search,Dock.Top);chooser.Children.Add(search);
            var chooserButtons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};DockPanel.SetDock(chooserButtons,Dock.Bottom);chooser.Children.Add(chooserButtons);
            var choice=new ListBox{Background=Brushes.Transparent,BorderThickness=new Thickness(0),DisplayMemberPath="Label"}.UseTheme(Control.ForegroundProperty,"Ink");chooser.Children.Add(choice);
            var options=values.ToList();
            void Filter(){var query=search.Text.Trim();var matches=options.Select(value=>new Choice<T>(value,label(value),score?.Invoke(value,query)??Ranking.Score(label(value),query))).Where(item=>item.Score!=int.MinValue).OrderByDescending(item=>item.Score).ToList();choice.ItemsSource=matches;choice.SelectedIndex=matches.Count==0?-1:0;}
            var cancel=new Button{Content=UiText.Get(UiStrings.WindowBack)};cancel.SetResourceReference(StyleProperty,"QuietButton");chooserButtons.Children.Add(cancel);void Back(){back=null;host.Children.Remove(chooser);panel.Visibility=Visibility.Visible;}back=Back;cancel.Click+=(_,_)=>Back();
            var select=new Button{Content=UiText.Get(UiStrings.Choose),Margin=new Thickness(8,0,0,0)};chooserButtons.Children.Add(select);choice.SelectionChanged+=(_,_)=>select.IsEnabled=choice.SelectedItem is Choice<T>;
            void Select(){if(choice.SelectedItem is Choice<T> value){Back();selected(value.Value);}}
            select.Click+=(_,_)=>Select();choice.MouseDoubleClick+=(_,_)=>Select();search.TextChanged+=(_,_)=>Filter();search.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Select();}};Filter();search.Focus();
        }
        var kinds=new ContextMenu{PlacementTarget=add,Placement=System.Windows.Controls.Primitives.PlacementMode.Top,VerticalOffset=-6};
        void Kind(UiString label,Action run){var item=new MenuItem{Header=UiText.Get(label)};item.Click+=(_,_)=>Try(run);kinds.Items.Add(item);}
        add.Click+=(_,_)=>kinds.IsOpen=true;
        Kind(UiStrings.KindApplication,()=>Choose(UiStrings.Applications,apps,app=>app.Title,app=>Edit(new(Guid.NewGuid().ToString(),app.Title,app.Path,HitKinds.App,app.Project),true),(app,query)=>ApplicationSearch.Score(app.Title,query)));
        Kind(UiStrings.KindFile,()=>{var picker=new Microsoft.Win32.OpenFileDialog();if(picker.ShowDialog(DialogOwner)==true)Edit(new(Guid.NewGuid().ToString(),System.IO.Path.GetFileName(picker.FileName),picker.FileName,HitKinds.File),true);});
        Kind(UiStrings.KindFolder,()=>{var picker=new Microsoft.Win32.OpenFolderDialog();if(picker.ShowDialog(DialogOwner)==true)Edit(new(Guid.NewGuid().ToString(),System.IO.Path.GetFileName(picker.FolderName),picker.FolderName,HitKinds.Folder),true);});
        Kind(UiStrings.KindCommand,()=>Choose(UiStrings.Commands,CommandCatalog.All,command=>CommandLocalization.Title(command,UiText.Language),command=>Edit(new(Guid.NewGuid().ToString(),CommandLocalization.Title(command,UiText.Language),"cmd:"+command.Id,HitKinds.Command,command.Category),true),(command,query)=>ActionLanguageCatalog.Score(command,query,0)));
        Refresh();
    }
    sealed record Choice<T>(T Value,string Label,int Score);
}
