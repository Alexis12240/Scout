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
    /// <summary>The same row height as the other menus of Scout.</summary>
    const double TrayRow=36;
    /// <summary>Its lines are short and never cut, so it grows as much as they do.</summary>
    internal static double TrayWidth=>250*Glass.TextScale.Current;
    /// <summary>Inside a menu WPF dresses its lines in the classic style unless they bring their own.</summary>
    internal static Separator TrayLine()=>new(){Style=(Style)Application.Current.FindResource(typeof(Separator))};
    internal static MenuItem TrayRowItem(string label,bool main=false)
    {
        var row=new MenuItem{MinHeight=TrayRow,Padding=new Thickness(12,0,12,0),
            Header=new TextBlock{Text=label,FontSize=14.5,FontWeight=main?FontWeights.Medium:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center}.UseTheme(TextBlock.ForegroundProperty,"Ink")};
        row.Loaded+=(_,_)=>{if(row.Template?.FindName("MenuChrome",row) is Border chrome)chrome.CornerRadius=new CornerRadius(TrayPopup.Corner-TrayPopup.Edge);};
        return row;
    }
    TrayPopup? trayMenu;
    void ShowTrayMenu()
    {
        if(exiting)return;
        trayMenu?.Dismiss();
        var popup=new TrayPopup{Title=UiText.Get(UiStrings.TrayTitle),Width=TrayWidth+2*MaterialWindow.Halo,SizeToContent=SizeToContent.Height,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,Style=(Style)Application.Current.FindResource("ScoutWindow")};
        Glass.TextScale.SetFactor(popup.Surface,Glass.TextScale.Current);
        popup.UseTheme(Control.ForegroundProperty,"Ink");
        popup.Surface.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,"Ink");
        var menu=new Menu{IsMainMenu=false,Background=Brushes.Transparent}.UseTheme(Control.ForegroundProperty,"Ink");
        var itemsPanel=new FrameworkElementFactory(typeof(StackPanel));menu.ItemsPanel=new ItemsPanelTemplate(itemsPanel);
        popup.Surface.Child=new ScrollViewer{Content=menu,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        Glass.ScrollEdge.SetSize(popup,16);
        trayMenu=popup;
        void Add(UiString label,Action action,bool main=false)
        {
            var item=TrayRowItem(UiText.Get(label),main);item.Click+=(_,_)=>{popup.Dismiss();action();};menu.Items.Add(item);
        }
        void OpenDialog(Action action){ShowScout();action();}
        Add(UiStrings.TrayOpen,ShowScout,main:true);
        Add(UiStrings.StatusPage,()=>OpenDialog(ShowDiagnostics));
        Add(UiStrings.TrayStorage,()=>OpenDialog(()=>OpenPreferences(PreferenceSection.Storage)));
        Add(UiStrings.TrayFavorites,()=>OpenDialog(async()=>await ManageFavorites()));
        Add(UiStrings.TrayAppearance,()=>OpenDialog(()=>OpenPreferences(PreferenceSection.Appearance)));
        Add(UiStrings.TrayFolders,()=>OpenDialog(async()=>await ChooseFolders()));
        menu.Items.Add(TrayLine());
        Add(indexingBusy ? UiStrings.TrayUpdating : UiStrings.TrayUpdate,()=>OpenDialog(async()=>{paused=false;await IndexNow();}));
        foreach(var control in SemanticControls())Add(control.Label,control.ShowsScout?()=>OpenDialog(control.Run):control.Run);
        menu.Items.Add(TrayLine());
        string version=typeof(MainWindow).Assembly.GetName().Version?.ToString(3)??"";
        var count=TrayRowItem(UiText.Get(UiStrings.TrayCount,version,indexCount));count.IsEnabled=false;menu.Items.Add(count);
        Add(UiStrings.AboutTitle,()=>OpenDialog(ShowScoutInformation));
        Add(UiStrings.TrayExit,AskToExit);
        popup.Closed+=(_,_)=>{if(ReferenceEquals(trayMenu,popup))trayMenu=null;};
        popup.Deactivated+=(_,_)=>popup.Dismiss();
        popup.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){popup.Dismiss();e.Handled=true;}};
        var handle=new System.Windows.Interop.WindowInteropHelper(popup).EnsureHandle();
        var source=System.Windows.Interop.HwndSource.FromHwnd(handle);
        var screen=System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        var transform=source.CompositionTarget.TransformFromDevice;
        var area=screen.WorkingArea;var corner=transform.Transform(new Point(area.Left,area.Top));var end=transform.Transform(new Point(area.Right,area.Bottom));
        var cursor=System.Windows.Forms.Cursor.Position;var point=transform.Transform(new Point(cursor.X,cursor.Y));
        const double halo=MaterialWindow.Halo;
        popup.MaxHeight=end.Y-corner.Y+2*halo;
        ((FrameworkElement)popup.Content).Measure(new Size(popup.Width,popup.MaxHeight));
        popup.Left=Math.Clamp(point.X,corner.X,Math.Max(corner.X,end.X-popup.Width+2*halo))-halo;
        popup.Top=Math.Clamp(point.Y,corner.Y,Math.Max(corner.Y,end.Y-((FrameworkElement)popup.Content).DesiredSize.Height+2*halo))-halo;
        popup.Show();popup.Activate();
        menu.Focus();menu.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }
}
