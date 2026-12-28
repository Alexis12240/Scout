using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Media;
using Scout.Glass;
namespace Scout;
/// <summary>A small window that floats: a confirmation or the menu of the tray. It has the curve and the edge of the other
/// pieces of Scout, so it paints its own transparency. Windows blurs nothing behind it, and that is why it is almost solid.</summary>
internal class MaterialWindow : Window
{
    /// <summary>Room around the piece for its shadow, on every side of the window.</summary>
    internal const double Halo=12;
    // Black that opens to a dark grey. It does not follow the transparency setting: without a blur, less than this cannot be read.
    static readonly LinearGradientBrush Dark=MakeDark();
    readonly ContactShadow shadow=new();
    readonly GlassRim rim=new(){Top=GlassRim.PanelTop};
    internal Border Surface { get; }=new();
    /// <summary>The grey of the menus instead of the black of the dialogs.</summary>
    protected bool LikeMenus { get;init; }
    bool requested,configured,refreshQueued;
    int tint=70;
    internal MaterialWindow(double radius=23)
    {
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;ShowInTaskbar=false;
        PerPixelAlpha.Prepare(this);
        Background=Brushes.Transparent;
        shadow.Radius=rim.Radius=radius;Surface.CornerRadius=new CornerRadius(radius);
        var piece=new Grid{Margin=new Thickness(Halo)};
        piece.Children.Add(shadow);piece.Children.Add(Surface);piece.Children.Add(rim);
        Content=piece;
    }
    static LinearGradientBrush MakeDark()
    {
        var brush=new LinearGradientBrush(new GradientStopCollection{new(Color.FromArgb(242,0,0,0),0),new(Color.FromArgb(242,0,0,0),.18),new(Color.FromArgb(235,10,10,12),.45),new(Color.FromArgb(230,30,30,34),1)},new Point(0,0),new Point(0,1));
        brush.Freeze();return brush;
    }
    internal void SetMaterial(bool useGlass,int glassTint)
    {
        requested=useGlass;tint=glassTint;configured=true;
        bool glass=WindowMaterial.Apply(this,requested,tint,out _),contrast=ThemePalette.HighContrast||SystemParameters.HighContrast;
        Background=Brushes.Transparent;
        if(glass&&ThemePalette.IsDark&&!LikeMenus)Surface.Background=Dark;
        else if(glass)Surface.SetResourceReference(Border.BackgroundProperty,"MenuBrush");
        else Surface.Background=WindowMaterial.Tint(false,tint,0);
        // Light cannot be seen over white: there it has the edge of the light menus.
        bool lit=ThemePalette.IsDark&&!contrast;
        rim.Visibility=lit?Visibility.Visible:Visibility.Collapsed;rim.Flat=!glass;
        Surface.BorderThickness=new Thickness(lit?0:contrast?2:1);
        Surface.SetResourceReference(Border.BorderBrushProperty,"MenuRim");
        shadow.InvalidateVisual();
    }
    void RefreshMaterial()
    {
        if(!configured||refreshQueued)return;
        refreshQueued=true;
        Dispatcher.BeginInvoke(new Action(()=>{refreshQueued=false;if(IsVisible)SetMaterial(requested,tint);}),System.Windows.Threading.DispatcherPriority.Render);
    }
    protected override void OnActivated(EventArgs e){base.OnActivated(e);RefreshMaterial();}
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var source=HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        source.CompositionTarget.BackgroundColor=Colors.Transparent;
        PerPixelAlpha.Attach(this,source);
        source.AddHook((IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)=>
        {
            if(message==0x1A||message==0x31A||message==0x320)RefreshMaterial();
            return IntPtr.Zero;
        });
    }
}
internal sealed class TrayPopup : MaterialWindow
{
    /// <summary>The curve of the other menus.</summary>
    internal const double Corner=19;
    /// <summary>Between its edge and its lines, whose corner shares the centre of the menu's.</summary>
    internal const double Edge=8;
    bool closing;
    internal TrayPopup():base(Corner){LikeMenus=true;Surface.Padding=new Thickness(Edge);}
    internal void Dismiss(){if(!closing)Close();}
    // The room of the shadow belongs to the window, and a click there is a click outside the menu.
    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if(!new Rect(Surface.RenderSize).Contains(e.GetPosition(Surface))){e.Handled=true;Dismiss();}
    }
    protected override void OnClosing(CancelEventArgs e)
    {
        closing=true;
        base.OnClosing(e);
        if(e.Cancel)closing=false;
    }
}
