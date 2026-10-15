using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

// Measure the shipped XAML offscreen. No MainWindow, hooks, settings or indexes.
internal static class Program
{
    [STAThread]
    static void Main()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../src/Scout.App"));
        XNamespace w="http://schemas.microsoft.com/winfx/2006/xaml/presentation",x="http://schemas.microsoft.com/winfx/2006/xaml";
        var application=new Application();
        var resources=XDocument.Load(Path.Combine(root,"App.xaml")).Descendants(w+"ResourceDictionary").First();
        resources.SetAttributeValue(XNamespace.Xmlns+"x",x.NamespaceName);
        foreach(var source in resources.Descendants().Attributes("Source"))source.Value=new Uri(Path.Combine(root,source.Value)).AbsoluteUri;
        application.Resources=(ResourceDictionary)XamlReader.Parse(resources.ToString());
        var xml=XDocument.Load(Path.Combine(root,"ActionPanel.xaml"));
        xml.Root!.Attribute(x+"Class")!.Remove();
        foreach(var attr in xml.Descendants().Attributes().Where(a=>a.Name.LocalName is "PreviewKeyDown" or "MouseLeftButtonUp" or "TextChanged").ToList())attr.Remove();
        var panel=(UserControl)XamlReader.Parse(xml.ToString());
        panel.Width=732;panel.MaxHeight=360;
        var choices=(ListBox)panel.FindName("Choices");choices.MaxHeight=260;
        ((TextBlock)panel.FindName("Heading")).Text="Scout · Opciones";
        ListCollectionView Items(int count)
        {
            var rows=Enumerable.Range(1,count).Select(i=>new ActionRow(i<6?"General":"Índice",$"Acción {i}",Geometry.Parse("M 2,2 L 14,14"))).ToList();
            var view=new ListCollectionView(rows);view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));return view;
        }
        double Layout(int count)
        {
            choices.ItemsSource=Items(count);panel.InvalidateMeasure();
            // Group containers can invalidate measure once their templates materialize.
            for(int pass=0;pass<3;pass++){panel.Measure(new Size(panel.Width,panel.MaxHeight));panel.Arrange(new Rect(new Point(),panel.DesiredSize));panel.UpdateLayout();}
            return panel.DesiredSize.Height;
        }
        var longHeight=Layout(20);
        if(longHeight>360||choices.ActualHeight>260)throw new Exception("Long menu exceeded its scroll bounds.");
        var shortHeight=Layout(1);
        if(shortHeight>=longHeight-50)throw new Exception("Filtered menu kept unnecessary empty height.");
        var emptyHeight=Layout(0);
        if(emptyHeight>shortHeight)throw new Exception("Empty menu unexpectedly grew.");
        Layout(20);
        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(panel.ActualWidth),(int)Math.Ceiling(panel.ActualHeight),96,96,PixelFormats.Pbgra32);
        bitmap.Render(panel);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var output=Path.Combine(AppContext.BaseDirectory,"action-panel.png");using(var stream=File.Create(output))encoder.Save(stream);
        Console.WriteLine($"PASS shipped WPF menu: long {longHeight:F1}, filtered {shortHeight:F1}, empty {emptyHeight:F1} DIP; scrolling bounded.");
        Console.WriteLine("Offscreen render: "+output);
        application.Shutdown();
    }
    public record ActionRow(string Group,string Label,Geometry Icon){public string Shortcut=>"";}
}
