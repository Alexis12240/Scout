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
            Check(row is {IsBest:true,Title:"Noche de verano",Subtitle:"Buscar en Spotify"}&&row.BestAction==UiText.Get(UiStrings.ActionSearch),"song: the tall row names the song and where it is looked for");
            Check(ReferenceEquals(((ListBox)Get(window,"Results")!).SelectedItem,row),"song: it is the one that Enter runs");
            Check(!await window.TryWrittenOrder()&&windows.Count==0,"song: written, Enter leaves it to its row");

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

            // With several pages on and none named, the last one is first and the others follow.
            settings.EnabledWebWidgets=["apple-music-web","spotify-web","youtube-music"];
            string State()
            {
                var shown=(ResultPublisher<ResultItem>)Get(window,"results")!;
                return $"[{box.Text}|page {Get(window,"internalPageOpen")}|web {Get(window,"webVisible")}|mode {Get(window,"mode")}|compact {Get(window,"compact")}|visible {window.IsVisible}|{shown.QueryKey}|published {shown.Publications}|last {((LastMusicPage)Get(window,"lastMusicPage")!).Id}|on {string.Join(" ",settings.EnabledWebWidgets)}|asked {MusicOrder.Parse(box.Text)}|{string.Join(", ",shown.Visible.Select(one=>one.Group+"/"+one.Title))}]";
            }
            string first3=State();
            await Offer("reproduce Noche de verano");
            string second3=State();
            if(((ResultPublisher<ResultItem>)Get(window,"results")!).Visible.All(one=>one.Command?.Id!=MusicOrder.Command))
            {
                await Task.Delay(1500);
                Console.WriteLine("song: before "+first3+"\nsong: right after "+second3+"\nsong: later "+State());
            }
            var offers=((ResultPublisher<ResultItem>)Get(window,"results")!).Visible.Where(one=>one.Command?.Id==MusicOrder.Command).ToArray();
            Check(offers.Select(one=>one.Subtitle).SequenceEqual(["Buscar en Spotify","Buscar en Apple Music","Buscar en YouTube Music"])
                &&offers[0].IsBest&&offers.Skip(1).All(one=>one.Group==ResultGroups.AlsoIn),"song: with no page named, the others that are on are offered below ("+string.Join(", ",((ResultPublisher<ResultItem>)Get(window,"results")!).Visible.Select(one=>one.Group+"/"+one.Title+"/"+one.Subtitle))+")");
            Check(ReferenceEquals(((ListBox)Get(window,"Results")!).SelectedItem,offers[0]),"song: and Enter still runs the first one");
            await Task.Delay(400);
            DrawRow((ListBox)Get(window,"Results")!);
            await ((Task)Call(window,"ExecuteItem",offers[1])!).WaitAsync(limit);
            Check(windows["apple-music-web"].IsVisible&&!windows["spotify-web"].IsVisible&&Going("apple-music-web")!.EndsWith("/search?term=Noche%20de%20verano",StringComparison.Ordinal),"song: choosing another page looks for it there");
            Check((await Offer("reproduce Noche de verano en Spotify"))?.IsBest==true
                &&((ResultPublisher<ResultItem>)Get(window,"results")!).Visible.Count(one=>one.Command?.Id==MusicOrder.Command)==1,"song: with the page named, only that one is offered");

            await RunSongToIslandChecks(window,windows,limit);
        }
        finally
        {
            settings.EnabledWebWidgets=enabled;
            foreach(var open in windows.Values.ToArray())open.Finish();
            Call(window,"HideNotice");box.Clear();
            if(!window.IsVisible)Call(window,"ShowScout");
        }
    }

    /// <summary>The small window leaves when the song starts. The page is an invented one under the name of the real one, with a tone.</summary>
    static async Task RunSongToIslandChecks(MainWindow window,Dictionary<string,WebWidgetWindow> windows,TimeSpan limit)
    {
        var spotify=windows["spotify-web"];
        var folder=Directory.CreateTempSubdirectory("scout-song-");
        var island=typeof(MainWindow).GetField("islandHasSong",BindingFlags.Instance|BindingFlags.NonPublic)!;
        async Task<bool> Until(Func<bool> ready)
        {
            for(var end=DateTime.UtcNow+limit;!ready();await Task.Delay(50))if(DateTime.UtcNow>end)return false;
            return true;
        }
        try
        {
            using(var writer=new BinaryWriter(File.Create(Path.Combine(folder.FullName,"tone.wav"))))
            {
                const int rate=8000,length=rate*2;
                writer.Write("RIFF"u8);writer.Write(36+length);writer.Write("WAVEfmt "u8);writer.Write(16);writer.Write((short)1);writer.Write((short)1);
                writer.Write(rate);writer.Write(rate);writer.Write((short)1);writer.Write((short)8);writer.Write("data"u8);writer.Write(length);
                for(int at=0;at<length;at++)writer.Write((byte)(128+60*Math.Sin(at*2*Math.PI*440/rate)));
            }
            File.WriteAllText(Path.Combine(folder.FullName,"index.html"),"<title>Prueba</title><audio loop preload='auto' src='tone.wav'></audio>");
            var core=spotify.Core!;
            core.SetVirtualHostNameToFolderMapping("open.spotify.com",folder.FullName,CoreWebView2HostResourceAccessKind.Allow);
            async Task Play()
            {
                core.Navigate("https://open.spotify.com/index.html");
                for(var end=DateTime.UtcNow+limit;await core.ExecuteScriptAsync("document.querySelector('audio')?.duration>0")!="true";await Task.Delay(50))if(DateTime.UtcNow>end)throw new TimeoutException("the song never loaded");
                await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate","{\"expression\":\"document.querySelector('audio').play()\",\"awaitPromise\":true,\"userGesture\":true}").WaitAsync(limit);
                Check(await Until(()=>core.IsDocumentPlayingAudio),"song: the page plays");
            }

            island.SetValue(window,(Func<bool>)(()=>false));
            Check(window.TrySongOrder("reproduce Bailando en Spotify")&&spotify.IsVisible,"song: it is asked for again");
            await Task.Delay(1000);
            Check(spotify is {IsVisible:true,Leaving:false},"song: with nothing playing, the small window stays");
            await Play();
            await Task.Delay(1500);
            Check(spotify is {IsVisible:true,Leaving:false},"song: it also stays while the island has nothing to show");
            island.SetValue(window,(Func<bool>)(()=>true));
            Check(await Until(()=>!spotify.IsVisible),"song: once it plays, the small window leaves by itself");
            await Task.Delay(500);
            Check(core.IsDocumentPlayingAudio&&window.IsVisible,"song: the music goes on and the bar is still there");

            await ((Task)Call(window,"OpenWebWindow",spotify.Page,null)!).WaitAsync(limit);
            await Task.Delay(1500);
            Check(spotify is {IsVisible:true,Leaving:false},"song: opened again by hand, it stays");

            Check(window.TrySongOrder("reproduce Bailando en Spotify"),"song: another order");
            typeof(WebWidgetWindow).GetProperty("Pinned",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(spotify,true);
            await Play();
            await Task.Delay(1500);
            Check(spotify is {IsVisible:true,Leaving:false},"song: pinned, it stays too");
        }
        finally
        {
            island.SetValue(window,null);
            spotify.Finish();
            try{folder.Delete(true);}catch(IOException){}
        }
    }

    static void DrawRow(ListBox list)
    {
        const double height=240;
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
