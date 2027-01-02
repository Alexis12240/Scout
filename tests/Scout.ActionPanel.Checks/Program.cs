using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

internal static class Program
{
 [STAThread]static void Main()
 {
  var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../src/Scout.App"));
  XNamespace w="http://schemas.microsoft.com/winfx/2006/xaml/presentation",x="http://schemas.microsoft.com/winfx/2006/xaml";
  var app=new Application();
  var resources=XDocument.Load(Path.Combine(root,"App.xaml")).Descendants(w+"ResourceDictionary").First();resources.SetAttributeValue(XNamespace.Xmlns+"x",x.NamespaceName);
  foreach(var source in resources.Descendants().Attributes("Source"))source.Value=new Uri(Path.Combine(root,source.Value)).AbsoluteUri;
  resources.Elements(w+"BitmapImage").Remove();resources.Elements(w+"FontFamily").Single().Remove();
  app.Resources=(ResourceDictionary)XamlReader.Parse(resources.ToString());app.Resources["UiFont"]=new FontFamily(new Uri(Path.Combine(root,"Assets/Fonts/")),"./#Inter");
  var xml=XDocument.Load(Path.Combine(root,"Piezas","ActionPanel.xaml"));xml.Root!.Attribute(x+"Class")!.Remove();
  foreach(var attribute in xml.Descendants().Attributes().Where(a=>a.Name.LocalName is "PreviewKeyDown" or "MouseLeftButtonUp" or "TextChanged").ToArray())attribute.Remove();
  var panel=(UserControl)XamlReader.Parse(xml.ToString());panel.MaxHeight=360;
  var heading=(TextBlock)panel.FindName("Heading");heading.Text="Scout · Opciones";
  var search=(TextBox)panel.FindName("Search");var frame=(Border)panel.FindName("SearchFrame");var list=(ListBox)panel.FindName("Choices");list.MaxHeight=214;
  var surface=new Border{Background=(Brush)app.Resources["SurfaceBrush"],Child=panel};
  var host=new Window{Content=surface,WindowStyle=WindowStyle.None};new System.Windows.Interop.WindowInteropHelper(host).EnsureHandle();
  var labels=new[]{"Gestionar favoritos…","Progreso y diagnóstico…","Almacenamiento…","Preferencias · Apariencia y atajo…","Centrar ventana","Carpetas de proyectos…","Actualizar índice","Indexar por significado","Salir de Scout"};
  var icons=new[]{"PaintIcon","InfoIcon","MemoryIcon","SettingsIcon","CenterIcon","FolderIcon","ReloadIcon","BrainIcon","ExitIcon"};
  void Items(int count)
  {
   var rows=Enumerable.Range(0,count).Select(i=>new ActionRow(labels[i%labels.Length],i<5?"General":"Índice",(Geometry)app.Resources[icons[i%icons.Length]],i==3?"Ctrl ,":"")).ToList();
   var view=new ListCollectionView(rows);view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));list.ItemsSource=view;if(count>0)list.SelectedIndex=0;
  }
  foreach(var width in new[]{340d,732d})foreach(var color in new[]{"Amber","ShellViolet"})
  {
   Scout.AccentTheme.Apply(app.Resources,color);panel.Width=width;Items(20);Layout();
   if(panel.DesiredSize.Height>360||list.ActualHeight>214||frame.ActualHeight!=36)throw new Exception("Límites o tamaño de filtro incorrectos.");
   if(frame.TranslatePoint(new Point(),panel).Y<=heading.TranslatePoint(new Point(),panel).Y||list.TranslatePoint(new Point(),panel).Y<frame.TranslatePoint(new Point(0,frame.ActualHeight),panel).Y)throw new Exception("El filtro no está sobre las acciones.");
   if(search.BorderThickness!=new Thickness(0))throw new Exception("Entrada anidada conserva doble contorno.");
   Save($"actions-{color}-{width}");
   Items(1);Layout();double single=panel.DesiredSize.Height;
   Items(0);search.Text="sin coincidencia";Layout();
   if(list.Visibility!=Visibility.Collapsed||panel.DesiredSize.Height>single||heading.Text!="Scout · Opciones")throw new Exception("Vacío pierde contexto o conserva espacio sobrante.");
   Save($"actions-empty-{color}-{width}");search.Clear();
   Console.WriteLine($"PASS acciones {color}, {width} DIP: filtro superior36, lista acotada, sin doble marco y vacío compacto con contexto.");
  }
  var backing=(Border)panel.FindName("PanelSurface");
  panel.Width=340;Items(20);surface.Background=Brushes.Magenta;Layout();
  CheckPixel(Colors.Magenta,"Compacto transparente no conserva la superficie del shell.");
  backing.SetResourceReference(Border.BackgroundProperty,"RaisedBrush");Layout();
  CheckPixel(((SolidColorBrush)app.Resources["RaisedBrush"]).Color,"Overlay deja ver los resultados inferiores.");
  var originalRaised=app.Resources["RaisedBrush"];app.Resources["RaisedBrush"]=Brushes.DarkSlateGray;Layout();
  CheckPixel(Colors.DarkSlateGray,"Overlay no actualiza su recurso dinámico.");
  backing.Background=Brushes.Transparent;app.Resources["RaisedBrush"]=originalRaised;Layout();
  CheckPixel(Colors.Magenta,"Volver a compacto conserva un backing opaco.");
  Console.WriteLine("PASS superficie: compacto transparente, overlay opaco dinámico y regreso sin recurso residual; píxeles con fondo de contraste.");
  host.Close();app.Shutdown();
  void CheckPixel(Color expected,string failure)
  {
   var bitmap=new RenderTargetBitmap(340,350,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);var pixel=new byte[4];bitmap.CopyPixels(new Int32Rect(2,100,1,1),pixel,4,0);if(pixel[0]!=expected.B||pixel[1]!=expected.G||pixel[2]!=expected.R||pixel[3]!=255)throw new Exception(failure);
  }
  void Layout(){for(int pass=0;pass<3;pass++){surface.Measure(new Size(panel.Width,360));surface.Arrange(new Rect(0,0,panel.Width,surface.DesiredSize.Height));surface.UpdateLayout();}}
  void Save(string name)
  {
   var bitmap=new RenderTargetBitmap((int)panel.Width,(int)Math.Ceiling(surface.ActualHeight),96,96,PixelFormats.Pbgra32);bitmap.Render(surface);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,name+".png"));encoder.Save(stream);
  }
 }
 public sealed record ActionRow(string Label,string Group,Geometry Icon,string Shortcut);
}
