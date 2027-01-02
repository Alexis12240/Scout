using System.IO;
using Scout.Core;
internal static partial class Program
{
    static async Task RunRealPagesProbe(Scout.MainWindow window,string root)
    {
        PerformanceLog.Start(root);window.Show();
        var windows=(Dictionary<string,Scout.WebWidgetWindow>)Get(window,"webWidgets")!;
        async Task Ready(string id,string what)
        {
            var at=System.Diagnostics.Stopwatch.StartNew();
            while(at.Elapsed.TotalSeconds<45)
            {
                await Task.Delay(100);
                if(windows.TryGetValue(id,out var one)&&Get(one,"page") is Scout.WebWidgetPage inside&&inside.State!=Scout.WebPageState.Opening)break;
            }
            Console.WriteLine($"PROBE {what} {id} {at.ElapsedMilliseconds} ms");
        }
        foreach(string turn in new[]{"cold","warm","warm2"})
            foreach(var (id,address) in new[]{("apple-music-web","https://music.apple.com/us/search?term=thriller"),("youtube-music","https://music.youtube.com/"),("whatsapp-web","https://web.whatsapp.com/")})
            {
                var page=WebWidgetCatalog.FindById(id)!;
                _=(Task)Call(window,"OpenWebWindow",page,address)!;
                await Ready(id,turn);
                if(turn=="warm2"&&id=="apple-music-web"){windows[id].Go("https://music.apple.com/us/album/thriller/269572838");await Ready(id,"go");}
                await Task.Delay(2500);
                windows[id].Finish();await Task.Delay(500);
            }
        var hidden=(Scout.WebWidgetWindow)Call(window,"WebWindowFor",WebWidgetCatalog.FindById("whatsapp-web")!)!;
        hidden.StartAsleep();await Ready("whatsapp-web","behind");
        PerformanceLog.Flush();
        foreach(string line in Directory.GetFiles(Path.Combine(root,PerformanceLog.FolderName)).SelectMany(File.ReadAllLines).Where(line=>line.Contains("\"page\"")))Console.WriteLine("PROBE "+line);
    }
}
