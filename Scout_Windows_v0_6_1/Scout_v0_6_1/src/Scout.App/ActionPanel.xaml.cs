using System;
using System.Collections.Generic;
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
internal record PanelAction(string Label,string Group,string IconKey,Action Run,string Shortcut="")
{public Geometry Icon=>(Geometry)Application.Current.FindResource(IconKey);}
public partial class ActionPanel : UserControl
{
    readonly List<PanelAction> actions;
    readonly Popup popup;
    internal bool IsOpen=>popup.IsOpen;
    internal ActionPanel(FrameworkElement target,string title,List<PanelAction> entries,bool below)
    {
        actions=entries;InitializeComponent();Heading.Text=title;Search.Text="";
        popup=new Popup{Child=this,PlacementTarget=target,Placement=below ? PlacementMode.Bottom : PlacementMode.Top,HorizontalOffset=target.ActualWidth-Width,VerticalOffset=below ? 6 : -6,AllowsTransparency=true,StaysOpen=false};
        popup.Opened+=(_,_)=>
        {
            Search.Focus();Keyboard.Focus(Search);
            if(SystemParameters.MenuAnimation&&!SystemParameters.HighContrast)BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(110)));
        };
        Refresh();popup.IsOpen=true;
    }
    internal void Close(){popup.IsOpen=false;if(Window.GetWindow(popup.PlacementTarget) is MainWindow owner)owner.RestoreQueryFocus();}
    void Refresh()
    {
        if(Choices is null)return;
        var query=Ranking.Normalize(Search.Text);var filtered=actions.Where(a=>Ranking.Normalize(a.Label+" "+a.Group).Contains(query)).ToList();
        var view=new ListCollectionView(filtered);view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));Choices.ItemsSource=view;if(filtered.Count>0)Choices.SelectedIndex=0;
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
        if(e.Key==Key.Enter){e.Handled=true;Execute();return;}
        if(e.Key is Key.Down or Key.Up){e.Handled=true;if(Choices.Items.Count>0){Choices.SelectedIndex=Math.Clamp(Choices.SelectedIndex+(e.Key==Key.Down ? 1 : -1),0,Choices.Items.Count-1);Choices.ScrollIntoView(Choices.SelectedItem);}}
    }
}
