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
    ContextMenu? trayMenu;
    void ShowTrayMenu()
    {
        if(exiting)return;
        if(trayMenu is not null)trayMenu.IsOpen=false;
        var menu=new ContextMenu{MinWidth=250,Placement=PlacementMode.MousePoint};trayMenu=menu;
        var brand=new DockPanel{Margin=new Thickness(10,8,10,10)};
        var image=new Image{Source=BrandImage.Source,Width=28,Height=28,Margin=new Thickness(0,0,10,0)};brand.Children.Add(image);
        var description=new StackPanel();description.Children.Add(new TextBlock{Text="Scout",FontSize=15,Foreground=Brushes.White});description.Children.Add(new TextBlock{Text="Lanzador y búsqueda local",FontSize=11,Foreground=Brushes.LightGray});brand.Children.Add(description);
        menu.Items.Add(new MenuItem{Header=brand,IsHitTestVisible=false,Focusable=false,Padding=new Thickness(0)});
        void Add(string label,string iconKey,Action action)
        {
            var panel=new DockPanel();
            var icon=new Path{Data=(Geometry)Application.Current.FindResource(iconKey),Width=16,Height=16,Stretch=Stretch.Uniform,Stroke=Brushes.LightGray,StrokeThickness=1.5,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round,Margin=new Thickness(0,0,12,0)};
            panel.Children.Add(icon);panel.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center});
            var item=new MenuItem{Header=panel};item.Click+=(_,_)=>action();menu.Items.Add(item);
        }
        void OpenDialog(Action action){ShowScout();action();}
        Add("Abrir Scout","LauncherIcon",ShowScout);
        Add("Progreso y diagnóstico","InfoIcon",()=>OpenDialog(ShowDiagnostics));
        Add("Gestionar favoritos…","PaintIcon",()=>OpenDialog(async()=>await ManageFavorites()));
        Add("Apariencia y atajo…","SettingsIcon",()=>OpenDialog(Preferences));
        Add("Carpetas de proyectos…","FolderIcon",()=>OpenDialog(async()=>await ChooseFolders()));
        menu.Items.Add(new Separator());
        Add(indexingBusy ? "Actualizando índice…" : "Actualizar índice","ReloadIcon",()=>OpenDialog(async()=>{paused=false;await IndexNow();}));
        Add("Indexar por significado","BrainIcon",()=>OpenDialog(async()=>await IndexSemantic()));
        Add("Cancelar tarea semántica","StopIcon",()=>semanticCancellation?.Cancel());
        Add("Liberar modelo de memoria","MemoryIcon",()=>
        {
            if(semanticBusy){OpenDialog(()=>Notify("Cancela o espera la tarea semántica antes de liberar el modelo."));return;}
            semanticWorker?.Dispose();semanticWorker=null;
        });
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem{Header=$"Versión 0.8 · {indexCount:N0} archivos",IsEnabled=false,FontSize=11});
        Add("Acerca de Scout","InfoIcon",()=>OpenDialog(()=>MessageBox.Show(this,"Scout 0.8\nLanzador, Google integrado y búsqueda semántica local opcional.\nVersión de desarrollo sin firma digital de editor.","Scout")));
        Add("Salir de Scout","ExitIcon",ExitScout);
        menu.Closed+=(_,_)=>{if(ReferenceEquals(trayMenu,menu))trayMenu=null;};
        menu.IsOpen=true;
        // Give the popup keyboard focus so Escape and focus loss dismiss it.
        menu.Dispatcher.BeginInvoke(new Action(()=>{if(menu.IsOpen){menu.Focus();menu.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));}}));
    }
}
