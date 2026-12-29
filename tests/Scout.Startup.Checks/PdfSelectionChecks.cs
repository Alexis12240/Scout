using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout;
using Scout.Core;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

internal static partial class Program
{
    static int RunPdfSelectionChecks(string[] args)
    {
        string root=Path.GetFullPath(args.Length>1?args[1]:Path.Combine(".evaluation","selection-"+Guid.NewGuid().ToString("N")));Directory.CreateDirectory(root);
        ScoutSettings.ConfigureDataDirectory(Path.Combine(root,"profile"));App.SuppressAutomaticStartup=true;
        if(args.Contains("--software"))RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
        var app=new App();app.InitializeComponent();UiText.Configure("en-US");ThemePalette.Apply(app.Resources,"Claro","ShellViolet",new(true,false));
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async()=>
        {
            int code=0;PreviewView? preview=null;Window? host=null;
            try
            {
                var writer=new PdfDocumentBuilder();var font=writer.AddStandard14Font(Standard14Font.Helvetica);
                writer.AddPage(PageSize.A4).AddText("Select this exact sentence.",18,new PdfPoint(50,700),font);
                writer.AddPage(PageSize.A4).AddText("Page two material.",18,new PdfPoint(50,700),font);
                var scanDrawing=new DrawingVisual();using(var dc=scanDrawing.RenderOpen()){dc.DrawRectangle(Brushes.White,null,new Rect(0,0,800,240));dc.DrawText(new FormattedText("SCOUT OCR TEXT",System.Globalization.CultureInfo.GetCultureInfo("en-US"),FlowDirection.LeftToRight,new Typeface("Segoe UI"),44,Brushes.Black,1),new Point(30,60));}
                var scanImage=new RenderTargetBitmap(800,240,96,96,PixelFormats.Pbgra32);scanImage.Render(scanDrawing);var scanEncoder=new PngBitmapEncoder();scanEncoder.Frames.Add(BitmapFrame.Create(scanImage));using(var png=new MemoryStream()){scanEncoder.Save(png);writer.AddPage(PageSize.A4).AddPng(png.ToArray(),new PdfRectangle(50,550,550,700));}
                string file=Path.Combine(root,"selectable.pdf");File.WriteAllBytes(file,writer.Build());string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
                preview=new PreviewView();host=new Window{Content=preview,Width=920,Height=800,ShowActivated=false,ShowInTaskbar=false};new System.Windows.Interop.WindowInteropHelper(host).EnsureHandle();
                await (Task)Call(preview,"LoadPdf",new Hit("selectable.pdf",file,"","","Archivo"),"")!;
                await (Task)Call(preview,"LoadPdfSelectableText",((List<PdfPageItem>)Get(preview,"pdfItems")!)[0],(int)Get(preview,"pdfGeneration")!)!;
                SelectionRender(preview,root,"pdf-before");
                Check(((List<PdfPageItem>)Get(preview,"pdfItems")!)[0].Image is not null,"PDF page rasterizes successfully through the isolated codec worker");
                var layers=SelectionVisual(preview).OfType<PdfSelectionLayer>().ToArray();Check(layers.Length>0&&layers[0].Page?.Glyphs.Count>0,"Production PDF template contains a text hit-test layer over raster pages");
                var layer=layers.First(l=>l.Page?.Number==1);var page=layer.Page!;
                Point PointAt(PdfSelectionLayer surface,int index){var g=surface.Page!.Glyphs[index];return new((g.X+g.Width/2)*surface.ActualWidth/surface.Page.Width,(g.Y+g.Height/2)*surface.ActualHeight/surface.Page.Height);}
                Check(layer.Nearest(PointAt(layer,0))==0,"Mouse coordinates map through the real page scale to the PDF character");
                var pages=(ListBox)Get(preview,"PdfPages")!;var location=layer.TransformToAncestor(pages).Transform(PointAt(layer,0));var hit=VisualTreeHelper.HitTest(pages,location)?.VisualHit;
                while(hit is not null&&hit is not PdfSelectionLayer)hit=hit is Visual?VisualTreeHelper.GetParent(hit):null;
                Check(hit is PdfSelectionLayer,"Raster image and highlights do not intercept selection hit testing");
                Call(preview,"BeginPdfSelection",layer,PointAt(layer,0),false,false);Call(preview,"BeginPdfSelection",layer,PointAt(layer,page.Glyphs.Count-1),true,false);
                string copied="";var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);preview.PdfClipboardWrite=value=>{copied=value;ready.TrySetResult();return Task.CompletedTask;};
                ((Button)Get(preview,"PdfCopyButton")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Check(copied=="Select this exact sentence.","Actual copy button sends precisely the selected page text to the clipboard writer");
                SelectionRender(preview,root,"pdf-selected");
                Call(preview,"BeginPdfSelection",layer,PointAt(layer,page.Glyphs.Count-1),false,false);Call(preview,"BeginPdfSelection",layer,PointAt(layer,0),true,false);await (Task)Call(preview,"CopyPdfSelection")!;
                Check(copied=="Select this exact sentence.","Reverse selection preserves logical copy order");
                var second=((List<PdfPageItem>)Get(preview,"pdfItems")!)[1];await (Task)Call(preview,"LoadPdfSelectableText",second,(int)Get(preview,"pdfGeneration")!)!;
                var secondLayer=new PdfSelectionLayer{Page=second.TextPage,DataContext=second,Width=second.Width,Height=second.Height};secondLayer.Measure(new Size(second.Width,second.Height));secondLayer.Arrange(new Rect(0,0,second.Width,second.Height));
                Call(preview,"BeginPdfSelection",layer,PointAt(layer,0),false,false);Call(preview,"BeginPdfSelection",secondLayer,PointAt(secondLayer,second.TextPage!.Glyphs.Count-1),true,false);await (Task)Call(preview,"CopyPdfSelection")!;
                Check(copied=="Select this exact sentence."+Environment.NewLine+"Page two material.","Selection across page boundaries copies both pages without omissions");
                if(MediaContentReader.InstalledOcrLanguages.Length>0)
                {
                    var scanned=((List<PdfPageItem>)Get(preview,"pdfItems")!)[2];Call(preview,"JumpPdf",2,0d);SelectionRender(preview,root,"pdf-scanned");await Task.Delay(100);await (Task)Call(preview,"LoadPdfSelectableText",scanned,(int)Get(preview,"pdfGeneration")!)!;
                    Check(scanned.TextPage!.Glyphs.Count==0&&((Button)Get(preview,"PdfOcrButton")!).Visibility==Visibility.Visible,"Image-only PDF offers an explicit page OCR action; current page="+Get(preview,"pageIndex"));
                    ((Button)Get(preview,"PdfOcrButton")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    for(int attempt=0;attempt<700&&(bool)Get(preview,"pdfOcrBusy")!;attempt++)await Task.Delay(50);
                    Check(!(bool)Get(preview,"pdfOcrBusy")!&&scanned.TextPage.Glyphs.Count>0,"Real isolated Windows OCR produces selectable words for the scanned PDF page: "+((TextBlock)Get(preview,"Note")!).Text);
                    Call(preview,"SelectPdfPage");await (Task)Call(preview,"CopyPdfSelection")!;
                    Check(copied.Contains("SCOUT",StringComparison.OrdinalIgnoreCase)&&copied.Contains("TEXT",StringComparison.OrdinalIgnoreCase),"Copy uses OCR text for an image-only PDF rather than rereading empty embedded text");
                    Set(preview,"pageIndex",0);
                }
                Call(preview,"SetPdfZoom",1.5,null!);SelectionRender(preview,root,"pdf-zoom-selection");Check(((Button)Get(preview,"PdfCopyButton")!).IsEnabled,"Zoom retains the text selection and copy action");
                Check(hash==Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))),"Selection and copy preserve original PDF bytes");
                string? real=Environment.GetEnvironmentVariable("SCOUT_TEST_PDF_PATH");
                if(!string.IsNullOrWhiteSpace(real)&&File.Exists(real)){string before=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(real)));var realPage=await Task.Run(()=>PdfSelectableText.Read(real,1));Check(realPage.Glyphs.Count>0&&realPage.Selected(0,Math.Min(100,realPage.Glyphs.Count-1)).Length>20,"Optional PDF fixture exposes real selectable characters");Check(before==Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(real))),"Optional PDF fixture remains unchanged after read-only text extraction");}
                preview.Dispose();await preview.DrainPdfRendering();preview=null;host.Content=null;
                const long GiB=1024L*1024*1024;
                var general=new DiskStorageAnalysis(new[]{new DiskStorageCategory("Programs",90*GiB,500,@"C:\"),new("Video",50*GiB,200,@"C:\"),new("Images",30*GiB,800,@"C:\"),new("Audio",10*GiB,300,@"C:\"),new("Documents",20*GiB,800,@"C:\"),new("Development",60*GiB,1000,@"C:\"),new("Archives",20*GiB,60,@"C:\"),new("Caches",10*GiB,100,@"C:\"),new("Scout",12*GiB,500,@"C:\")},new[]{new InstalledStorageProgram("Video Editor","Fixture vendor","1.0","",90*GiB),new("Python","Fixture vendor","3.12","",null)},[],4260,0,0,false);
                var snapshot=new StorageSnapshot([new("Application","fixture/app",2*GiB,100,0){Key="Application"}]){Volumes=[new(@"C:\",512*GiB,150*GiB,12*GiB)],General=general};
                var storage=new StorageView(_=>snapshot);host.Content=storage;await (Task)Call(storage,"Refresh")!;SelectionRender(storage,root,"storage-categories-en");
                Check(((System.Windows.Controls.Primitives.UniformGrid)Get(storage,"legend")!).Children.Count==11,"General storage shows separate measured category legends and remaining/free space");
                ((StorageMap)Get(storage,"map")!).Select("Video");Check(SelectionLogical((StackPanel)Get(storage,"categoryDetails")!).OfType<TextBlock>().Any(t=>t.Text.StartsWith("Video")),"Clicking a category displays its measured detail");
                Check(SelectionLogical((StackPanel)Get(storage,"programs")!).OfType<ListBox>().Single().Items.Count==2,"Installed program inventory is presented independently of file totals");
                UiText.Configure("es-MX");storage.GetType().GetMethod("Render",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance,null,Type.EmptyTypes,null)!.Invoke(storage,null);SelectionRender(storage,root,"storage-categories-es");
                File.WriteAllText(Path.Combine(root,"result.txt"),$"PASS {checks} checks. Hidden WPF fixture; clipboard writer injected, no user clipboard overwritten.");
            }
            catch(Exception error){Console.Error.WriteLine(error);File.WriteAllText(Path.Combine(root,"error.txt"),error.ToString());code=1;}
            finally{preview?.Dispose();host?.Close();app.Shutdown(code);}
        }));
        app.Run();return Environment.ExitCode;
    }
    static IEnumerable<DependencyObject> SelectionVisual(DependencyObject root){yield return root;for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in SelectionVisual(VisualTreeHelper.GetChild(root,i)))yield return child;}
    static IEnumerable<DependencyObject> SelectionLogical(DependencyObject root){yield return root;foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())foreach(var item in SelectionLogical(child))yield return item;}
    static void SelectionRender(FrameworkElement content,string root,string name)
    {
        content.Measure(new Size(920,800));content.Arrange(new Rect(0,0,920,800));content.UpdateLayout();
        var background=new DrawingVisual();using(var drawing=background.RenderOpen())drawing.DrawRectangle((Brush)Application.Current.FindResource("SurfaceBrush"),null,new Rect(0,0,920,800));
        var bitmap=new RenderTargetBitmap(920,800,96,96,PixelFormats.Pbgra32);bitmap.Render(background);bitmap.Render(content);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(root,name+".png"));encoder.Save(file);
    }
}
