using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout.Core;
internal static partial class Program
{
 static int RunRepairs(string[] args)
 {
  string evaluation=Path.GetFullPath(args[1]),pdf=Path.GetFullPath(args[2]);var images=args.Skip(3).Select(Path.GetFullPath).ToArray();
  string root=Path.Combine(evaluation,"ui-media-repairs-current");Directory.CreateDirectory(root);
  ScoutSettings.ConfigureDataDirectory(Path.Combine(root,"profile"));
  var settings=new ScoutSettings{Roots=images.Append(pdf).Select(p=>Path.GetDirectoryName(p)!).Distinct().ToList(),SemanticEnabled=false,SemanticBackend="LlamaCpp",SemanticNativeModelPath=Path.Combine(evaluation,"embeddinggemma-2-Q8_0.gguf"),SemanticNativeRuntimePath=Path.Combine(evaluation,"llama-b11671-vulkan","llama-server.exe"),UseWindowsKey=false,UseBackdrop=false,UseAnimations=false};settings.Save();
  typeof(Scout.App).GetProperty("SuppressAutomaticStartup",BindingFlags.Static|BindingFlags.NonPublic)!.SetValue(null,true);
  var app=new Scout.App();app.InitializeComponent();
  Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async()=>
  {
   Scout.MainWindow? window=null;Scout.PreviewView? preview=null;Window? host=null;int code=0;var artifacts=new List<object>();
   var delays=new List<double>();var watch=Stopwatch.StartNew();double last=0;
   var heartbeat=new DispatcherTimer(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(40)};heartbeat.Tick+=(_,_)=>{double now=watch.Elapsed.TotalMilliseconds;if(last>0)delays.Add(now-last);last=now;};heartbeat.Start();
   try
   {
    window=new Scout.MainWindow();Set(window,"<ManualInitialization>k__BackingField",true);((System.Windows.Forms.NotifyIcon)Get(window,"tray")!).Visible=false;window.Show();
    await ((Task)Call(window,"InitializeIndex")!).WaitAsync(TimeSpan.FromSeconds(30));var store=(IndexStore)Get(window,"store")!;
    await store.UpdatePathsAsync(images.Append(pdf),settings.Roots);
    var percent=typeof(Scout.MainWindow).GetMethod("Percentage",BindingFlags.NonPublic|BindingFlags.Static)!;
    Check(((string)percent.Invoke(null,new object[]{19474,19479})!).StartsWith("99.9"),"Cinco pendientes impiden mostrar 100.0 por redondeo");
    Check(((string)percent.Invoke(null,new object[]{19479,19479})!).StartsWith("100.0"),"100.0 exige completar el denominador");
    string incidentRoot=Path.Combine(root,"incident-library");Directory.CreateDirectory(Path.Combine(incidentRoot,".git"));File.WriteAllText(Path.Combine(incidentRoot,"visible.txt"),"texto comprobable");File.WriteAllText(Path.Combine(incidentRoot,".git","excluded.txt"),"excluido");
    var incidents=new IndexStore(Path.Combine(root,"incidents.sqlite"));string missing=Path.Combine(root,"missing-root");
    await incidents.IndexMetadataAsync(new[]{missing},null,default);while(await incidents.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
    using var incident=JsonDocument.Parse(File.ReadLines(incidents.IssueReportPath).Single());Check(incident.RootElement.GetProperty("path").GetString()==missing,"Error real de raíz no disponible conserva ruta y motivo en informe local");
    await incidents.IndexMetadataAsync(new[]{incidentRoot},null,default);while(await incidents.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
    Check(incidents.ScanExcluded>0&&incidents.Count()==1&&File.ReadAllText(incidents.IssueReportPath).Length==0,"Exclusión configurada se cuenta aparte de los errores y no indexa su contenido");
    foreach(string path in images)
    {
     var f=new FileInfo(path);byte[] before=SHA256.HashData(await File.ReadAllBytesAsync(path));
     foreach(int maxPixels in new[]{20_000_000,1024})
     {
      string work=Path.Combine(root,Path.GetFileNameWithoutExtension(path)+"-"+maxPixels);Directory.CreateDirectory(work);string request=Path.Combine(work,"request.json"),response=Path.Combine(work,"response.json");
      foreach(string derivative in new[]{response,Path.Combine(work,"image.png")})if(File.Exists(derivative))File.Delete(derivative);
      await File.WriteAllTextAsync(request,JsonSerializer.Serialize(new{Path=path,Bytes=f.Length,Stamp=f.LastWriteTimeUtc.Ticks,Page=0,MaxPixels=maxPixels}));
      var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true};foreach(string arg in new[]{"--media-visual-worker",request,response})start.ArgumentList.Add(arg);
      using var child=Process.Start(start)!;using var job=new ProcessResourceJob(768L*1024*1024,20);job.Assign(child);
      string error=await child.StandardError.ReadToEndAsync();await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));Check(child.ExitCode==0,"Imagen real grande decodificada con presupuesto "+maxPixels+" · "+f.Name+" · "+error);
      using var reply=JsonDocument.Parse(await File.ReadAllTextAsync(response));int width=reply.RootElement.GetProperty("Width").GetInt32(),height=reply.RootElement.GetProperty("Height").GetInt32();
      Check((long)width*height<=maxPixels&&Math.Max(width,height)<=1280,"Derivado respeta píxeles y lado máximo · "+f.Name);
      artifacts.Add(new{path,maxPixels,width,height});
     }
     var after=SHA256.HashData(await File.ReadAllBytesAsync(path));Check(before.SequenceEqual(after),"Original de imagen permanece idéntico · "+f.Name);
    }
    byte[] pdfBefore=SHA256.HashData(await File.ReadAllBytesAsync(pdf));
    preview=new Scout.PreviewView(settings);host=new Window{Title="Scout - prueba de vista PDF",Width=850,Height=700,Content=preview};host.Show();
    var hit=new Hit(Path.GetFileName(pdf),pdf,"","","Archivo");
    await ((Task)Call(preview,"Load",hit,store,"")!).WaitAsync(TimeSpan.FromSeconds(90));
    var items=(System.Collections.IList)Get(preview,"pdfItems")!;
    Check(items.Count==60&&Get(preview,"nativePdfPreview") is not null,"Vista previa real usa lector verificado y conserva las 60 páginas");
    Check(((TextBlock)preview.FindName("Note")).Text.Contains("Vista del documento"),"Vista previa abandona Cargando y no queda en error vacío");
    foreach(int index in new[]{0,8,59})
    {
     var bitmap=await ((Task<BitmapSource>)Call(preview,"PdfBitmap",index,(uint)1000)!).WaitAsync(TimeSpan.FromSeconds(30));
     Check(bitmap.PixelWidth>0&&bitmap.PixelHeight>0,"Vista previa renderiza página "+(index+1));
     if(index==8){using var output=File.Create(Path.Combine(root,"pdf-page-9.png"));var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));encoder.Save(output);}
    }
    Call(preview,"JumpPdf",59,0d);await Task.Delay(300);Check((int)Get(preview,"pageIndex")!>=58,"Navegación llega al final del PDF");
    double oldZoom=(double)Get(preview,"zoom")!;Call(preview,"SetPdfZoom",1.5,(object)null!);Check((double)Get(preview,"zoom")!>oldZoom,"Zoom sigue disponible con lector PDF alternativo");
    var pdfAfter=SHA256.HashData(await File.ReadAllBytesAsync(pdf));Check(pdfBefore.SequenceEqual(pdfAfter),"Vista previa conserva original PDF byte por byte");
    preview.Dispose();preview=null;host.Close();host=null;
    Set(window,"semanticBusy",true);Set(window,"indexingBusy",true);Set(window,"nativeMediaWarning","Archivo recuperable de prueba; reintento automático");
    var openWatch=Stopwatch.StartNew();Call(window,"ShowDiagnostics");await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    var page=LanguageWalk(((Decorator)Get(window,"InternalPageHost")!).Child).OfType<Scout.StatusView>().Single();
    Check(((TextBlock)page.FindName("Issue")).Visibility==Visibility.Collapsed&&((TextBlock)page.FindName("SemanticState")).Text.Contains("recuperable"),"Reintento normal permanece en estado sin ocupar la alerta global");
    Check(((Panel)page.FindName("TechnicalActions")).Children.OfType<Button>().Any(b=>(string)b.Content=="Archivos pendientes"),"Panel expone acceso a archivos y motivos");
    Check(openWatch.ElapsedMilliseconds<500,"Panel de estado se abre sin trabajo SQLite síncrono prolongado");
    await Task.Delay(200);Check(delays.Count>10&&delays.Max()<1500,"Dispatcher conserva respuesta durante lectura de medios y PDF");
   }
   catch(Exception ex){Console.Error.WriteLine(ex);code=1;}
   finally
   {
    heartbeat.Stop();preview?.Dispose();host?.Close();
    File.WriteAllText(Path.Combine(root,"result.json"),JsonSerializer.Serialize(new{exit_code=code,checks,artifacts,dispatcher_max_ms=delays.Count>0?delays.Max():0},new JsonSerializerOptions{WriteIndented=true}));
    if(window is not null){Set(window,"semanticBusy",false);Set(window,"indexingBusy",false);Call(window,"ExitScout");}Environment.ExitCode=code;Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
   }
  }));Dispatcher.Run();return Environment.ExitCode;
 }
}
