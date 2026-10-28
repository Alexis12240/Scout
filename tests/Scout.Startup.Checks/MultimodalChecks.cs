using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Scout.Core;

internal static partial class Program
{
 static int RunMultimodal(string[] args)
 {
  if(args.Length!=3)throw new ArgumentException("--multimodal <evaluationAbs> <fixturesAbs>");
  string evaluation=Path.GetFullPath(args[1]),fixtures=Path.GetFullPath(args[2]),root=Path.Combine(evaluation,"multimodal-current","production-wpf");
  using var mediaCases=JsonDocument.Parse(File.ReadAllText(Path.Combine(fixtures,"cases.json")));
  Directory.CreateDirectory(root);ScoutSettings.ConfigureDataDirectory(Path.Combine(root,"profile"));
  string library=Path.Combine(root,"library");Directory.CreateDirectory(library);
  foreach(string file in new[]{"photo.jpg","screen.png","speech.wav","silent.wav","mixed.pdf","clip.mp4"})if(!File.Exists(Path.Combine(library,file)))File.Copy(Path.Combine(fixtures,file),Path.Combine(library,file));
  new ScoutSettings{Roots=[library],SemanticEnabled=true,SemanticBackend="LlamaCpp",SemanticNativeDevice="NVIDIA",SemanticMode="Máximo rendimiento",SemanticNativeRuntimePath=Path.Combine(evaluation,"llama-b11671-vulkan","llama-server.exe"),SemanticNativeModelPath=Path.Combine(evaluation,"embeddinggemma-2-Q8_0.gguf"),Media=new(){NativeMultimodalEnabled=true,MaxPages=1,MaxSeconds=6}}.Save();
  typeof(Scout.App).GetProperty("SuppressAutomaticStartup",BindingFlags.Static|BindingFlags.NonPublic)!.SetValue(null,true);
  var app=new Scout.App();app.InitializeComponent();
  Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async()=>
  {
   Scout.MainWindow? window=null;int code=0;var outcomes=new List<object>();
   try
   {
    window=new Scout.MainWindow();typeof(Scout.MainWindow).GetProperty("ManualInitialization",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(window,true);((System.Windows.Forms.NotifyIcon)Get(window,"tray")!).Visible=false;
    await ((Task)Call(window,"InitializeIndex")!).WaitAsync(TimeSpan.FromSeconds(30));
    await ((Task)Call(window,"IndexNow")!).WaitAsync(TimeSpan.FromMinutes(3));
    await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(10));
    // The two-page PDF now continues rather than treating the first page as current.
    await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(5));
    string report=(string)Get(window,"nativeMediaReport")!;
    outcomes.Add(new{phase="resources",report=(string)Get(window,"resourceProtectionReport")!,gpu_dedicated=Get(window,"resourceGpuDedicated"),gpu_shared=Get(window,"resourceGpuShared"),model_working_set=Get(window,"resourceModelBytes"),host_private=Get(window,"resourceHostBytes")});
    Check((int)Get(window,"semanticErrors")! ==0,"Producción WPF indexa todos los medios sin errores: "+report);
    Check(report.Contains("6/6 archivos guardados"),"Producción incorpora imagen/PDF/audio/video y registra silencio");
    var hit=await ((Task<List<SemanticHit>>)Call(window,"FindSemanticHits",mediaCases.RootElement.GetProperty("AudioQuery").GetString()!,null!,CancellationToken.None)!).WaitAsync(TimeSpan.FromMinutes(3));
    Check(hit.Any(h=>h.Hit.Path.EndsWith("speech.wav")&&h.Hit.Media?.Channel=="audio_native"&&h.Hit.Media.EndSeconds>0),"Consulta de producción recupera audio nativo con evidencia temporal");
    Check(hit.All(h=>!h.Hit.Path.EndsWith("silent.wav")),"Silencio comprobado no publica un vector inventado");
    outcomes.Add(new{phase="index-and-query",report,hits=hit.Select(x=>new{x.Hit.Title,x.Hit.Preview,x.Score})});
    foreach(var mediaCase in mediaCases.RootElement.GetProperty("Cases").EnumerateArray())
    {
        string query=mediaCase.GetProperty("Query").GetString()!,expected=mediaCase.GetProperty("Expected").GetString()!;
        var found=await ((Task<List<SemanticHit>>)Call(window,"FindSemanticHits",query,null!,CancellationToken.None)!).WaitAsync(TimeSpan.FromMinutes(3));
        int rank=found.FindIndex(h=>h.Hit.Title==expected)+1;
        Check(rank is >=1 and <=3,$"Consulta cruzada en español recupera {expected} entre los primeros tres (puesto {rank})");
        outcomes.Add(new{phase="cross-modal-quality",query,expected,rank,hits=found.Select(h=>new{h.Hit.Title,h.Score,h.Hit.Preview})});
    }
    await ((Task)Call(window,"IndexSemantic")!).WaitAsync(TimeSpan.FromMinutes(3));
    report=(string)Get(window,"nativeMediaReport")!;
    Check(report.Contains("0 unidades calculadas"),"Segunda pasada de producción reutiliza documentos multimedia sin inferencia");
    outcomes.Add(new{phase="reindex",report});
    if(args.Contains("--visible"))window.Show();
   }
   catch(Exception ex){Console.Error.WriteLine(ex);code=1;}
   finally
   {
    File.WriteAllText(Path.Combine(root,"result.json"),JsonSerializer.Serialize(new{exit_code=code,checks,outcomes},new JsonSerializerOptions{WriteIndented=true}));
    if(window is not null)await (Task)Call(window,"ExitScoutAsync")!;Environment.ExitCode=code;Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
   }
  }));Dispatcher.Run();return Environment.ExitCode;
 }
}
