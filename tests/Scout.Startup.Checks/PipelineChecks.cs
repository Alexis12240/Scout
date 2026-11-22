using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows.Threading;
using Scout.Core;

internal static partial class Program
{
 sealed class InlineProgress(Action<IndexProgress> action):IProgress<IndexProgress>{public void Report(IndexProgress value)=>action(value);}
 static int RunPipeline(string[] args)
 {
  string evaluation=Path.GetFullPath(args[1]),fixtures=Path.GetFullPath(args[2]);
  string root=Path.Combine(evaluation,"pipeline-current",DateTime.UtcNow.ToString("yyyyMMddHHmmss"));Directory.CreateDirectory(root);
  ScoutSettings.ConfigureDataDirectory(Path.Combine(root,"profile"));string library=Path.Combine(root,"library");Directory.CreateDirectory(library);
  foreach(string name in new[]{"photo.jpg","screen.png","speech.wav","silent.wav","mixed.pdf","clip.mp4"})File.Copy(Path.Combine(fixtures,name),Path.Combine(library,name));
  for(int i=0;i<140;i++)File.WriteAllText(Path.Combine(library,$"text-{i:D3}.txt"),$"Documento de prueba número {i}. Observación astronómica y medición del cielo.");
  File.WriteAllText(Path.Combine(library,"alpha-long.txt"),string.Join("\n",Enumerable.Range(0,2200).Select(i=>$"Sección astronómica {i:D5}: mediciones y coordenadas diferentes {i*i}.")));
  var settings=new ScoutSettings{Roots=[library],SemanticEnabled=true,SemanticBackend="LlamaCpp",SemanticNativeDevice="NVIDIA",SemanticMode="Máximo rendimiento",SemanticNativeRuntimePath=Path.Combine(evaluation,"llama-b11671-vulkan","llama-server.exe"),SemanticNativeModelPath=Path.Combine(evaluation,"embeddinggemma-2-Q8_0.gguf"),Media=new(){NativeMultimodalEnabled=true,MaxPages=1,MaxSeconds=6}};settings.Save();
  typeof(Scout.App).GetProperty("SuppressAutomaticStartup",BindingFlags.Static|BindingFlags.NonPublic)!.SetValue(null,true);
  var app=new Scout.App();app.InitializeComponent();
  Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async()=>
  {
   Scout.MainWindow? window=null;int code=0;using var continueScan=new ManualResetEventSlim();Task? scan=null;
   var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var progress=new List<IndexProgress>();
   var heartbeat=new DispatcherTimer(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(50)};var service=new System.Diagnostics.Stopwatch();var delays=new List<double>();double previous=0;
   heartbeat.Tick+=(_,_)=>{double now=service.Elapsed.TotalMilliseconds;if(previous>0)delays.Add(now-previous);previous=now;};service.Start();heartbeat.Start();
   try
   {
    window=new Scout.MainWindow();((System.Windows.Forms.NotifyIcon)Get(window,"tray")!).Visible=false;
    await ((Task)Call(window,"InitializeIndex")!).WaitAsync(TimeSpan.FromSeconds(30));
    var store=(IndexStore)Get(window,"store")!;
    Set(window,"indexingBusy",true);
    var inlineProgress=new InlineProgress(p=>{lock(progress)progress.Add(p);if(p.Scanned==100&&p.Current=="Comprobando cambios"){ready.TrySetResult();if(!continueScan.Wait(TimeSpan.FromMinutes(5)))throw new TimeoutException("Scan gate");}});
    scan=store.IndexMetadataAsync([library],inlineProgress,default);
    await ready.Task.WaitAsync(TimeSpan.FromSeconds(60));
    await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),100);
    Check(store.Count()==100&&store.Documents().Count>0,"Primer lote de contenido comprometido antes de finalizar el descubrimiento");
    Check((bool)Call(window,"HasLocalSemanticModel")!,"Modelo llama.cpp instalado detectado sin exigir proceso residente");
    Call(window,"RequestAutomaticSemantics");await ((Task)Call(window,"RunAutomaticSemantics")!).WaitAsync(TimeSpan.FromMinutes(4));
    Check(!(bool)Get(window,"semanticBusy")!&&!(bool)Get(window,"automaticSemanticFailed")!,"Inicio automático real termina sin error mientras el barrido está retenido");
    Check(!scan.IsCompleted&&store.Count()==100,"Inferencia real se solapa con una comprobación de archivos aún incompleta");
    var vectors=(SemanticStore)Get(window,"semanticStore")!;Check(vectors.Count()>0,"Texto del lote disponible por significado antes de terminar el barrido");
    Check(new MultimodalStore(Path.Combine(ScoutSettings.DataDirectory,"semantic-multimodal.sqlite")).State().Documents>0,"Multimedia real se incorpora automáticamente junto al texto antes de terminar el barrido");
    Check(((string)Call(window,"SemanticPercentages")!).Contains("%"),"Informe por tarea presenta porcentajes y cantidades");
    Call(window,"StopSemanticIndexing");Check(ScoutSettings.Load().SemanticAutomaticPaused,"Detención explícita del automático persiste en disco");
    Call(window,"RequestAutomaticSemantics");Set(window,"automaticSemanticStarted",DateTime.MinValue);await (Task)Call(window,"RunAutomaticSemantics")!;
    Check((bool)Get(window,"automaticSemanticRequested")!,"Automático no consume la petición ni reinicia después de detenerlo");
    continueScan.Set();await scan.WaitAsync(TimeSpan.FromMinutes(2));while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}Set(window,"indexingBusy",false);
    settings=(ScoutSettings)Get(window,"settings")!;settings.SemanticAutomaticPaused=false;
    string model=settings.SemanticNativeModelPath;settings.SemanticNativeModelPath=Path.Combine(root,"missing.gguf");
    await (Task)Call(window,"RunAutomaticSemantics")!;
    Check(!(bool)Get(window,"semanticBusy")!&&((string)Get(window,"automaticSemanticState")!).Contains("instala"),"Falta de modelo deja el automático pendiente sin iniciar descarga o inferencia");
    settings.SemanticNativeModelPath=model;Set(window,"automaticSemanticStarted",DateTime.MinValue);
    await ((Task)Call(window,"RunAutomaticSemantics")!).WaitAsync(TimeSpan.FromMinutes(4));
    for(int pass=0;pass<20&&(bool)Get(window,"automaticSemanticRequested")!;pass++)
    {Set(window,"automaticSemanticStarted",DateTime.MinValue);await ((Task)Call(window,"RunAutomaticSemantics")!).WaitAsync(TimeSpan.FromMinutes(4));}
    Check(vectors.Count()==141,"Lote posterior incorpora todos los textos descubiertos después del primero");
    Check(new MultimodalStore(Path.Combine(ScoutSettings.DataDirectory,"semantic-multimodal.sqlite")).State().Documents==6,"Pasadas sucesivas completan los seis medios aunque la primera ceda por tiempo");
    Check(vectors.State().Pending==0,"Documento largo termina al continuar sus fragmentos entre lotes automáticos");
    Check((int)Get(window,"semanticErrors")! ==0,"Pasada posterior completa sin errores de inferencia");
    Check(progress.Any(p=>p.Total>0&&p.Completed==p.Total&&!p.Estimated&&p.Current.StartsWith("Actualizando contenido")),"Progreso exacto del contenido alcanza el total de su lote");
    Call(window,"RequestAutomaticSemantics");Set(window,"automaticSemanticStarted",DateTime.MinValue);await ((Task)Call(window,"RunAutomaticSemantics")!).WaitAsync(TimeSpan.FromMinutes(2));
    Check((int)Get(window,"fragmentEncoded")! ==0&&((string)Get(window,"nativeMediaReport")!).Contains("0 unidades calculadas"),"Reanudación idempotente no repite inferencia de texto ni multimedia");
    string emptyImage=Path.Combine(library,"empty.png");File.WriteAllBytes(emptyImage,Array.Empty<byte>());await store.IndexMetadataAsync([library],null,default);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
    Call(window,"RequestAutomaticSemantics");Set(window,"automaticSemanticStarted",DateTime.MinValue);await ((Task)Call(window,"RunAutomaticSemantics")!).WaitAsync(TimeSpan.FromMinutes(2));
    Check((int)Get(window,"semanticErrors")! ==0&&(int)Get(window,"mediaEmpty")! ==1&&!((string)Get(window,"nativeMediaWarning")!).Contains("empty.png"),"Imagen vacía sale de la cola sin lector, embedding ni error");
    Check(new MultimodalStore(Path.Combine(ScoutSettings.DataDirectory,"semantic-multimodal.sqlite")).State().Documents==6,"Archivo vacío no se presenta como multimedia indexada");
    File.Copy(Path.Combine(fixtures,"photo.jpg"),emptyImage,true);await store.IndexMetadataAsync([library],null,default);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}Call(window,"RequestAutomaticSemantics");Set(window,"automaticSemanticStarted",DateTime.MinValue);await ((Task)Call(window,"RunAutomaticSemantics")!).WaitAsync(TimeSpan.FromMinutes(2));
    Check((int)Get(window,"mediaEmpty")! ==0&&new MultimodalStore(Path.Combine(ScoutSettings.DataDirectory,"semantic-multimodal.sqlite")).State().Documents==7,"Al recibir bytes se admite automáticamente el mismo archivo antes vacío");
    File.WriteAllText(Path.Combine(library,"whitespace-only.txt"),"\n\t\u00a0");await store.IndexMetadataAsync([library],null,default);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
    Check(store.Documents().Count==141&&!store.Documents().Any(d=>d.Title=="whitespace-only.txt"),"Archivo con solo espacios Unicode no crea pendiente semántico interminable");
    File.WriteAllBytes(Path.Combine(library,"broken.png"),new byte[16]);File.Copy(Path.Combine(fixtures,"photo.jpg"),Path.Combine(library,"healthy-copy.jpg"));
    await store.IndexMetadataAsync([library],null,default);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}Call(window,"RequestAutomaticSemantics");Set(window,"automaticSemanticStarted",DateTime.MinValue);
    await ((Task)Call(window,"RunAutomaticSemantics")!).WaitAsync(TimeSpan.FromMinutes(3));
    Check(!(bool)Get(window,"automaticSemanticFailed")!&&(int)Get(window,"semanticErrors")! ==1,"Medio corrupto se aísla sin detener el automático de todos los demás archivos");
    Check(new MultimodalStore(Path.Combine(ScoutSettings.DataDirectory,"semantic-multimodal.sqlite")).State().Documents==8,"Medio sano posterior a uno corrupto se guarda normalmente");
    Check(((string)Get(window,"nativeMediaWarning")!).Contains("broken.png"),"Aviso identifica el archivo defectuoso sin presentarlo como fallo global");
    Call(window,"RequestAutomaticSemantics");Set(window,"automaticSemanticStarted",DateTime.MinValue);await ((Task)Call(window,"RunAutomaticSemantics")!).WaitAsync(TimeSpan.FromMinutes(3));
    Check(delays.Count>20&&delays.Max()<1500,"Interfaz conserva servicio durante indexación real simultánea y lectura de lotes");
    Check((int)Get(window,"semanticErrors")! ==0&&(int)Get(window,"semanticDeferred")! >=1,"Archivo defectuoso espera su plazo de reintento y no vuelve a fallar en cada lote");
   }
   catch(Exception ex){Console.Error.WriteLine(ex);code=1;}
   finally
   {
    heartbeat.Stop();
    continueScan.Set();if(scan is not null)try{await scan.WaitAsync(TimeSpan.FromSeconds(30));}catch{}
    File.WriteAllText(Path.Combine(root,"result.json"),JsonSerializer.Serialize(new{exit_code=code,checks,progress,dispatcher_max_ms=delays.Count>0?delays.Max():0},new JsonSerializerOptions{WriteIndented=true}));
    if(window is not null)await (Task)Call(window,"ExitScoutAsync")!;Environment.ExitCode=code;Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
   }
  }));Dispatcher.Run();return Environment.ExitCode;
 }
}
