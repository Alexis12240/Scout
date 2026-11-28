using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Scout.Core;
namespace Scout;
/// <param name="Gesture">Runs the action from the launcher or the open panel; only gestures with a modifier.</param>
/// <param name="OnlyWhenSearching">A Scout-wide action listed under a result appears once the user filters for it.</param>
internal record PanelAction(string Label,string Group,string IconKey,Action Run,string Shortcut="",KeyGesture? Gesture=null,bool OnlyWhenSearching=false)
{
    public Geometry Icon=>(Geometry)Application.Current.FindResource(IconKey);
    internal bool Matches(KeyEventArgs e)=>Gesture is not null&&Keyboard.Modifiers!=ModifierKeys.None&&Gesture.Matches(null,e);
}
public partial class ActionPanel : UserControl
{
    readonly List<PanelAction> actions;
    readonly ObservableCollection<PanelAction> visibleActions=[];
    readonly ListCollectionView choicesView;
    readonly string panelTitle;
    readonly MainWindow owner;
    readonly IInputElement? priorFocus;
    bool open,resizeQueued;
    internal bool IsOpen=>open;
    internal ActionPanel(FrameworkElement target,string title,List<PanelAction> entries,bool below,string detail="",ImageSource? icon=null)
    {
        actions=entries;panelTitle=title;InitializeComponent();Heading.Text=title;Search.Text="";
        choicesView=new ListCollectionView(visibleActions);choicesView.GroupDescriptions.Add(new PropertyGroupDescription("Group"));Choices.ItemsSource=choicesView;
        HeadingDetail.Text=detail;HeadingDetail.Visibility=detail.Length>0?Visibility.Visible:Visibility.Collapsed;
        HeadingIcon.Source=icon;HeadingIcon.Visibility=icon is null?Visibility.Collapsed:Visibility.Visible;
        owner=(MainWindow)Window.GetWindow(target);priorFocus=Keyboard.FocusedElement;open=true;
        Refresh();owner.AttachActionPanel(this,below);
        owner.PreviewMouseDown+=OutsideClick;
        owner.Deactivated+=OwnerDeactivated;
        Dispatcher.BeginInvoke(new Action(()=>{if(open){Search.Focus();Keyboard.Focus(Search);}}),System.Windows.Threading.DispatcherPriority.Input);
        ScoutMotion.Reveal(this);
    }
    /// <summary>Heading, filter, footer and padding around the list.</summary>
    const double ChromeHeight=146;
    internal void LimitHeight(double height){MaxHeight=height;Choices.MaxHeight=Math.Max(1,height-ChromeHeight);}
    internal void UseOverlaySurface(bool overlay)
    {
        if(overlay)PanelSurface.SetResourceReference(Border.BackgroundProperty,"RaisedBrush");
        else PanelSurface.Background=Brushes.Transparent;
    }
    void OutsideClick(object sender,MouseButtonEventArgs e)
    {
        if(!IsMouseOver&&e.OriginalSource is DependencyObject node)
        {
            // Let the invoking button toggle the menu itself.
            while(node is not null){if(node is Button button&&(button.Name=="ActionsButton"||button.Name=="SettingsButton"))return;node=node is Visual?VisualTreeHelper.GetParent(node):LogicalTreeHelper.GetParent(node);}
            Close();
        }
    }
    void OwnerDeactivated(object? sender,EventArgs e)=>Close();
    internal void Close(){if(!open)return;open=false;owner.PreviewMouseDown-=OutsideClick;owner.Deactivated-=OwnerDeactivated;owner.DetachActionPanel(this);if(owner.IsActive&&priorFocus is UIElement element&&element.IsVisible&&element.IsEnabled)Keyboard.Focus(element);else owner.RestoreQueryFocus();}
    void Refresh()
    {
        if(Choices is null)return;
        int previousCount=visibleActions.Count;
        var query=Search.Text.Trim();var filtered=actions.Where(a=>query.Length>0||!a.OnlyWhenSearching).Select(a=>(Action:a,Score:ActionScore(a,query))).Where(a=>a.Score!=int.MinValue);
        var matches=(query.Length==0?filtered:filtered.OrderByDescending(a=>a.Score)).Select(a=>a.Action).ToList();
        bool changed=ResultReconciler.Apply(visibleActions,matches,a=>a.Group+"\0"+a.Label+"\0"+a.Shortcut,ReferenceEquals);
        if(!changed&&previousCount==matches.Count)return;
        if(visibleActions.Count>0)Choices.SelectedIndex=0;
        if(open)
        {
            owner.ResizeActionPanel(this);
            if(previousCount!=visibleActions.Count&&!resizeQueued)
            {
                resizeQueued=true;
                // Group templates may invalidate measure during their first layout pass.
                Dispatcher.BeginInvoke(new Action(()=>{resizeQueued=false;if(open)owner.ResizeActionPanel(this);}),System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }
    }
    static int ActionScore(PanelAction action,string query)
    {
        var score=Ranking.Score(action.Label,query,0,action.Group+" "+action.Shortcut);
        if(score!=int.MinValue)return score;
        var words=Ranking.Normalize(action.Label+" "+action.Group+" "+action.Shortcut).Split(new[]{' ','·','/','…','(',')'},StringSplitOptions.RemoveEmptyEntries);
        return Ranking.Normalize(query).Split(' ',StringSplitOptions.RemoveEmptyEntries).All(term=>words.Any(word=>word.StartsWith(term,StringComparison.Ordinal)))?350:int.MinValue;
    }
    void Search_Changed(object sender,TextChangedEventArgs e)=>Refresh();
    void Execute(){if(Choices.SelectedItem is PanelAction entry){Close();entry.Run();}}
    void Choice_Click(object sender,MouseButtonEventArgs e)
    {
        DependencyObject? node=e.OriginalSource as DependencyObject;
        while(node is not null&&node is not ListBoxItem)node=node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        if(node is ListBoxItem)Execute();
    }
    void Panel_KeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape||(e.Key==Key.K&&Keyboard.Modifiers==ModifierKeys.Control)){e.Handled=true;Close();return;}
        if(actions.FirstOrDefault(a=>a.Matches(e)) is { } shortcut){e.Handled=true;Close();shortcut.Run();return;}
        if(e.Key==Key.Enter){e.Handled=true;Execute();return;}
        if(e.Key is Key.Down or Key.Up){e.Handled=true;if(Choices.Items.Count>0){Choices.SelectedIndex=Math.Clamp(Choices.SelectedIndex+(e.Key==Key.Down ? 1 : -1),0,Choices.Items.Count-1);Choices.ScrollIntoView(Choices.SelectedItem);}}
    }
}
