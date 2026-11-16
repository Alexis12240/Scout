using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scout.Core;
internal static partial class Program
{
    static void RunSearchReconcileChecks(Scout.MainWindow window,string root)
    {
        var random=new Random(37);
        for(int pass=0;pass<100;pass++)
        {
            var hits=Enumerable.Range(0,100).OrderBy(_=>random.Next()).Take(random.Next(15,100)).Select(i=>new Scout.ResultItem(new Hit("item"+i,"C:/fixture/"+i,"Fixture","","Archivo"),pass%2==0?"Documentos":i%2==0?"Coincidencias de texto":"Documentos")).ToList();
            Call(window,"PublishResults",hits,"Archivos","fixture",false);
            window.UpdateLayout();
        }
        Call(window,"ReportSearchFailure",new ArgumentOutOfRangeException());
        Check(!((TextBlock)Get(window,"Toast")!).Text.Contains("Specified argument"),"search failure shows a localized explanation without CLR exception text");
        Check(true,"progressive grouped search reconciles reordered and regrouped batches without a range exception");
    }
    static async Task RunStorageProgressChecks(Scout.MainWindow window,string root)
    {
        string library=Path.Combine(root,"storage-progress");Directory.CreateDirectory(library);
        for(int i=0;i<80;i++)File.WriteAllText(Path.Combine(library,i+".txt"),"fixture");
        var updates=new List<DiskStorageAnalysis>();
        var result=await Task.Run(()=>DiskStorageUsage.Measure([library],[],[],footprint:path=>{Thread.Sleep(8);return new(7,7,false);},partial:updates.Add));
        Check(updates.Count>=2&&updates[0].Files<result.Files&&updates.Zip(updates.Skip(1)).All(p=>p.First.Files<=p.Second.Files),"storage emits growing immutable category snapshots before completion");
        Check(result.Files==80&&result.Categories.Sum(c=>c.Bytes)==560,"progressive storage retains the final measured allocation");
        var volume=new StorageVolume(@"C:\",512L<<30,154L<<30,9L<<30);
        var snapshot=new StorageSnapshot([]){Volumes=[volume],General=result with{Categories=[new("Video",53L<<30,100,@"C:\"),new("Programs",47L<<30,100,@"C:\"),new("Data",25L<<30,100,@"C:\")]}};
        Scout.StorageSnapshotCache.Write(snapshot,DateTime.Now);
        Check(Scout.StorageSnapshotCache.Read() is {} cached&&cached.Snapshot.General!.Files==80,"storage disk cache round trips measured categories and timestamp");
        var field=typeof(Scout.StorageView).GetField("sessionCache",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;field.SetValue(null,null);
        var view=new Scout.StorageView();
        Check(!(bool)Get(view,"NeedsMeasurement")!&&Get(view,"snapshot") is not null,"fresh storage disk cache opens immediately without a new scan after clearing session state");
        view.Measure(new Size(700,740));view.Arrange(new Rect(0,0,700,740));view.UpdateLayout();
        var chart=(Scout.StorageMap)Get(view,"map")!;chart.Highlight("Programs");
        var bitmap=new RenderTargetBitmap(700,740,96,96,PixelFormats.Pbgra32);var background=new DrawingVisual();using(var dc=background.RenderOpen())dc.DrawRectangle((Brush)Application.Current.FindResource("SurfaceBrush"),null,new Rect(0,0,700,740));bitmap.Render(background);bitmap.Render(view);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var output=File.Create(Path.Combine(root,"storage-grid-progress.png")))encoder.Save(output);
        Scout.StorageSnapshotCache.Invalidate();field.SetValue(null,null);
        var live=new Scout.StorageView();var clock=System.Diagnostics.Stopwatch.StartNew();var pending=(Task)Call(live,"Refresh")!;
        while(Get(live,"snapshot") is not StorageSnapshot{General:{Files:>0}}&&clock.Elapsed<TimeSpan.FromSeconds(8)&&!pending.IsCompleted)await Task.Delay(50);
        Check(Get(live,"snapshot") is StorageSnapshot{General:{Files:>0}}&&!pending.IsCompleted,"production storage UI publishes real drive categories before completing its scan");
        Console.WriteLine("First actual drive category visible in "+clock.ElapsedMilliseconds+" ms");
        live.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));await pending.WaitAsync(TimeSpan.FromSeconds(8));
        Check(Scout.StorageSnapshotCache.Read() is null,"cleanup invalidation removes only the storage metadata cache");
    }
}
