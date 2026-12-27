using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    TrayPopup? trayMenu;
    void ShowTrayMenu()
    {
        if(exiting)return;
        trayMenu?.Dismiss();
        // A composed HWND supports DWM acrylic; WPF's layered Popup does not.
        var popup=new TrayPopup{Title=UiText.Get(UiStrings.TrayTitle),Width=250,SizeToContent=SizeToContent.Height,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,Style=(Style)Application.Current.FindResource("ScoutWindow")};
        popup.UseTheme(Control.ForegroundProperty,"Ink");
        popup.Surface.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,"Ink");
        var menu=new Menu{IsMainMenu=false,Background=Brushes.Transparent}.UseTheme(Control.ForegroundProperty,"Ink");
        var itemsPanel=new FrameworkElementFactory(typeof(StackPanel));menu.ItemsPanel=new ItemsPanelTemplate(itemsPanel);
        popup.Surface.Padding=new Thickness(5);
        popup.Surface.Child=new ScrollViewer{Content=menu,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        Glass.ScrollEdge.SetSize(popup,16);
        trayMenu=popup;
        var brand=new DockPanel{Margin=new Thickness(10,8,10,10)};
        var image=new Image{Source=BrandImage.Source,Width=28,Height=28,Margin=new Thickness(0,0,10,0)};brand.Children.Add(image);
        var description=new StackPanel();description.Children.Add(new TextBlock{Text="Scout",FontSize=15}.UseTheme(TextBlock.ForegroundProperty,"Ink"));description.Children.Add(new TextBlock{Text=UiText.Get(UiStrings.TrayDescription),FontSize=11}.UseTheme(TextBlock.ForegroundProperty,"Muted"));brand.Children.Add(description);
        menu.Items.Add(new MenuItem{Header=brand,IsHitTestVisible=false,Focusable=false,Padding=new Thickness(0)});
        void Add(UiString label,string iconKey,Action action)
        {
            var panel=new DockPanel();
            var icon=new Path{Data=(Geometry)Application.Current.FindResource(iconKey),Width=16,Height=16,Stretch=Stretch.Uniform,StrokeThickness=1.5,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round,Margin=new Thickness(0,0,12,0)}.UseTheme(Path.StrokeProperty,"Muted");
            panel.Children.Add(icon);panel.Children.Add(new TextBlock{Text=UiText.Get(label),VerticalAlignment=VerticalAlignment.Center}.UseTheme(TextBlock.ForegroundProperty,"Ink"));
            var item=new MenuItem{Header=panel};item.Click+=(_,_)=>{popup.Dismiss();action();};menu.Items.Add(item);
        }
        void OpenDialog(Action action){ShowScout();action();}
        Add(UiStrings.TrayOpen,"LauncherIcon",ShowScout);
        Add(UiStrings.TrayDiagnostics,"ActivityIcon",()=>OpenDialog(ShowDiagnostics));
        Add(UiStrings.TrayStorage,"MemoryIcon",()=>OpenDialog(()=>OpenPreferences(PreferenceSection.Storage)));
        Add(UiStrings.TrayFavorites,"PinIcon",()=>OpenDialog(async()=>await ManageFavorites()));
        Add(UiStrings.TrayAppearance,"SettingsIcon",()=>OpenDialog(Preferences));
        Add(UiStrings.TrayFolders,"FolderIcon",()=>OpenDialog(async()=>await ChooseFolders()));
        menu.Items.Add(new Separator());
        Add(indexingBusy ? UiStrings.TrayUpdating : UiStrings.TrayUpdate,"ReloadIcon",()=>OpenDialog(async()=>{paused=false;await IndexNow();}));
        foreach(var control in SemanticControls())Add(control.Label,control.Icon,control.ShowsScout?()=>OpenDialog(control.Run):control.Run);
        menu.Items.Add(new Separator());
        string version=typeof(MainWindow).Assembly.GetName().Version?.ToString(3)??"";
        menu.Items.Add(new MenuItem{Header=UiText.Get(UiStrings.TrayCount,version,indexCount),IsEnabled=false,FontSize=11}.UseTheme(Control.ForegroundProperty,"Muted"));
        Add(UiStrings.AboutTitle,"InfoIcon",()=>OpenDialog(ShowScoutInformation));
        Add(UiStrings.TrayExit,"ExitIcon",ExitScout);
        popup.Closed+=(_,_)=>{if(ReferenceEquals(trayMenu,popup))trayMenu=null;};
        popup.Deactivated+=(_,_)=>popup.Dismiss();
        popup.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){popup.Dismiss();e.Handled=true;}};
        var handle=new System.Windows.Interop.WindowInteropHelper(popup).EnsureHandle();
        var source=System.Windows.Interop.HwndSource.FromHwnd(handle);
        var screen=System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        var transform=source.CompositionTarget.TransformFromDevice;
        var area=screen.WorkingArea;var corner=transform.Transform(new Point(area.Left,area.Top));var end=transform.Transform(new Point(area.Right,area.Bottom));
        var cursor=System.Windows.Forms.Cursor.Position;var point=transform.Transform(new Point(cursor.X,cursor.Y));
        popup.MaxHeight=end.Y-corner.Y;
        ((FrameworkElement)popup.Content).Measure(new Size(250,popup.MaxHeight));
        popup.Left=Math.Clamp(point.X,corner.X,Math.Max(corner.X,end.X-250));
        popup.Top=Math.Clamp(point.Y,corner.Y,Math.Max(corner.Y,end.Y-((FrameworkElement)popup.Content).DesiredSize.Height));
        popup.Show();popup.Activate();
        menu.Focus();menu.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }
}
