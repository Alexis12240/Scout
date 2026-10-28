using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Threading;
using Scout.Core;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

internal static partial class Program
{
 static int RunPdfPages(string[] args)
 {
  string evaluation=Path.GetFullPath(args[1]),root=Path.Combine(evaluation,"pdf-pages-current",DateTime.UtcNow.ToString("yyyyMMddHHmmss"));Directory.CreateDirectory(root);
  ScoutSettings.ConfigureDataDirectory(Path.Combine(root,"profile"));string library=Path.Combine(root,"library");Directory.CreateDirectory(library);
  var builder=new PdfDocumentBuilder();var font=builder.AddStandard14Font(Standard14Font.Helvetica);
  for(int p=1;p<=61;p++){var page=builder.AddPage(PageSize.A4);page.AddText(p==61?"marcadorfinalzafiro observatorio del desierto":"Observatorio de galaxias lejanas y estrellas azules.",14,new PdfPoint(50,700),font);}
  string file=Path.Combine(library,"long-book.pdf");File.WriteAllBytes(file,builder.Build());string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
  var settings=new ScoutSettings{Roots=[library],SemanticEnabled=true,SemanticBackend="LlamaCpp",SemanticNativeDevice="NVIDIA",SemanticMode="Máximo rendimiento",SemanticNativeRuntimePath=Path.Combine(evaluation,"llama-b11671-vulkan","llama-server.exe"),SemanticNativeModelPath=Path.Combine(evaluation,"embeddinggemma-2-Q8_0.gguf"),Media=new(){NativeMultimodalEnabled=true,PdfSelectiveOcrEnabled=false,MaxPages=20,MaxSeconds=6}};settings.Save();
  typeof(Scout.App).GetProperty("SuppressAutomaticStartup",BindingFlags.Static|BindingFlags.NonPublic)!.SetValue(null,true);var app=new Scout.App();app.InitializeComponent();
  Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async()=>
  {
   Scout.MainWindow? window=null;int code=0;var progress=new List<object>();var timer=System.Diagnostics.Stopwatch.StartNew();
   try
   {
    window=new Scout.MainWindow();typeof(Scout.MainWindow).GetProperty("ManualInitialization",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(window,true);((System.Windows.Forms.NotifyIcon)Get(window,"tray")!).Visible=false;
    await ((Task)Call(window,"InitializeIndex")!).WaitAsync(TimeSpan.FromSeconds(30));await ((Task)Call(window,"IndexNow")!).WaitAsync(TimeSpan.FromMinutes(2));
    var index=(IndexStore)Get(window,"store")!;var doc=index.MediaDocuments().Single();
    var text=new PdfPageTextStore(index.PdfTextPath);
    // Exercise the real child-process extraction without starting any model.
    await ((Task<PdfTextProgress>)Call(window,"ExtractPdfTextBatch",doc,20,CancellationToken.None)!).WaitAsync(TimeSpan.FromMinutes(2));
    Check(text.Progress(doc)==new PdfTextProgress(20,61)&&Get(window,"semanticWorker") is null,"PDF text batch is available with no embedding model process");
    await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(5));
    Check((int)Get(window,"semanticErrors")! ==0,"real llama.cpp indexes first PDF page batch without errors: "+Get(window,"nativeMediaWarning"));
    var media=new MultimodalStore(Path.Combine(ScoutSettings.DataDirectory,"semantic-multimodal.sqlite"));
    string profile=GetMediaProfile(window);Check(media.PdfProgress(doc,profile)==new PdfTextProgress(4,61)&&!media.IsCurrent(doc,profile),"first semantic turn saves four pages and remains eligible for continuation");
    Check(text.Progress(doc).Completed>=20,"semantic task reuses the independently saved text checkpoint");
    for(int pass=1;pass<=16&&media.PdfProgress(doc,profile).Completed<61;pass++)
    {
     int before=media.PdfProgress(doc,profile).Completed;await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(5));int after=media.PdfProgress(doc,profile).Completed;
     if((int)Get(window,"semanticErrors")! !=0||after<=before||after-before>4)throw new Exception("PDF did not continue: "+Get(window,"nativeMediaWarning"));
     progress.Add(new{pass,before,after,report=Get(window,"nativeMediaReport")});
     Console.WriteLine($"PDF native progress {after}/61");
    }
    Check(media.PdfProgress(doc,profile)==new PdfTextProgress(61,61)&&media.IsCurrent(doc,profile),"successive production turns complete all 61 pages beyond the old 20/60-page boundaries");
    Check(text.Progress(doc)==new PdfTextProgress(61,61)&&index.SearchContent("marcadorfinalzafiro").Any(h=>h.Media?.Page==61),"full page text becomes searchable with exact last-page evidence");
    Check(media.State().Units==122,"every page has one visual and one textual semantic unit without duplicates");
    var last=await ((Task<List<SemanticHit>>)Call(window,"FindSemanticHits","marcadorfinalzafiro observatorio del desierto",null!,CancellationToken.None)!).WaitAsync(TimeSpan.FromMinutes(2));
    Check(last.Any(h=>h.Hit.Path==file&&h.Hit.Media?.Page==61),"real native query retrieves final-page semantic evidence");
    await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(2));
    Check(((string)Get(window,"nativeMediaReport")!).Contains("0 unidades calculadas")&&media.State().Units==122,"completed document is idempotent and does not recompute embeddings");
    Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))==hash,"production PDF source remains unchanged");
   }
   catch(Exception ex){Console.Error.WriteLine(ex);code=1;}
   finally
   {
    File.WriteAllText(Path.Combine(root,"result.json"),JsonSerializer.Serialize(new{exit_code=code,checks,elapsed_seconds=timer.Elapsed.TotalSeconds,progress},new JsonSerializerOptions{WriteIndented=true}));
    if(window is not null)await (Task)Call(window,"ExitScoutAsync")!;Environment.ExitCode=code;Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
   }
  }));Dispatcher.Run();return Environment.ExitCode;
 }
 static string GetMediaProfile(Scout.MainWindow window)
 {
  var settings=(ScoutSettings)Get(window,"settings")!;
  string textProfile=(string)Get(window,"semanticVerifiedProfile")!;
  var tools=Call(window,"FindMediaTools")!;
  return (string)typeof(Scout.MainWindow).GetMethod("NativeMediaProfile",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[textProfile,settings.Media,tools])!;
 }
}
