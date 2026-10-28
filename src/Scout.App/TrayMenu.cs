using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
namespace Scout;
public partial class MainWindow
{
    TrayPopup? trayMenu;
    void ShowTrayMenu()
    {
        if(exiting)return;
        trayMenu?.Dismiss();
        // A composed HWND supports DWM acrylic; WPF's layered Popup does not.
        var popup=new TrayPopup{Title="Scout · Bandeja",Width=250,SizeToContent=SizeToContent.Height,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,Style=(Style)Application.Current.FindResource("ScoutWindow")};
        var menu=new Menu{IsMainMenu=false,Background=Brushes.Transparent};
        var itemsPanel=new FrameworkElementFactory(typeof(StackPanel));menu.ItemsPanel=new ItemsPanelTemplate(itemsPanel);
        popup.Surface.Padding=new Thickness(5);
        popup.Surface.Child=new ScrollViewer{Content=menu,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        trayMenu=popup;
        var brand=new DockPanel{Margin=new Thickness(10,8,10,10)};
        var image=new Image{Source=BrandImage.Source,Width=28,Height=28,Margin=new Thickness(0,0,10,0)};brand.Children.Add(image);
        var description=new StackPanel();description.Children.Add(new TextBlock{Text="Scout",FontSize=15,Foreground=Brushes.White});description.Children.Add(new TextBlock{Text="Lanzador y búsqueda local",FontSize=11,Foreground=Brushes.LightGray});brand.Children.Add(description);
        menu.Items.Add(new MenuItem{Header=brand,IsHitTestVisible=false,Focusable=false,Padding=new Thickness(0)});
        void Add(string label,string iconKey,Action action)
        {
            var panel=new DockPanel();
            var icon=new Path{Data=(Geometry)Application.Current.FindResource(iconKey),Width=16,Height=16,Stretch=Stretch.Uniform,Stroke=Brushes.LightGray,StrokeThickness=1.5,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round,Margin=new Thickness(0,0,12,0)};
            panel.Children.Add(icon);panel.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center});
            var item=new MenuItem{Header=panel};item.Click+=(_,_)=>{popup.Dismiss();action();};menu.Items.Add(item);
        }
        void OpenDialog(Action action){ShowScout();action();}
        Add("Abrir Scout","LauncherIcon",ShowScout);
        Add("Progreso y diagnóstico","InfoIcon",()=>OpenDialog(ShowDiagnostics));
        Add("Almacenamiento","MemoryIcon",()=>OpenDialog(()=>ShowInternalPage("Almacenamiento",new StorageView())));
        Add("Gestionar favoritos…","PaintIcon",()=>OpenDialog(async()=>await ManageFavorites()));
        Add("Apariencia y atajo…","SettingsIcon",()=>OpenDialog(Preferences));
        Add("Carpetas de proyectos…","FolderIcon",()=>OpenDialog(async()=>await ChooseFolders()));
        menu.Items.Add(new Separator());
        Add(indexingBusy ? "Actualizando índice…" : "Actualizar índice","ReloadIcon",()=>OpenDialog(async()=>{paused=false;await IndexNow();}));
        Add("Indexar por significado","BrainIcon",()=>OpenDialog(async()=>await IndexSemantic()));
        Add("Cancelar tarea semántica","StopIcon",StopSemanticIndexing);
        Add("Liberar modelo de memoria","MemoryIcon",()=>
        {
            if(semanticBusy||queryBusy){OpenDialog(()=>Notify("Cancela o espera la tarea semántica antes de liberar el modelo."));return;}
            ReleaseWorker();
        });
        menu.Items.Add(new Separator());
        string version=typeof(MainWindow).Assembly.GetName().Version?.ToString(3)??"";
        menu.Items.Add(new MenuItem{Header=$"Scout {version} · {indexCount:N0} archivos",IsEnabled=false,FontSize=11});
        Add("Acerca de Scout","InfoIcon",()=>OpenDialog(ShowScoutInformation));
        Add("Salir de Scout","ExitIcon",ExitScout);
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
