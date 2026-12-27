using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Scout;
using Scout.Core;
internal static partial class Program
{
    /// <summary>A song asked for by its name, in the real window: the row, its button, and the page with the search done.</summary>
    static async Task RunSongChecks(MainWindow window,TextBox box,Func<string,bool> said)
    {
        // The pages are real ones: their browser is made here, before Scout asks for it, and finds no address, so nothing goes out to the internet.
        var browsers=(Dictionary<string,Task<CoreWebView2Environment>>)typeof(SharedWebEnvironment).GetField("Cache",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
        string profile=Path.GetFullPath(Path.Combine(ScoutSettings.DataDirectory,"WebProfile"));
        Check(!browsers.ContainsKey(profile),"song: no page has been opened before");
        browsers[profile]=CoreWebView2Environment.CreateAsync(null,profile,new CoreWebView2EnvironmentOptions("--host-resolver-rules=\"MAP * ~NOTFOUND\" --no-proxy-server"));
        var limit=TimeSpan.FromSeconds(40);
        var settings=(ScoutSettings)Get(window,"settings")!;var enabled=settings.EnabledWebWidgets;
        var windows=(Dictionary<string,WebWidgetWindow>)Get(window,"webWidgets")!;
        async Task Closed(WebWidgetPage page,string address)
        {
            for(var end=DateTime.UtcNow+limit;page.State==WebPageState.Opening||page.Core is null;await Task.Delay(100))if(DateTime.UtcNow>end)throw new TimeoutException("the page never answered");
            Check(page.State is WebPageState.Offline or WebPageState.Failed&&page.Core?.Source==address,$"song: the browser was taken to {address} and nothing went out ({page.State}, {page.Core?.Source})");
        }
        async Task<ResultItem?> Offer(string typed)
        {
            box.Text=typed;box.CaretIndex=typed.Length;
            await ((Task)Call(window,"RefreshResults",false)!).WaitAsync(limit);
            return ((ResultPublisher<ResultItem>)Get(window,"results")!).Visible.FirstOrDefault(row=>row.Command?.Id==MusicOrder.Command);
        }
        string? Going(string page)=>windows.TryGetValue(page,out var open)&&Get(open,"page") is WebWidgetPage inside?(string?)Get(inside,"wanted"):null;
        try
        {
            settings.EnabledWebWidgets=[];
            box.Text="reproduce Noche de verano";
            Check(window.TrySongOrder(box.Text)&&said("¿En cuál? Di «en Spotify», «en Apple Music» o «en YouTube Music»")&&windows.Count==0,"song: with no page to look in, it asks which one and opens nothing");
            Check(await Offer("reproduce Noche de verano") is null,"song: and typed, there is no row that leads nowhere");
            Check(!window.TrySongOrder("reproduce la música")&&!window.TrySongOrder("sube el volumen al 60"),"song: the other orders go on as before");

            var row=await Offer("reproduce Noche de verano en Spotify");
            Check(row is {IsBest:true,Title:"Noche de verano",Subtitle:"Buscar en Spotify"}&&row.BestAction==UiText.Get(UiStrings.ActionSearch),$"song: the tall row names the song and where it is looked for (best {row?.IsBest}, '{row?.Title}', '{row?.Subtitle}', '{row?.BestAction}', page {Get(window,"internalPageOpen")})");
            Check(ReferenceEquals(((ListBox)Get(window,"Results")!).SelectedItem,row),"song: it is the one that Enter runs");
            await Task.Delay(400);
            DrawRow((ListBox)Get(window,"Results")!);

            await ((Task)Call(window,"ExecuteItem",row)!).WaitAsync(limit);
            const string first="https://open.spotify.com/search/Noche%20de%20verano";
            Check(windows["spotify-web"].IsVisible&&box.Text.Length==0&&Going("spotify-web")==first,"song: the button opens the small window on its way to the search");
            var spotify=(WebWidgetPage)Get(windows["spotify-web"],"page")!;
            await Closed(spotify,first);
            // Trying again looks for the same song, not for the first page.
            spotify.Retry();
            await Closed(spotify,first);

            // The same page, already open, and no page named: the last one used.
            Check(window.TrySongOrder("pon la canción Bailando"),"song: said without a page, it is understood");
            await Closed(spotify,"https://open.spotify.com/search/Bailando");
            Check(windows.Count==1,"song: it goes to the last page used, in the window that was open");
            Check(settings.EnabledWebWidgets.Count==0,"song: looking for a song turns nothing on in Settings");
        }
        finally
        {
            settings.EnabledWebWidgets=enabled;
            foreach(var open in windows.Values.ToArray())open.Finish();
            Call(window,"HideNotice");box.Clear();
            if(!window.IsVisible)Call(window,"ShowScout");
        }
    }

    static void DrawRow(ListBox list)
    {
        const double height=130;
        var sheet=new DrawingVisual();
        using(var drawing=sheet.RenderOpen())
        {
            var area=new Rect(0,0,list.ActualWidth,height);
            drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(20,20,20)),null,area);
            drawing.DrawRectangle(new VisualBrush(list){Stretch=Stretch.None,AlignmentX=AlignmentX.Left,AlignmentY=AlignmentY.Top,ViewboxUnits=BrushMappingMode.Absolute,Viewbox=area},null,area);
        }
        var bitmap=new RenderTargetBitmap((int)(list.ActualWidth*2),(int)(height*2),192,192,PixelFormats.Pbgra32);bitmap.Render(sheet);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file=File.Create(Path.Combine(AppContext.BaseDirectory,"song-row.png"));encoder.Save(file);
    }
}
