using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Scout.Core;
using Scout.Glass;
namespace Scout;
/// <param name="Gesture">Runs the action from the launcher or the open panel; only gestures with a modifier.</param>
/// <param name="Children">Rows it opens beside itself instead of running something.</param>
/// <param name="Section">Heading while the list is whole, instead of <paramref name="Group"/>; empty draws a line.</param>
/// <param name="Destroys">What it takes away does not come back by itself: its row is red.</param>
/// <param name="OnlyWhenSearching">A Scout-wide action listed under a result appears once the user filters for it.</param>
internal record PanelAction(string Label,string Group,string IconKey,Action Run,string Shortcut="",KeyGesture? Gesture=null,bool OnlyWhenSearching=false,IReadOnlyList<PanelAction>? Children=null,string? Section=null,bool Destroys=false):INotifyPropertyChanged
{
    public override string ToString()=>Label;
    // Two rows are never the same one, also when they read the same; and what a row shows can change while it is in a list.
    public virtual bool Equals(PanelAction? other)=>ReferenceEquals(this,other);
    public override int GetHashCode()=>RuntimeHelpers.GetHashCode(this);
    public event PropertyChangedEventHandler? PropertyChanged;
    bool leads=true;
    /// <summary>False when the row above is of the same kind and already has the icon of both.</summary>
    public bool Leads{get=>leads;private set{if(leads==value)return;leads=value;PropertyChanged?.Invoke(this,new(nameof(Leads)));}}
    /// <summary>Actions that are almost the same share one icon, on the first of them.</summary>
    internal static void ShareIcons(IEnumerable<PanelAction> rows)
    {
        var above=new Dictionary<string,string>();
        foreach(var row in rows){row.Leads=!above.TryGetValue(row.Heading,out var icon)||icon!=row.IconKey;above[row.Heading]=row.IconKey;}
    }
    public bool Opens=>Children is not null;
    public string Heading=>Section??Group;
    /// <summary>Puts every group named in <paramref name="menus"/> behind one row, where its first action was.</summary>
    internal static List<PanelAction> Nest(List<PanelAction> actions,params (string Group,string Icon)[] menus)
    {
        var rows=new List<PanelAction>();
        foreach(var action in actions)
        {
            var menu=menus.FirstOrDefault(m=>m.Group==action.Group);
            var children=menu.Group is null?[]:actions.Where(a=>a.Group==action.Group).ToList();
            if(children.Count<2)rows.Add(action);
            else if(ReferenceEquals(children[0],action))rows.Add(new(action.Group,action.Group,menu.Icon,()=>{},OnlyWhenSearching:children.All(c=>c.OnlyWhenSearching),Children:children,Section:""));
        }
        return rows;
    }
    public bool Filled=>UiIcons.IsMaterialSymbol(UiIcons.PreferredKey(IconKey));
    public Geometry Icon=>UiIcons.Resolve(UiIcons.PreferredKey(IconKey));
    internal bool Matches(KeyEventArgs e)=>Gesture is not null&&Keyboard.Modifiers!=ModifierKeys.None&&Gesture.Matches(null,e);
}
public partial class ActionPanel : UserControl
{
    readonly List<PanelAction> actions,rows;
    readonly Submenu submenu=new();
    readonly DispatcherTimer submenuTimer=new();
    PanelAction? openRow,nextRow;
    ListBoxItem? openContainer;
    bool submenuHasKeys;
    readonly ObservableCollection<PanelAction> visibleActions=[];
    readonly ListCollectionView choicesView;
    readonly string panelTitle;
    readonly MainWindow owner;
    readonly IInputElement? priorFocus;
    bool open,overlaySurface;
    SmoothScroll? motion;
    LiquidMenuMorph? morph;
    internal bool IsOpen=>open;
    static bool WithKeys=>InputManager.Current.MostRecentInputDevice is KeyboardDevice;
    bool chose;
    /// <summary>It closes because an action was chosen, which already runs.</summary>
    internal bool Chose=>chose;
    internal ActionPanel(FrameworkElement target,string title,List<PanelAction> entries,bool below,string detail="",ImageSource? icon=null)
    {
        rows=entries;actions=entries.SelectMany(entry=>entry.Children??[entry]).ToList();panelTitle=title;InitializeComponent();Width=Math.Min(Width*TextScale.Row,WidestMenu);LayShadow();Glass.ScrollEdge.SetSize(this,16);
        AddLogicalChild(submenu);submenu.Chosen+=Run;submenu.MouseEnter+=(_,_)=>submenuTimer.Stop();
        submenuTimer.Tick+=(_,_)=>{submenuTimer.Stop();if(nextRow is {Opens:true} next)OpenSubmenu(next,false);else CloseSubmenu();};
        Choices.MouseMove+=Choices_MouseMove;Heading.Text=title;Search.Text="";
        choicesView=new ListCollectionView(visibleActions);choicesView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(PanelAction.Heading)));Choices.ItemsSource=choicesView;
        HeadingDetail.Text=detail;HeadingDetail.Visibility=detail.Length>0?Visibility.Visible:Visibility.Collapsed;
        HeadingIcon.Source=icon;HeadingIcon.Visibility=icon is null?Visibility.Collapsed:Visibility.Visible;
        owner=(MainWindow)Window.GetWindow(target);priorFocus=Keyboard.FocusedElement;open=true;
        ThemePalette.Changed+=OnThemeChanged;
        Refresh();owner.AttachActionPanel(this,below);
        owner.PreviewMouseDown+=OutsideClick;
        owner.Deactivated+=OwnerDeactivated;
        Dispatcher.BeginInvoke(new Action(()=>{if(open){
            if(SmoothScroll.Find<ScrollViewer>(Choices) is {} viewer)
                motion=new SmoothScroll(viewer){Enabled=owner.ActionScrolling};
            Search.Focus();Keyboard.Focus(Search);
        }}),DispatcherPriority.Input);
        // In the compact bar the results island already parts from the bar with the panel inside.
        if(overlaySurface)morph=LiquidMenuMorph.Open(PanelSurface,target,19,WithKeys,Body,shadow);
        if(morph is null)Motion.Reveal(this,menu:true);
    }
    /// <summary>Heading, filter, footer and padding around the list.</summary>
    const double ChromeHeight=118;
    const double ChromeHeightWithDetail=136;
    /// <summary>With the largest text of Windows it still leaves the results in sight.</summary>
    const double WidestMenu=500;
    internal void LimitHeight(double height)
    {
        double clamped=Math.Max(1,height);
        MaxHeight=clamped;
        double chrome=HeadingDetail.Visibility==Visibility.Visible?ChromeHeightWithDetail:ChromeHeight;
        chrome*=TextScale.Row;
        Choices.MaxHeight=Math.Max(1,clamped-chrome);
    }
    internal void UseOverlaySurface(bool overlay)
    {
        overlaySurface=overlay;
        ApplySurfaceMaterial();
    }
    void OnThemeChanged()
    {
        if(!open||Dispatcher.HasShutdownStarted)return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{if(open)ApplySurfaceMaterial();}));
    }
    readonly ContactShadow shadow=new(){Radius=19};
    /// <summary>Under the menu and outside it, so that what clips the menu while it grows does not take its shadow away.</summary>
    void LayShadow()
    {
        Content=null;
        Content=new Grid{Children={shadow,PanelSurface}};
    }
    void ApplySurfaceMaterial()
    {
        shadow.Visibility=overlaySurface?Visibility.Visible:Visibility.Collapsed;
        PanelSurface.Margin=new Thickness(0);
        if(overlaySurface)
        {
            if(LiquidBrushes.IsHighContrast)
            {
                PanelSurface.SetResourceReference(Border.BackgroundProperty,"RaisedBrush");
                PanelSurface.SetResourceReference(Border.BorderBrushProperty,"BorderBrush");
                PanelSurface.BorderThickness=new Thickness(1);
                return;
            }
            PanelSurface.Background=LiquidBrushes.CreateMenuGlass();
            PanelSurface.BorderBrush=LiquidBrushes.CreateGlassBorder();
            PanelSurface.BorderThickness=new Thickness(1);
        }
        else
        {
            PanelSurface.Background=Brushes.Transparent;
            PanelSurface.BorderBrush=Brushes.Transparent;
            PanelSurface.BorderThickness=new Thickness(0);
        }
    }
    void OutsideClick(object sender,MouseButtonEventArgs e)
    {
        if(!IsMouseOver&&e.OriginalSource is DependencyObject node)
        {
            // Let the invoking button toggle the menu itself.
            if(submenu.PointerInside)return;
            while(node is not null){if(node is Button button&&(button.Name=="ActionsButton"||button.Name=="SettingsButton"))return;node=node is Visual?VisualTreeHelper.GetParent(node):LogicalTreeHelper.GetParent(node);}
            Close();
        }
    }
    void OwnerDeactivated(object? sender,EventArgs e)=>Close();
    internal void Close(){if(!open)return;open=false;submenuTimer.Stop();CloseSubmenu(true);motion?.Dispose();motion=null;ThemePalette.Changed-=OnThemeChanged;owner.PreviewMouseDown-=OutsideClick;owner.Deactivated-=OwnerDeactivated;owner.DetachActionPanel(this);if(owner.IsActive&&priorFocus is UIElement element&&element.IsVisible&&element.IsEnabled)Keyboard.Focus(element);
        // Opened with a click, the focus was on the button; the next key has to reach the search field.
        if(priorFocus is not UIElement{IsVisible:true,IsEnabled:true} or Button||!owner.IsActive)owner.RestoreQueryFocus();}
    /// <summary>Folds the panel back into its button. False when it has to disappear at once.</summary>
    internal bool FoldAway(Action done)
    {
        if(!overlaySurface||Motion.Level==MotionLevel.None)return false;
        IsHitTestVisible=false;
        // After a choice it does not go back to its button: nobody is looking there any more.
        if(!chose&&morph?.Close(done,WithKeys)==true)return true;
        if(!IsVisible)return false;
        morph?.Release();
        new StillFade(this){Menu=true}.Leave(done);
        return true;
    }
    void Refresh()
    {
        if(Choices is null)return;
        motion?.Stop();CloseSubmenu(true);
        int previousCount=visibleActions.Count;
        var query=Search.Text.Trim();var filtered=(query.Length>0?actions:rows.Where(a=>!a.OnlyWhenSearching)).Select(a=>(Action:a,Score:ActionScore(a,query))).Where(a=>a.Score!=int.MinValue);
        var matches=(query.Length==0?filtered:filtered.OrderByDescending(a=>a.Score)).Select(a=>a.Action).ToList();
        PanelAction.ShareIcons(matches);
        bool changed=ResultReconciler.Apply(visibleActions,matches,a=>a.Group+"\0"+a.Label+"\0"+a.Shortcut,ReferenceEquals);
        if(!changed&&previousCount==matches.Count)return;
        if(visibleActions.Count>0)
        {
            Choices.SelectedIndex=0;
            if(SmoothScroll.Find<ScrollViewer>(Choices) is {} viewer)viewer.ScrollToTop();
            else Choices.ScrollIntoView(Choices.SelectedItem);
        }
    }
    static int ActionScore(PanelAction action,string query)
    {
        string aliases=action.Label==UiText.Get(UiStrings.KindSettings)?" ajustes preferencias settings preferences":
            action.Label==UiText.Get(UiStrings.SettingsWhatsNew)?" cambios changelog release notes":"";
        var score=Ranking.Score(action.Label,query,0,action.Group+" "+action.Shortcut+aliases);
        if(score!=int.MinValue)return score;
        var words=Ranking.Normalize(action.Label+" "+action.Group+" "+action.Shortcut+aliases).Split(new[]{' ','·','/','…','(',')'},StringSplitOptions.RemoveEmptyEntries);
        return Ranking.Normalize(query).Split(' ',StringSplitOptions.RemoveEmptyEntries).All(term=>words.Any(word=>word.StartsWith(term,StringComparison.Ordinal)))?350:int.MinValue;
    }
    void Search_Changed(object sender,TextChangedEventArgs e)=>Refresh();
    void Run(PanelAction entry)
    {
        chose=true;
        // Its row, or the one that opened the submenu it was in.
        var row=Choices.ItemContainerGenerator.ContainerFromItem(entry) as ListBoxItem??openContainer;
        Close();
        if(row is not null)row.Tag="chosen";
        entry.Run();
    }
    void Execute()
    {
        if(submenuHasKeys&&submenu.Selected is {} chosen)Run(chosen);
        else if(Choices.SelectedItem is PanelAction {Opens:true} menu)OpenSubmenu(menu,true);
        else if(Choices.SelectedItem is PanelAction entry)Run(entry);
    }
    void OpenSubmenu(PanelAction entry,bool withKeys)
    {
        submenuTimer.Stop();
        submenuHasKeys=withKeys;
        if(!ReferenceEquals(openRow,entry))
        {
            if(!open||Choices.ItemContainerGenerator.ContainerFromItem(entry) is not ListBoxItem container)return;
            if(openContainer is not null)openContainer.Tag=null;
            PanelAction.ShareIcons(entry.Children!);
            openRow=entry;openContainer=container;container.Tag="open";
            submenu.Open(this,container,entry.Children!,(Style)FindResource("LiquidActionItem"));
        }
        submenu.ClearSelection();
        if(withKeys)submenu.Select(1);
    }
    void CloseSubmenu(bool atOnce=false)
    {
        submenuHasKeys=false;
        if(openRow is null)return;
        openRow=null;
        if(openContainer is not null)openContainer.Tag=null;
        openContainer=null;
        submenu.Close(atOnce);
    }
    void Choices_MouseMove(object sender,MouseEventArgs e)
    {
        if(ItemsControl.ContainerFromElement(Choices,(DependencyObject)e.OriginalSource) is not ListBoxItem {DataContext:PanelAction hovered})return;
        if(ReferenceEquals(hovered,openRow)||openRow is null&&!hovered.Opens){submenuTimer.Stop();nextRow=null;return;}
        if(submenuTimer.IsEnabled&&ReferenceEquals(hovered,nextRow))return;
        // An open submenu waits a little longer, so the pointer can reach it across other rows.
        nextRow=hovered;submenuTimer.Stop();submenuTimer.Interval=TimeSpan.FromMilliseconds(openRow is null?150:200);submenuTimer.Start();
    }
    void Choice_Click(object sender,MouseButtonEventArgs e)
    {
        DependencyObject? node=e.OriginalSource as DependencyObject;
        while(node is not null&&node is not ListBoxItem)node=node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        if(node is ListBoxItem {DataContext:PanelAction clicked}){if(clicked.Opens)OpenSubmenu(clicked,false);else Run(clicked);}
    }
    void Panel_KeyDown(object sender,KeyEventArgs e)
    {
        motion?.Stop();
        if(submenuHasKeys&&e.Key is Key.Left or Key.Escape){e.Handled=true;CloseSubmenu();return;}
        if(submenuHasKeys&&e.Key is Key.Up or Key.Down){e.Handled=true;submenu.Select(e.Key==Key.Down?1:-1);return;}
        if(e.Key==Key.Right&&!submenuHasKeys&&Choices.SelectedItem is PanelAction {Opens:true} opening){e.Handled=true;OpenSubmenu(opening,true);return;}
        if(e.Key==Key.Escape||(e.Key==Key.K&&Keyboard.Modifiers==ModifierKeys.Control)){e.Handled=true;Close();return;}
        if(actions.FirstOrDefault(a=>a.Matches(e)) is { } shortcut){e.Handled=true;Close();shortcut.Run();return;}
        if(e.Key==Key.Enter){e.Handled=true;Execute();return;}
        if(e.Key is Key.Down or Key.Up or Key.PageDown or Key.PageUp)
        {
            e.Handled=true;CloseSubmenu();
            if(Choices.Items.Count>0)
            {
                int step=e.Key switch{Key.Down=>1,Key.Up=>-1,Key.PageDown=>5,_=>-5};
                int current=Choices.SelectedIndex<0?0:Choices.SelectedIndex;
                Choices.SelectedIndex=Math.Clamp(current+step,0,Choices.Items.Count-1);
                Choices.ScrollIntoView(Choices.SelectedItem);
            }
            return;
        }
        if(e.Key is Key.Home or Key.End && (Choices.IsKeyboardFocusWithin || Search.Text.Length==0))
        {
            e.Handled=true;
            if(Choices.Items.Count>0)
            {
                Choices.SelectedIndex=e.Key==Key.Home?0:Choices.Items.Count-1;
                Choices.ScrollIntoView(Choices.SelectedItem);
            }
            return;
        }
        if(!Search.IsKeyboardFocusWithin&&Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift&&e.Key!=Key.Tab)
        {
            Search.Focus();
            Keyboard.Focus(Search);
        }
    }
}
