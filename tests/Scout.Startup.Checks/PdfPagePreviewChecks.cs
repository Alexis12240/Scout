using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scout.Core;

internal static partial class Program
{
 static int RunPdfPagePreview(string[] args)
 {
  string evaluation=Path.GetFullPath(args[1]),file=Path.GetFullPath(args[2]),root=Path.Combine(evaluation,"pdf-pages-current","preview");Directory.CreateDirectory(root);
  ScoutSettings.ConfigureDataDirectory(Path.Combine(root,"profile"));
  var settings=new ScoutSettings{Roots=[Path.GetDirectoryName(file)!],SemanticEnabled=false,SemanticBackend="LlamaCpp",SemanticNativeRuntimePath=Path.Combine(evaluation,"llama-b11671-vulkan","llama-server.exe"),SemanticNativeModelPath=Path.Combine(evaluation,"embeddinggemma-2-Q8_0.gguf"),UseWindowsKey=false,UseAnimations=false,UseBackdrop=false};
  settings.PdfPositions[file]=new(File.GetLastWriteTimeUtc(file).Ticks,1,0,1,false);settings.Save();
  typeof(Scout.App).GetProperty("SuppressAutomaticStartup",BindingFlags.Static|BindingFlags.NonPublic)!.SetValue(null,true);var app=new Scout.App();app.InitializeComponent();
  Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async()=>
  {
   Scout.MainWindow? owner=null;Scout.PreviewView? preview=null;Window? host=null;int code=0;
   try
   {
    owner=new Scout.MainWindow();Set(owner,"<ManualInitialization>k__BackingField",true);((System.Windows.Forms.NotifyIcon)Get(owner,"tray")!).Visible=false;
    await (Task)Call(owner,"InitializeIndex")!;var store=(IndexStore)Get(owner,"store")!;await store.UpdatePathsAsync([file],settings.Roots);
    preview=new Scout.PreviewView(settings);host=new Window{Title="Scout - verificacion de pagina 61",Width=850,Height=700,Content=preview,Opacity=args.Contains("--visible")?1:0,ShowInTaskbar=args.Contains("--visible"),ShowActivated=args.Contains("--visible")};host.Show();
    var hit=new Hit(Path.GetFileName(file),file,"","marcadorfinalzafiro observatorio del desierto","Archivo"){Media=new("pdf_text",0,0,61)};
    var decoder=(SemaphoreSlim)typeof(Scout.App).Assembly.GetType("Scout.NativeMediaReader")!.GetField("DecoderGate",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
    await decoder.WaitAsync();var renderWatch=System.Diagnostics.Stopwatch.StartNew();
    try{await ((Task)Call(preview,"Load",hit,store,"marcadorfinalzafiro")!).WaitAsync(TimeSpan.FromSeconds(20));}
    finally{decoder.Release();}
    Check(renderWatch.Elapsed<TimeSpan.FromSeconds(20),"visible PDF renders while the background decoder admission is occupied");
    var pageItems=(System.Collections.IList)Get(preview,"pdfItems")!;var rendered=pageItems[60]!;
    var bitmap=(System.Windows.Media.Imaging.BitmapSource?)rendered.GetType().GetProperty("Image")!.GetValue(rendered);
    Check(bitmap is not null&&bitmap.PixelWidth>=(double)rendered.GetType().GetProperty("Width")!.GetValue(rendered)!-2,"portrait raster uses requested width instead of shrinking its long side");
    Check(((PdfEvidencePage?)Get(preview,"evidence"))?.Boxes.Count>0,"native page hit locates and highlights real glyphs on the known page");
    await Task.Delay(3000);
    Check(((System.Collections.IList)Get(preview,"pdfItems")!).Count==61,"preview retains all PDF pages");
    Check((int)Get(preview,"pageIndex")! ==60,"result page overrides the saved position on page 2");
    {
     var located=(PdfEvidencePage)Get(preview,"evidence")!;var viewer=(ScrollViewer)Get(preview,"pdfViewer")!;var offsets=(double[])Get(preview,"pageOffsets")!;
     double pageHeight=(double)rendered.GetType().GetProperty("Height")!.GetValue(rendered)!,boxTop=offsets[60]+located.Boxes.Min(b=>b.Y)/located.Height*pageHeight;
     Check(boxTop>=viewer.VerticalOffset&&boxTop<=viewer.VerticalOffset+viewer.ViewportHeight,"a saved reading position never hides the located passage: the match is scrolled into view");
    }
    var visible=(int[])Call(preview,"VisiblePdfPages",preview.FindName("PdfPages"))!;
    Check(visible.Contains(60)&&visible[0]==60,"final-page container remains visible after virtualized layout settles");
    Check(((TextBlock)preview.FindName("Note")).Text.Contains("Fragmento del resultado localizado")&&((TextBlock)preview.FindName("Note")).Text.Contains("página 61"),"preview identifies located passage evidence and its exact page");
    Check(((Button)preview.FindName("PdfMatchButton")).IsEnabled,"known page evidence enables return to match without glyph boxes");
    Call(preview,"JumpPdf",0,0d);await Task.Delay(1500);Check((int)Get(preview,"pageIndex")! ==0,"navigation away from the match remains available");
    Call(preview,"Pdf_Match",new object(),new RoutedEventArgs());await Task.Delay(1500);Check((int)Get(preview,"pageIndex")! ==60,"return to match restores the exact final page");
    var pageOnly=PdfEvidence.Locate(file,"","edge",CancellationToken.None,61);
    Check(pageOnly.Page==61&&pageOnly.Boxes.Count==0,"semantic page evidence preserves its page without inventing glyph highlights");
    Set(preview,"evidence",pageOnly);Call(preview,"RefreshPdfHighlights");
    var visual=hit with{Preview="Página visual · página 61 · cobertura complete",Media=new("pdf_visual",0,0,61)};
    Call(preview,"PresentPdfMatch",visual,true);
    Check(((Button)preview.FindName("PdfMatchButton")).Content as string=="Ir a página"&&((Button)preview.FindName("PdfMatchButton")).IsEnabled,"page-only evidence offers page navigation without promising a located phrase");
    Check(((TextBlock)preview.FindName("Note")).Text.Contains("Coincidencia visual")&&((TextBlock)preview.FindName("Note")).Text.Contains("Sin pasaje localizado"),"visual similarity is labelled separately from located passage evidence");
    Check(pageItems.Cast<object>().All(p=>((IReadOnlyList<EvidenceBox>)p.GetType().GetProperty("Highlights")!.GetValue(p)!).Count==0),"page-only similarity leaves all PDF highlight overlays empty");
    Call(preview,"PresentPdfMatch",hit with{Preview="Texto PDF · página 61 · cobertura complete"},true);
    Check(((TextBlock)preview.FindName("Note")).Text.Contains("Coincidencia de texto")&&((TextBlock)preview.FindName("Note")).Text.Contains("Sin pasaje localizado"),"semantic text-page evidence also discloses absent passage coordinates");
    Call(preview,"JumpPdf",0,0d);await Task.Delay(700);Call(preview,"Pdf_Match",new object(),new RoutedEventArgs());await Task.Delay(700);
    Check((int)Get(preview,"pageIndex")! ==60,"page-only return navigation still restores the actual matching page");
    if(args.Contains("--visible")){var closed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);host.Closed+=(_,_)=>closed.TrySetResult();Console.WriteLine("READY PDF page preview");await closed.Task.WaitAsync(TimeSpan.FromMinutes(8));}
   }
   catch(Exception ex){Console.Error.WriteLine(ex);code=1;}
   finally
   {
    preview?.Dispose();host?.Close();File.WriteAllText(Path.Combine(root,"result.json"),JsonSerializer.Serialize(new{exit_code=code,checks}));if(owner is not null)await (Task)Call(owner,"ExitScoutAsync")!;Environment.ExitCode=code;Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
   }
  }));Dispatcher.Run();return Environment.ExitCode;
 }
}
