using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Scout.Glass;
namespace Scout;

/// <summary>The rows behind one row of the actions panel. It needs a window of its own because it reaches past the edge of
/// the launcher, so its glass only tints: it never bends what is behind.</summary>
public partial class Submenu : Popup
{
    /// <summary>How far it lies over the edge of the menu it comes from.</summary>
    const double Overlap=10;
    /// <summary>What stays in sight of its row, with the arrow, when it has to lie over a wide menu.</summary>
    const double ArrowRoom=40;
    /// <summary>From the top of the window to the first row.</summary>
    const double FirstRow=12+5+1.5;
    const double OpenSeconds=0.12,CloseSeconds=0.08;

    FrameworkElement? menu,row;
    bool toTheLeft;
    int turn;

    internal event Action<PanelAction>? Chosen;
    internal PanelAction? Selected=>Choices.SelectedItem as PanelAction;
    internal bool PointerInside=>IsOpen&&Body.IsMouseOver;

    public Submenu()
    {
        InitializeComponent();
        CustomPopupPlacementCallback=Place;
        Opened+=(_,_)=>{if(PresentationSource.FromVisual(Body) is HwndSource window)(Window.GetWindow(menu!) as MainWindow)?.FollowCapture(window.Handle);};
    }

    internal void Open(FrameworkElement menu,FrameworkElement row,IReadOnlyList<PanelAction> actions,Style rowStyle)
    {
        this.menu=menu;this.row=row;turn++;
        Choices.ItemContainerStyle=rowStyle;Choices.ItemsSource=actions;Choices.SelectedIndex=-1;
        Backing.Background=LiquidBrushes.CreateMenuGlass();
        Backing.BorderBrush=LiquidBrushes.CreateGlassBorder();
        Backing.BorderThickness=new Thickness(LiquidBrushes.IsHighContrast?1:0);
        Rim.Show(LiquidBrushes.IsHighContrast?0:1);
        // Another target makes an open popup find its place again.
        PlacementTarget=row;
        IsOpen=true;
        if(!ScoutMotion.Enabled){Body.BeginAnimation(OpacityProperty,null);Body.Opacity=1;return;}
        var time=TimeSpan.FromSeconds(OpenSeconds);
        var grow=new ScaleTransform(1,1);
        Body.RenderTransform=grow;
        Body.RenderTransformOrigin=new Point(toTheLeft?1:0,0);
        var ease=new QuadraticEase{EasingMode=EasingMode.EaseOut};
        foreach(var axis in new[]{ScaleTransform.ScaleXProperty,ScaleTransform.ScaleYProperty})
            grow.BeginAnimation(axis,new DoubleAnimation(0.96,1,time){EasingFunction=ease});
        Body.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,time){EasingFunction=ease});
    }

    internal void Close(bool atOnce)
    {
        if(!IsOpen)return;
        int mine=++turn;
        if(atOnce||!ScoutMotion.Enabled){IsOpen=false;return;}
        var fade=new DoubleAnimation(0,TimeSpan.FromSeconds(CloseSeconds));
        fade.Completed+=(_,_)=>{if(mine==turn)IsOpen=false;};
        Body.BeginAnimation(OpacityProperty,fade);
    }

    internal void Select(int step)
    {
        if(Choices.Items.Count>0)Choices.SelectedIndex=Math.Clamp(Choices.SelectedIndex+step,0,Choices.Items.Count-1);
    }
    internal void ClearSelection()=>Choices.SelectedIndex=-1;

    CustomPopupPlacement[] Place(Size popup,Size target,Point offset)
    {
        if(menu is null||row is null||row.ActualWidth<=0)return [];
        // The sizes come in screen pixels, without the margin; the point is the corner of the window, margin included.
        double scale=target.Width/row.ActualWidth,margin=Body.Margin.Left;
        double left=row.TranslatePoint(new Point(),menu).X;
        var right=new Point((menu.ActualWidth-left-Overlap-margin)*scale,(1.5-FirstRow)*scale);
        var other=new Point((Overlap-margin-left)*scale-popup.Width,right.Y);
        double edge=row.PointToScreen(new Point()).X+right.X+margin*scale+popup.Width;
        toTheLeft=edge>SystemParameters.VirtualScreenLeft*scale+SystemParameters.VirtualScreenWidth*scale;
        // Over the left edge of a wide menu it would hide the name of its own row.
        if(toTheLeft&&target.Width>popup.Width*2)other.X=target.Width-(ArrowRoom+margin)*scale-popup.Width;
        return toTheLeft?[new(other,PopupPrimaryAxis.Vertical),new(right,PopupPrimaryAxis.Vertical)]:[new(right,PopupPrimaryAxis.Vertical),new(other,PopupPrimaryAxis.Vertical)];
    }

    void Choice_Click(object sender,MouseButtonEventArgs e)
    {
        if(ItemsControl.ContainerFromElement(Choices,(DependencyObject)e.OriginalSource) is ListBoxItem {DataContext:PanelAction action})Chosen?.Invoke(action);
    }
}
