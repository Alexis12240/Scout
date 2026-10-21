using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scout.Core;
internal static partial class Program
{
 static int RunPersonalSearch(string[] args)
 {
  string output=System.IO.Path.GetFullPath(args[1]);System.IO.Directory.CreateDirectory(output);
  typeof(Scout.App).GetProperty("SuppressAutomaticStartup",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!.SetValue(null,true);
  var app=new Scout.App();app.InitializeComponent();
  Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async()=>
  {
   Scout.MainWindow? window=null;var records=new List<object>();int code=0;
   try
   {
    window=new Scout.MainWindow();Set(window,"<ManualInitialization>k__BackingField",true);((System.Windows.Forms.NotifyIcon)Get(window,"tray")!).Visible=false;
    var preferences=(ScoutSettings)Get(window,"settings")!;preferences.SemanticNativeRuntimePath=System.IO.Path.GetFullPath(".evaluation/llama-b11671-vulkan/llama-server.exe");preferences.SemanticNativeModelPath=System.IO.Path.GetFullPath(".evaluation/embeddinggemma-2-Q8_0.gguf");
    await (Task)Call(window,"InitializeIndex")!;window.Show();await Task.Delay(1000);
    foreach(string query in new[]{"voz inglesa","una persona hablando en espa\u00f1ol","paisaje","interfaz","escena roja","paisaje"})
    {
     ((TextBox)Get(window,"QueryBox")!).Text=query;((DispatcherTimer)Get(window,"searchTimer")!).Stop();
     var watch=Stopwatch.StartNew();await ((Task)Call(window,"RefreshResults",false)!).WaitAsync(TimeSpan.FromMinutes(3));
     double interactiveMs=watch.Elapsed.TotalMilliseconds;
     Check(!Hits(window).Any(h=>h.Kind=="Archivo")||!(((ListBox)Get(window,"Results")!).SelectedItem is object chosen&&chosen.GetType().GetProperty("Hit")!.GetValue(chosen) is Hit selected&&selected.Kind=="Web"),"local results replace automatic Google selection: "+query);
     var ranked=Hits(window).Where(h=>h.Kind=="Archivo").Take(15).Select(h=>new{h.Title,h.Path,h.Preview,h.Media}).ToArray();
     var stages=new Dictionary<string,double>((Dictionary<string,double>)Get(window,"semanticQueryStages")!);
     var semantic=await ((Task<List<SemanticHit>>)Call(window,"FindSemanticHits",query,null!,CancellationToken.None)!).WaitAsync(TimeSpan.FromMinutes(3));
     var queryVector=((Dictionary<string,float[]>)Get(window,"recentQueryVectors")!).Last(k=>k.Key.EndsWith("\n"+query)).Value;
     records.Add(new{query,vector=queryVector,elapsed_ms=interactiveMs,first_ms=Get(window,"searchFirstMs"),local_first_ms=Get(window,"searchLocalFirstMs"),stages,ranked,semantic=semantic.Select(h=>new{h.Score,h.Hit.Title,h.Hit.Path,h.Hit.Media,h.Hit.Preview})});
     System.IO.File.WriteAllText(System.IO.Path.Combine(output,"queries.json"),JsonSerializer.Serialize(records,new JsonSerializerOptions{WriteIndented=true}));
     Console.WriteLine(query+" "+watch.Elapsed.TotalMilliseconds.ToString("F0")+" ms "+JsonSerializer.Serialize(stages));
    }
   }
   catch(Exception ex){Console.Error.WriteLine(ex);code=1;}
   finally
   {
    if(window is not null){Call(window,"ReleaseWorker");await (Task)Get(window,"semanticRelease")!;((System.Windows.Forms.NotifyIcon)Get(window,"tray")!).Dispose();}
    if(window is not null)Set(window,"exiting",true);
    Environment.ExitCode=code;app.Shutdown(code);Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
   }
  }));Dispatcher.Run();return Environment.ExitCode;
 }
}
