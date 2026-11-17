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
        CheckDragTargets(root,w,x);
        CheckStatusView(root,w,x);
        CheckHalo();
        CheckStableResults();
        application.Shutdown();
    }
    static void CheckStableResults()
    {
        var rows=new System.Collections.ObjectModel.ObservableCollection<ResultRow>(Enumerable.Range(0,12).Select(i=>new ResultRow(i.ToString(),"Archivos",i.ToString())));
        var view=new ListCollectionView(rows);view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));
        var list=new ListBox{ItemsSource=view,Width=500,Height=240};
        list.Measure(new Size(500,240));list.Arrange(new Rect(0,0,500,240));list.UpdateLayout();
        var selected=rows[5];list.SelectedItem=selected;int changes=0,resets=0;
        list.SelectionChanged+=(_,_)=>changes++;((System.Collections.Specialized.INotifyCollectionChanged)view).CollectionChanged+=(_,e)=>{if(e.Action==System.Collections.Specialized.NotifyCollectionChangedAction.Reset)resets++;};
        Scout.Core.ResultReconciler.Apply(rows,rows.Select(r=>r with{}).ToArray(),r=>r.Key,(a,b)=>a==b);
        if(changes!=0||resets!=0||!ReferenceEquals(list.SelectedItem,selected))throw new Exception("Unchanged grouped results disturb WPF selection.");
        var next=rows.Reverse().Select(r=>r with{}).ToArray();Scout.Core.ResultReconciler.Apply(rows,next,r=>r.Key,(a,b)=>a==b);list.UpdateLayout();
        if(resets!=0||!ReferenceEquals(list.SelectedItem,selected))throw new Exception("Reordered grouped results reset the view or lose selection.");
        Console.WriteLine("PASS WPF grouped results: repeated snapshots and reordered rows preserve view and selected object without Reset.");
        var ordered=new ListCollectionView(rows);ordered.GroupDescriptions.Add(new PropertyGroupDescription("Group"){CustomSort=new Scout.ResultGroupComparer()});
        // Groups arriving later must outrank existing file groups on the live view.
        rows.Add(new ResultRow("edge","Aplicaciones","Microsoft Edge"));
        rows.Add(new ResultRow("appearance","Scout","Apariencia de Scout"));
        var groups=ordered.Groups!.Cast<CollectionViewGroup>().Select(g=>g.Name.ToString()).ToArray();
        if(groups[0]!="Scout"||groups[1]!="Aplicaciones")throw new Exception("Late commands/apps appear below existing file groups.");
        Console.WriteLine("PASS live group order: Scout and applications added after files appear ahead of them.");
    }
    public record ResultRow(string Key,string Group,string Text);
    static void CheckHalo()
    {
        var halo=new Scout.ActivityHalo{Width=38,Height=38,IsActive=true,Progress=.38};
        halo.Measure(new Size(38,38));halo.Arrange(new Rect(0,0,38,38));
        int Painted()
        {
            var bitmap=new RenderTargetBitmap(38,38,96,96,PixelFormats.Pbgra32);bitmap.Render(halo);
            var pixels=new byte[38*38*4];bitmap.CopyPixels(pixels,38*4,0);return Enumerable.Range(0,38*38).Count(i=>pixels[i*4+3]>0);
        }
        if(halo.IsHitTestVisible||Painted()==0)throw new Exception("Halo missing or blocking drag input.");
        halo.IsActive=false;halo.UpdateLayout();if(Painted()!=0)throw new Exception("Halo remains visible while idle.");
        halo.IsActive=true;halo.IsPaused=true;halo.Progress=double.NaN;halo.UpdateLayout();if(Painted()==0)throw new Exception("Paused halo has invalid geometry.");
        Console.WriteLine("PASS halo: active and paused arc render; idle is empty; drag input is unaffected.");
    }
    static void CheckStatusView(string root,XNamespace w,XNamespace x)
    {
        var xml=XDocument.Load(Path.Combine(root,"StatusView.xaml"));xml.Root!.Attribute(x+"Class")!.Remove();
        // The ring is compiled app code; loose XAML keeps its 72 px footprint.
        foreach(var ring in xml.Descendants().Where(e=>e.Name.LocalName=="StatusRing").ToList())
            ring.ReplaceWith(new XElement(w+"Ellipse",new XAttribute(x+"Name",(string)ring.Attribute(x+"Name")!),new XAttribute("Width",72),new XAttribute("Height",72),new XAttribute("Stroke","Gray"),new XAttribute("StrokeThickness",7)));
        var panel=(UserControl)XamlReader.Parse(xml.ToString());
        foreach(var (prefix,title,headline,detail) in new[]{("File","Contenido de archivos","Leyendo contenido","1.240 de 27.819 archivos leídos\nRevisión de cambios: 91%"),("Semantic","Búsqueda por significado","Esperando texto","4 de 4 documentos\nFaltan 26.579 archivos por leer"),("Media","Imágenes, PDF y audio","Pendiente","4.829 archivos guardados\nPDF: 50% de las páginas\nAudio y video: 99%")})
        {((TextBlock)panel.FindName(prefix+"Title")).Text=title;((TextBlock)panel.FindName(prefix+"Headline")).Text=headline;((TextBlock)panel.FindName(prefix+"Detail")).Text=detail;}
        ((TextBlock)panel.FindName("EngineLine")).Text="Motor: CUDA · NVIDIA GeForce RTX 3060 Laptop GPU · Modo: Máximo rendimiento · Memoria: 2622 MB";
        foreach(var (name,text) in new[]{("Phase","Indexación semántica activa"),("FileState","38.753 archivos · índice actualizado"),("SemanticState","4.099 documentos completos · 61.164 fragmentos completos\n3.570 fragmentos recuperables · procesando documento"),("EngineState","CUDA · NVIDIA GeForce RTX 3060 Laptop GPU\nModo: Máximo rendimiento\nRAM del árbol: 2.622 MB"),("Timing","Transcurrido: 00 h 04 min 20 s\nRestante: calculando\nVelocidad: 1,51 fragmentos/s")})
            ((TextBlock)panel.FindName(name)).Text=text;
        var actions=(WrapPanel)panel.FindName("Actions");foreach(var label in new[]{"Pausar","Detener tarea","Copiar diagnóstico"})actions.Children.Add(new Button{Content=label});
        var technical=(TextBox)panel.FindName("Technical");technical.Text=new string('x',6000);
        foreach(int width in new[]{570,700})
        {
            panel.Measure(new Size(width,420));panel.Arrange(new Rect(0,0,width,420));panel.UpdateLayout();
            if(actions.ActualHeight<20||technical.IsVisible)throw new Exception("Status view hides actions or exposes technical log by default.");
            if(((FrameworkElement)panel.FindName("FileState")).IsVisible)throw new Exception("Status view shows raw counters before the plain summary.");
            foreach(var prefix in new[]{"File","Semantic","Media"}){var ring=(FrameworkElement)panel.FindName(prefix+"Ring");var detail=(FrameworkElement)panel.FindName(prefix+"Detail");if(detail.ActualWidth<=0||ring.ActualWidth+detail.ActualWidth>width)throw new Exception("Status rows overflow the page or hide their text.");}
        }
        var bitmap=new RenderTargetBitmap(700,420,96,96,PixelFormats.Pbgra32);bitmap.Render(panel);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var output=Path.Combine(AppContext.BaseDirectory,"status-view.png");using(var stream=File.Create(output))encoder.Save(stream);
        Console.WriteLine("PASS status: ring tiles, summary and action row fit narrow/wide layouts; technical report is initially collapsed. Render: "+output);
    }
    static void CheckDragTargets(string root,XNamespace w,XNamespace x)
    {
        var icons=(ResourceDictionary)XamlReader.Load(File.OpenRead(Path.Combine(root,"Assets/Controls/Lucide.xaml")));
        foreach(var key in new[]{"LauncherIcon","BackIcon","ReloadIcon","CloseIcon","SettingsIcon","ExternalIcon"})Application.Current.Resources[key]=icons[key];
        var window=XDocument.Load(Path.Combine(root,"MainWindow.xaml"));
        var header=new XElement(window.Descendants(w+"Grid").Single(e=>(string?)e.Attribute(x+"Name")=="HeaderDragRegion"));
        header.SetAttributeValue(XNamespace.Xmlns+"x",x.NamespaceName);
        // Match the mascot's production IsHitTestVisible=false without creating timers.
        foreach(var mascot in header.Descendants().Where(e=>e.Name.LocalName=="MascotView").ToList())
            mascot.ReplaceWith(new XElement(w+"Border",new XAttribute("Width",30),new XAttribute("Height",30),new XAttribute("IsHitTestVisible",false)));
        foreach(var source in header.Descendants().Where(e=>e.Name.LocalName=="Image").Attributes("Source").ToList())source.Remove();
        foreach(var attr in header.DescendantsAndSelf().Attributes().Where(a=>a.Name.LocalName is "MouseLeftButtonDown" or "TextChanged" or "Click" or "SelectionChanged").ToList())attr.Remove();
        foreach(var halo in header.Descendants().Where(e=>e.Name.LocalName=="ActivityHalo"))halo.Name=XName.Get("ActivityHalo","clr-namespace:Scout;assembly=Scout.Layout.Checks");
        var grid=(Grid)XamlReader.Parse(header.ToString());grid.Margin=new Thickness(0);
        var handle=(Grid)grid.FindName("WindowDragHandle");
        foreach(bool compact in new[]{true,false})
        {
            ((ColumnDefinition)grid.FindName("ModeColumn")).Width=new GridLength(compact?0:110);
            ((ComboBox)grid.FindName("ModeChoice")).Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            grid.Measure(new Size(730,44));grid.Arrange(new Rect(0,0,730,44));grid.UpdateLayout();
            foreach(var point in new[]{new Point(2,2),new Point(17,22)})
            {
                // Visual hit testing works without a live native window/input source.
                var hit=VisualTreeHelper.HitTest(grid,handle.TranslatePoint(point,grid))?.VisualHit;
                while(hit is not null&&!ReferenceEquals(hit,handle))hit=VisualTreeHelper.GetParent(hit);
                if(hit is null)throw new Exception($"Drag handle misses mouse input (compact={compact}, point={point}).");
            }
        }
        var toolbar=new XElement(window.Descendants(w+"Grid").Single(e=>(string?)e.Attribute(x+"Name")=="BrowserPanel").Elements(w+"Grid").First());toolbar.SetAttributeValue(XNamespace.Xmlns+"x",x.NamespaceName);
        foreach(var attr in toolbar.DescendantsAndSelf().Attributes().Where(a=>a.Name.LocalName is "Click" or "KeyDown").ToList())attr.Remove();
        var browserBar=(Grid)XamlReader.Parse(toolbar.ToString());((TextBox)browserBar.FindName("Address")).Text="Documento local";
        var comparison=new StackPanel{Background=(Brush)Application.Current.FindResource("SurfaceBrush")};comparison.Children.Add(grid);comparison.Children.Add(browserBar);
        comparison.Measure(new Size(730,130));comparison.Arrange(new Rect(0,0,730,130));comparison.UpdateLayout();
        var capture=new RenderTargetBitmap(730,130,96,96,PixelFormats.Pbgra32);capture.Render(comparison);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(capture));using(var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"header-toolbar.png")))png.Save(stream);
        Console.WriteLine("PASS shipped header: drag surface covers compact and expanded layouts, including the noninteractive mascot area (offscreen visual hit test).");
    }
    public record ActionRow(string Group,string Label,Geometry Icon){public string Shortcut=>"";}
}
