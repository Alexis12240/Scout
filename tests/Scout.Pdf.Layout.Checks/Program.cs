using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

internal static class Program
{
 [STAThread] static void Main()
 {
  var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../src/Scout.App"));
  XNamespace w="http://schemas.microsoft.com/winfx/2006/xaml/presentation",x="http://schemas.microsoft.com/winfx/2006/xaml";
  var app=new Application();var resources=XDocument.Load(Path.Combine(root,"App.xaml")).Descendants(w+"ResourceDictionary").First();
  resources.SetAttributeValue(XNamespace.Xmlns+"x",x.NamespaceName);
  foreach(var source in resources.Descendants().Attributes("Source"))source.Value=new Uri(Path.Combine(root,source.Value)).AbsoluteUri;
  app.Resources=(ResourceDictionary)XamlReader.Parse(resources.ToString());
  var xml=XDocument.Load(Path.Combine(root,"VistaPrevia","PreviewView.xaml"));xml.Root!.Attribute(x+"Class")!.Remove();
  xml.Root.SetAttributeValue(XNamespace.Xmlns+"local","clr-namespace:Scout;assembly=Scout.Pdf.Layout.Checks");
  var events=new[]{"Click","KeyDown","SizeChanged","ScrollChanged","SelectionChanged","MediaOpened","MediaFailed","MediaEnded","ValueChanged"};
  foreach(var attr in xml.Descendants().Attributes().Where(a=>events.Contains(a.Name.LocalName.Split('.').Last())).ToArray())attr.Remove();
  // The player has its own checks, and its class is not in this program.
  xml.Descendants().Where(e=>e.Name.LocalName=="VideoStage").Remove();
  var preview=(UserControl)XamlReader.Parse(xml.ToString());
  var sidebar=(TabControl)preview.FindName("PdfSidebar");sidebar.Visibility=Visibility.Visible;sidebar.SelectedIndex=1;
  ((Grid)preview.FindName("PdfPanel")).Visibility=Visibility.Visible;
  ((TextBlock)preview.FindName("PdfNoBookmarks")).Visibility=Visibility.Collapsed;
  var column=(ColumnDefinition)preview.FindName("PdfSidebarColumn");
  var list=(ListBox)preview.FindName("PdfBookmarks");
  var rows=Enumerable.Range(0,40).Select(i=>new OutlineRow(i%5==0?"Chapter 12: Electronics Tutorial and practical circuits":"High-powered Crystal Set and Self-Powered Generator: detailed assembly instructions for long document headings", i*19+1,i%5)).ToArray();
  list.ItemsSource=rows;preview.Width=800;preview.Height=620;
  foreach(var width in new[]{180,250})
  {
   column.Width=new GridLength(width);
   for(int pass=0;pass<3;pass++){preview.Measure(new Size(800,620));preview.Arrange(new Rect(0,0,800,620));preview.UpdateLayout();}
   var viewer=Find<ScrollViewer>(list).First();
   viewer.ScrollToTop();list.UpdateLayout();
   if(ScrollViewer.GetHorizontalScrollBarVisibility(list)!=ScrollBarVisibility.Disabled||viewer.ComputedHorizontalScrollBarVisibility!=Visibility.Collapsed||viewer.HorizontalOffset>.1)throw new Exception("PDF outline still scrolls horizontally.");
   var title=Find<TextBlock>(list).First(t=>t.Text==rows[0].Title);
   if(title.TextWrapping!=TextWrapping.Wrap||title.ActualHeight<25||title.ActualWidth>list.ActualWidth)throw new Exception("Long outline title does not wrap within the sidebar.");
   if(!Find<TextBlock>(list).Any(t=>t.Text=="Pág. 1"))throw new Exception("Outline page hint is missing.");
   list.SelectedItem=rows[20];list.ScrollIntoView(rows[20]);list.UpdateLayout();
   if(!ReferenceEquals(list.SelectedItem,rows[20])||viewer.VerticalOffset<=0)throw new Exception("Outline selection/vertical navigation failed.");
   viewer.ScrollToTop();list.UpdateLayout();
   var bitmap=new RenderTargetBitmap(800,620,96,96,PixelFormats.Pbgra32);bitmap.Render(preview);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var file=File.Create(Path.Combine(AppContext.BaseDirectory,$"pdf-outline-{width}.png")))encoder.Save(file);
   Console.WriteLine($"PASS shipped PDF outline at {width} DIP: wrapped headings, page labels, bounded vertical-only scrolling, selectable rows.");
  }
  app.Shutdown();
 }
 static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
 {
  for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is T match)yield return match;foreach(var descendant in Find<T>(child))yield return descendant;}
 }
}
internal sealed record OutlineRow(string Title,int Page,int Depth)
{
 public string PageLabel=>$"Pág. {Page}";
 public Thickness Indent=>new(Math.Clamp(Depth,0,4)*8,0,0,0);
 public FontWeight TitleWeight=>Depth==0?FontWeights.SemiBold:FontWeights.Normal;
}
