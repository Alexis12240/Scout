using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout.Core;
internal static partial class Program
{
 static int RunImagePreviewChecks(string[] args)
 {
  string output=Path.GetFullPath(args[1]);Directory.CreateDirectory(output);ScoutSettings.ConfigureDataDirectory(Path.Combine(output,"profile"));
  typeof(Scout.App).GetProperty("SuppressAutomaticStartup",BindingFlags.Static|BindingFlags.NonPublic)!.SetValue(null,true);
  var app=new Scout.App();app.InitializeComponent();app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
  Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async()=>
  {
   int code=0;var cases=new List<object>();Scout.PreviewView? preview=null;Window? host=null;
   using var process=Process.GetCurrentProcess();long peakBefore=process.PeakPagedMemorySize64;
   try
   {
    var files=new List<string>();
    foreach(var size in new[]{(1,150),(150,1),(4096,64),(64,4096)})
    {
     var bytes=new byte[size.Item1*size.Item2*4];for(int i=0;i<bytes.Length;i+=4){bytes[i]=80;bytes[i+3]=24;}
     var source=BitmapSource.Create(size.Item1,size.Item2,96,96,PixelFormats.Bgra32,null,bytes,size.Item1*4);
     var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(source));string path=Path.Combine(output,$"strip-{size.Item1}-{size.Item2}.png");using(var file=File.Create(path))encoder.Save(file);files.Add(path);
    }
    if(args.Length>2)files.Add(Path.GetFullPath(args[2]));
    var index=new IndexStore(Path.Combine(output,"index.sqlite"));index.ConfigureAccess(files.Select(Path.GetDirectoryName).OfType<string>());await index.UpdatePathsAsync(files,files.Select(Path.GetDirectoryName).OfType<string>().ToArray());
    var helper=typeof(Scout.App).Assembly.GetType("Scout.PreviewThumbnail")!.GetMethod("Load",BindingFlags.Static|BindingFlags.NonPublic)!;
    foreach(string path in files)
    {
     string before=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
     preview=new Scout.PreviewView();host=new Window{Title="Scout - verificacion de imagen",Width=800,Height=600,Content=preview};host.Show();
     await (Task)Call(preview,"Load",new Hit(Path.GetFileName(path),path,"","","Archivo"),index,"")!;
     var image=(Image)preview.FindName("Picture");var bitmap=image.Source as BitmapSource;
     if(bitmap is null)throw new Exception(((TextBox)preview.FindName("Text")).Text+" | "+((TextBlock)preview.FindName("Note")).Text);
     Check(bitmap is not null&&bitmap.PixelWidth<=1600&&bitmap.PixelHeight<=1600,"bounded image decode: "+Path.GetFileName(path));
     Check(((Border)preview.FindName("PictureSurface")).Visibility==Visibility.Visible,"transparent image has a visible checkerboard surface");
     var thumb=await (Task<BitmapSource?>)helper.Invoke(null,[path,CancellationToken.None])!;
     Check(thumb is not null&&thumb.PixelWidth<=360&&thumb.PixelHeight<=360,"thumbnail shares the bounded decoder");
     Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))==before,"preview preserves source bytes");
     cases.Add(new{file=Path.GetFileName(path),width=bitmap!.PixelWidth,height=bitmap.PixelHeight,caption=((TextBlock)preview.FindName("Note")).Text});
     preview.Dispose();preview=null;host.Close();host=null;
    }
    process.Refresh();Check(process.PeakPagedMemorySize64-peakBefore<256L*1024*1024,"thin images never allocate the former huge upscaled bitmap");
   }
   catch(Exception ex){Console.Error.WriteLine(ex);code=1;}
   finally{preview?.Dispose();host?.Close();File.WriteAllText(Path.Combine(output,"result.json"),JsonSerializer.Serialize(new{exit_code=code,checks,peak_commit_delta=process.PeakPagedMemorySize64-peakBefore,cases},new JsonSerializerOptions{WriteIndented=true}));Environment.ExitCode=code;Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);}
  }));Dispatcher.Run();return Environment.ExitCode;
 }
}
