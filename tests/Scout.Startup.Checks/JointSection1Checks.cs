using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scout.Core;

internal static partial class Program
{
 static int RunJointSection1(string[] args)
 {
  string evaluation=Path.GetFullPath(args[1]),root=Path.Combine(evaluation,"section1-joint-current",DateTime.UtcNow.ToString("yyyyMMddHHmmss")),fixtures=Path.Combine(evaluation,"section1-joint-current","fixtures");Directory.CreateDirectory(root);
  ScoutSettings.ConfigureDataDirectory(Path.Combine(root,"profile"));string library=Path.Combine(root,"library");Directory.CreateDirectory(library);
  foreach(string name in new[]{"joint-mixed.pdf","spanish-long.wav","english-long.wav","late-red.mp4","noise.wav"})if(!File.Exists(Path.Combine(library,name)))File.Copy(Path.Combine(fixtures,name),Path.Combine(library,name));
  foreach(string name in new[]{"photo.jpg","screen.png","silent.wav"})if(!File.Exists(Path.Combine(library,name)))File.Copy(Path.Combine(evaluation,"multimodal-current","fixtures",name),Path.Combine(library,name));File.WriteAllBytes(Path.Combine(library,"empty.png"),[]);
  var hashes=Directory.GetFiles(library).ToDictionary(p=>Path.GetFileName(p),p=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))));
  var settings=new ScoutSettings{Roots=[library],SemanticEnabled=true,SemanticBackend="LlamaCpp",SemanticNativeDevice="NVIDIA",SemanticMode="Máximo rendimiento",SemanticNativeRuntimePath=Path.Combine(evaluation,"llama-b11671-vulkan","llama-server.exe"),SemanticNativeModelPath=Path.Combine(evaluation,"embeddinggemma-2-Q8_0.gguf"),Media=new(){NativeMultimodalEnabled=true,PdfSelectiveOcrEnabled=true,OcrLanguage="es-MX",MaxPages=1,MaxSeconds=60},UseWindowsKey=false};settings.Save();
  typeof(Scout.App).GetProperty("SuppressAutomaticStartup",BindingFlags.Static|BindingFlags.NonPublic)!.SetValue(null,true);var app=new Scout.App();app.InitializeComponent();
  Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async()=>
  {
   Scout.MainWindow? window=null;Scout.PreviewView? preview=null;Window? host=null;int code=0;var records=new List<object>();var watch=System.Diagnostics.Stopwatch.StartNew();var delays=new List<double>();double last=0;
   var timer=new DispatcherTimer(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(40)};timer.Tick+=(_,_)=>{double t=watch.Elapsed.TotalMilliseconds;if(last>0)delays.Add(t-last);last=t;};timer.Start();
   try
   {
    window=new Scout.MainWindow();Set(window,"<ManualInitialization>k__BackingField",true);((System.Windows.Forms.NotifyIcon)Get(window,"tray")!).Visible=false;
    await (Task)Call(window,"InitializeIndex")!;await ((Task)Call(window,"IndexNow")!).WaitAsync(TimeSpan.FromMinutes(2));var index=(IndexStore)Get(window,"store")!;
    Set(window,"automaticSemanticRunning",true);await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(8));
    Check((int)Get(window,"semanticErrors")! ==0,"first joint native pass has no decoder/model errors: "+Get(window,"nativeMediaWarning"));
    string profile=GetMediaProfile(window),processor="pdf-pages-selective-ocr-v2:es-MX";var media=new MultimodalStore(Path.Combine(ScoutSettings.DataDirectory,"semantic-multimodal.sqlite"));var pdf=index.MediaDocuments().Single(d=>d.Title=="joint-mixed.pdf");
    Check(media.PdfProgress(pdf,profile,processor)==new PdfTextProgress(1,4),"PDF yields after its configured page batch");
    foreach(string name in new[]{"english-long.wav","spanish-long.wav","late-red.mp4"})Check(media.TimelineProgress(index.MediaDocuments().Single(d=>d.Title==name),profile,"timeline-v2-trim-edges-100ms")==new MediaTimelineProgress(60,70),name+" persists its first minute and stays pending");
    Check((int)Get(window,"mediaEmpty")! ==1,"zero-byte file is outside decoder and embedding work");
    ((Scout.ResultRefreshScheduler)Get(window,"resultRefresh")!).BeginForeground();var yielding=(Task)Call(window,"WaitForIndexTurn",CancellationToken.None,null!)!;await Task.Delay(250);Check(!yielding.IsCompleted,"index admission waits while a foreground filename search is active");((Scout.ResultRefreshScheduler)Get(window,"resultRefresh")!).EndForeground();await yielding.WaitAsync(TimeSpan.FromSeconds(2));
    for(int pass=0;pass<4;pass++)
    {
     await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(8));records.Add(new{pass,report=Get(window,"nativeMediaReport"),warning=Get(window,"nativeMediaWarning")});
     if((int)Get(window,"semanticErrors")! !=0)throw new Exception("Joint continuation failed: "+Get(window,"nativeMediaWarning"));
    }
    Check(media.PdfProgress(pdf,profile,processor)==new PdfTextProgress(4,4)&&media.IsCurrent(pdf,profile,processor),"digital/scanned/mixed/empty PDF completes all page checkpoints");
    var pages=new PdfPageTextStore(index.PdfTextPath);Check(pages.ReadOcr(pdf,1,processor)==null,"digital-only page avoids unnecessary OCR");
    Check(pages.ReadOcr(pdf,2,processor)?.Text.Contains("OCEANO",StringComparison.OrdinalIgnoreCase)==true,"scanned page stores actual Windows OCR");
    Check(pages.ReadOcr(pdf,3,processor)?.Text.Contains("BALLENAS",StringComparison.OrdinalIgnoreCase)==true,"mixed PDF page adds image text alongside digital text");
    Check(pages.ReadOcr(pdf,4,processor) is {Text:""},"blank PDF page completes with no invented OCR text and no endless retry");
    var ocrHit=index.SearchContent("laboratorio oceano").Single(h=>h.Path==pdf.Path);Check(ocrHit.Media is {Page:2,Channel:"pdf_ocr",Region:not null},"exact OCR query has actual page and region evidence");
    Check(index.SearchContent("Cabecera digital independiente").Any(h=>h.Path==pdf.Path),"native text remains searchable in the mixed document");
    foreach(string name in new[]{"english-long.wav","spanish-long.wav","late-red.mp4"})Check(media.TimelineProgress(index.MediaDocuments().Single(d=>d.Title==name),profile,"timeline-v2-trim-edges-100ms")==new MediaTimelineProgress(70,70),name+" reaches its real end beyond 60 seconds");
    var allUnits=ReadJointUnits(Path.Combine(ScoutSettings.DataDirectory,"semantic-multimodal.sqlite"));
    Check(allUnits.Any(x=>x.Path.EndsWith("spanish-long.wav")&&x.Unit.StartSeconds>=60&&x.Unit.Channel=="audio_native"),"Spanish audio retains final-segment evidence");
    Check(allUnits.Any(x=>x.Path.EndsWith("late-red.mp4")&&x.Unit.StartSeconds>=60&&x.Unit.Channel=="video_frame"),"video retains frames from the late red scene");
    Check(allUnits.Where(x=>x.Path.EndsWith("late-red.mp4")&&x.Unit.Channel=="video_frame").All(x=>x.Unit.StartSeconds==x.Unit.EndSeconds),"a sampled frame credits only its actual instant");
    Check(allUnits.Any(x=>x.Path.EndsWith("noise.wav")&&x.Unit.Channel=="audio_native")&&!allUnits.Any(x=>x.Path.EndsWith("silent.wav")),"nonvoice sound is indexed and true silence creates no vector");
    foreach(var item in new[]{(Query:"paisaje con colinas verdes, un árbol y sol",Expected:"photo.jpg"),(Query:"ventana de aplicación con barra lateral y botón azul",Expected:"screen.png"),(Query:"a person speaking English",Expected:"english-long.wav"),(Query:"una persona hablando en español",Expected:"spanish-long.wav"),(Query:"pantalla completamente roja",Expected:"late-red.mp4")})
    {
     var hits=await ((Task<List<SemanticHit>>)Call(window,"FindSemanticHits",item.Query,null!,CancellationToken.None)!).WaitAsync(TimeSpan.FromMinutes(2));int rank=hits.FindIndex(h=>h.Hit.Title==item.Expected)+1;
     records.Add(new{item.Query,item.Expected,rank,hits=hits.Take(5).Select(h=>new{h.Hit.Title,h.Hit.Media,h.Score})});Console.WriteLine(JsonSerializer.Serialize(records[^1]));Check(rank>=1&&rank<=(item.Expected=="spanish-long.wav"?5:3),$"joint quality: {item.Expected} retrieved within acceptance budget (rank {rank}; Spanish language description is diagnostic, not certified language identification)");
    }
    records.Add(new{phase="resources",report=Get(window,"resourceProtectionReport"),timing=Call(window,"NativeMediaPerformanceReport"),query=Call(window,"QueryRetrievalReport"),gpu_dedicated=Get(window,"resourceGpuDedicated"),gpu_shared=Get(window,"resourceGpuShared"),model_working_set=Get(window,"resourceModelBytes"),host_private=Get(window,"resourceHostBytes")});
    string moved=Path.Combine(library,"renamed-joint.pdf");File.Move(pdf.Path,moved);await index.UpdatePathsAsync([pdf.Path,moved],settings.Roots);Check(DerivedMediaRelocation.Relocate(index,Path.Combine(ScoutSettings.DataDirectory,"semantic-multimodal.sqlite"),index.CatalogMetadataForPaths([moved]))==2,"real mixed PDF move relocates text/OCR and semantic stores together");
    var now=index.MediaDocuments().Single(d=>d.Path==moved);Check(media.PdfProgress(now,profile,processor)==new PdfTextProgress(4,4)&&pages.ReadOcr(now,2,processor)?.Text.Contains("OCEANO",StringComparison.OrdinalIgnoreCase)==true,"complete page coverage survives a real rename");
    long count=media.State().Units;await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(3));Check((int)Get(window,"pdfEncoded")! ==0&&media.State().Units==count,"full reindex after rename needs no new page/audio/video embeddings");
    Check(hashes.All(pair=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(library,pair.Key=="joint-mixed.pdf"?"renamed-joint.pdf":pair.Key))))==pair.Value),"all source media remain byte-identical");
    Check(delays.Count>20&&delays.Max()<1500,"dispatcher stays responsive during combined decoding, OCR, model and retrieval");
    preview=new Scout.PreviewView(settings);host=new Window{Title="Scout - OCR mixto verificado",Width=850,Height=700,Content=preview};host.Show();var visibleHit=index.SearchContent("laboratorio oceano").Single(h=>h.Path==moved);await ((Task)Call(preview,"Load",visibleHit,index,"laboratorio oceano")!).WaitAsync(TimeSpan.FromSeconds(90));await Task.Delay(1500);
    Check(Get(preview,"evidence") is PdfEvidencePage {Page:2,Boxes.Count:>0},"OCR preview uses actual region coordinates on the right page");
    if(args.Contains("--visible")){var closed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);host.Closed+=(_,_)=>closed.TrySetResult();Console.WriteLine("READY joint OCR preview");await closed.Task.WaitAsync(TimeSpan.FromMinutes(8));}
   }
   catch(Exception ex){Console.Error.WriteLine(ex);code=1;}
   finally
   {
    timer.Stop();preview?.Dispose();host?.Close();File.WriteAllText(Path.Combine(root,"result.json"),JsonSerializer.Serialize(new{exit_code=code,checks,dispatcher_max_ms=delays.Count>0?delays.Max():0,elapsed_seconds=watch.Elapsed.TotalSeconds,records},new JsonSerializerOptions{WriteIndented=true}));if(window is not null){Set(window,"automaticSemanticRunning",false);Call(window,"ExitScout");}Environment.ExitCode=code;Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
   }
  }));Dispatcher.Run();return Environment.ExitCode;
 }
 static List<(string Path,MediaVectorUnit Unit)> ReadJointUnits(string path)
 {
  using var db=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+path);db.Open();using var c=db.CreateCommand();c.CommandText="SELECT path,payload FROM media_units";using var r=c.ExecuteReader();var all=new List<(string,MediaVectorUnit)>();while(r.Read())all.Add((r.GetString(0),JsonSerializer.Deserialize<MediaVectorUnit>(r.GetString(1))!));return all;
 }
}
