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
            // The news of the version open by themselves some time after Scout starts, over the list: they are read and closed first.
            if((bool)Get(window,"internalPageOpen")!)Call(window,"CloseInternalPage",true);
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

            // As the dictation wrote «Reproduce Eslabon Armado en YouTube Music».
            Check(await Offer("Reproduces la bon armado en YouTube Music") is {IsBest:true,Title:"Eslabon Armado",Subtitle:"Reproducir en YouTube Music"},"song: an artist whose name was misheard is the first row");

            var row=await Offer("reproduce Noche de verano en Spotify");
            Check(row is {IsBest:true,Title:"Noche de verano",Subtitle:"Reproducir en Spotify"}&&row.BestAction==UiText.Get(UiStrings.Play),$"song: the tall row names the song and where it is looked for (best {row?.IsBest}, '{row?.Title}', '{row?.Subtitle}', '{row?.BestAction}', page {Get(window,"internalPageOpen")})");
            Check(ReferenceEquals(((ListBox)Get(window,"Results")!).SelectedItem,row),"song: it is the one that Enter runs");
            Check(!await window.TryWrittenOrder()&&windows.Count==0,"song: written, Enter leaves it to its row");
            Check(await Offer("busca Noche de verano en Spotify") is {Subtitle:"Buscar en Spotify"} only&&only.BestAction==UiText.Get(UiStrings.ActionSearch),"song: «busca» only looks for it");
            row=await Offer("reproduce Noche de verano en Spotify");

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
            await Offer("reproduce Noche de verano");
            var offers=((ResultPublisher<ResultItem>)Get(window,"results")!).Visible.Where(one=>one.Command?.Id==MusicOrder.Command).ToArray();
            Check(offers.Select(one=>one.Subtitle).SequenceEqual(["Reproducir en Spotify","Reproducir en Apple Music","Reproducir en YouTube Music"])
                &&offers[0].IsBest&&offers.Skip(1).All(one=>one.Group==ResultGroups.AlsoIn),"song: with no page named, the others that are on are offered below ("+string.Join(", ",((ResultPublisher<ResultItem>)Get(window,"results")!).Visible.Select(one=>one.Group+"/"+one.Title+"/"+one.Subtitle))+")");
            Check(ReferenceEquals(((ListBox)Get(window,"Results")!).SelectedItem,offers[0]),"song: and Enter still runs the first one");
            await Task.Delay(400);
            DrawRow((ListBox)Get(window,"Results")!);
            await ((Task)Call(window,"ExecuteItem",offers[1])!).WaitAsync(limit);
            Check(windows["apple-music-web"].IsVisible&&!windows["spotify-web"].IsVisible&&Going("apple-music-web")!.EndsWith("/search?term=Noche%20de%20verano",StringComparison.Ordinal),"song: choosing another page looks for it there");
            Check((await Offer("reproduce Noche de verano en Spotify"))?.IsBest==true
                &&((ResultPublisher<ResultItem>)Get(window,"results")!).Visible.Count(one=>one.Command?.Id==MusicOrder.Command)==1,"song: with the page named, only that one is offered");

            await RunSongToIslandChecks(window,windows,limit);
            await RunSongPlayChecks(window,windows,limit);
            await RunOneMusicChecks(window,windows,limit);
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
            WriteTone(folder.FullName);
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

    /// <summary>Two invented pages under the names of the real ones: the second to start silences the first, little by little.</summary>
    static async Task RunOneMusicChecks(MainWindow window,Dictionary<string,WebWidgetWindow> windows,TimeSpan limit)
    {
        var folder=Directory.CreateTempSubdirectory("scout-one-music-");
        async Task<bool> Until(Func<Task<bool>> ready)
        {
            for(var end=DateTime.UtcNow+limit;!await ready();await Task.Delay(50))if(DateTime.UtcNow>end)return false;
            return true;
        }
        async Task<CoreWebView2> Open(string id,string host)
        {
            await ((Task)Call(window,"OpenWebWindow",WebWidgetCatalog.FindById(id)!,$"https://{host}/index.html")!).WaitAsync(limit);
            var page=(WebWidgetPage)Get(windows[id],"page")!;
            // First it finds no address, and only then is the invented page put there.
            Check(await Until(()=>Task.FromResult(page.Core is not null&&page.State is WebPageState.Offline or WebPageState.Failed)),"one music: the window of "+id+" opens");
            var core=page.Core!;
            core.SetVirtualHostNameToFolderMapping(host,folder.FullName,CoreWebView2HostResourceAccessKind.Allow);
            core.Navigate($"https://{host}/index.html");
            Check(await Until(async()=>await core.ExecuteScriptAsync("window.song?.duration>0")=="true"),"one music: the song of "+id+" is ready");
            return core;
        }
        Task Play(CoreWebView2 core)=>core.CallDevToolsProtocolMethodAsync("Runtime.evaluate","{\"expression\":\"levels.length=0;song.play()\",\"awaitPromise\":true,\"userGesture\":true}").WaitAsync(limit);
        static async Task<bool> Says(CoreWebView2 core,string what)=>await core.ExecuteScriptAsync(what)=="true";
        try
        {
            WriteTone(folder.FullName);
            // The player is not in the document, as in several of the real pages, and beside it goes a silent moving cover.
            File.WriteAllText(Path.Combine(folder.FullName,"index.html"),"<title>Prueba</title><audio id='cover' muted loop preload='auto' src='tone.wav'></audio><script>const levels=[];window.song=new Audio('tone.wav');song.loop=true;song.volume=0.8;song.onvolumechange=()=>levels.push(song.volume)</script>");
            var spotify=await Open("spotify-web","open.spotify.com");
            await Play(spotify);
            Check(await Until(()=>Task.FromResult(spotify.IsDocumentPlayingAudio)),"one music: the first page is heard");
            var apple=await Open("apple-music-web","music.apple.com");
            Check(await Says(spotify,"!song.paused"),"one music: opening another page does not stop it");
            await Play(apple);
            Check(await Until(()=>Says(spotify,"song.paused")),"one music: when the second starts, the first stops");
            Check(await Says(spotify,"levels.filter(level=>level>0&&level<0.8).length>=3"),"one music: it goes down little by little");
            Check(await Says(spotify,"song.volume===0.8"),"one music: its own volume comes back");
            Check(await Says(apple,"!song.paused&&song.volume===0.8"),"one music: the second goes on as it was");
            Check(await Until(()=>Task.FromResult(!spotify.IsDocumentPlayingAudio)),"one music: the first is silent");
            // Only in the window on screen: out of sight, the browser itself stops what is silent.
            await apple.ExecuteScriptAsync("cover.play()");
            Check(await Until(()=>Says(apple,"!cover.paused&&cover.currentTime>0")),"one music: a silent cover moves beside the song");
            await Play(spotify);
            Check(await Until(()=>Says(apple,"song.paused"))&&await Says(spotify,"!song.paused"),"one music: and back again");
            Check(await Says(apple,"!cover.paused"),"one music: the silent cover is left alone");
            // From one to the other before the browser has said that the one before stopped.
            for(int turn=0;turn<6;turn++)
            {
                var (now,before)=turn%2==0?(apple,spotify):(spotify,apple);
                var since=System.Diagnostics.Stopwatch.StartNew();
                await Play(now);
                Check(await Until(()=>Says(before,"song.paused"))&&since.ElapsedMilliseconds<2000,$"one music: changing in a hurry also stops the one before at once ({turn+1}, {since.ElapsedMilliseconds} ms)");
                await Task.Delay(200);
                Check(await Says(now,"!song.paused&&song.volume===0.8"),"one music: and the one that was asked for goes on");
            }
            await Task.Delay(5000);
            Check(await Says(spotify,"!song.paused&&song.volume===0.8")&&await Says(apple,"song.paused"),"one music: and it stays that way");

            // One that does not answer, as a page with a lot to do: it goes on sounding by itself, and it must not be heard over the new one.
            bool answers=false;
            var busy=spotify.ExecuteScriptAsync("const end=Date.now()+9000;while(Date.now()<end);1");
            await Task.Delay(300);
            var wait=System.Diagnostics.Stopwatch.StartNew();
            await Play(apple);
            Check(await Until(()=>Task.FromResult(spotify.IsMuted))&&wait.ElapsedMilliseconds<4000&&!busy.IsCompleted,$"one music: a page that does not answer is left without sound meanwhile ({wait.ElapsedMilliseconds} ms)");
            await busy.WaitAsync(limit);answers=true;
            Check(answers&&await Until(()=>Says(spotify,"song.paused")),"one music: and it stops when it answers");
            Check(await Until(()=>Task.FromResult(!spotify.IsMuted))&&await Says(apple,"!song.paused"),"one music: with its sound back for the next time, and the other goes on");

            // Looking for what plays outside the document stops the page for a while: once is enough, until something new plays.
            object? Search()=>PagePlayers.Searched(apple);
            Check(await PagePlayers.Goes(apple),"one music: a player outside the document is found");
            var first=Search();
            Check(await PagePlayers.Goes(apple)&&ReferenceEquals(first,Search()),"one music: and not looked for again the next time");
            await apple.CallDevToolsProtocolMethodAsync("Runtime.evaluate","{\"expression\":\"song.pause();window.other=new Audio('tone.wav');other.loop=true;other.play()\",\"awaitPromise\":true,\"userGesture\":true}").WaitAsync(limit);
            // The browser tells of it once a second.
            Check(await Until(()=>PagePlayers.Goes(apple))&&!ReferenceEquals(first,Search()),"one music: a new one, later, is found too");
            await apple.ExecuteScriptAsync("other.pause()");
            Check(await Until(async()=>!await PagePlayers.Goes(apple)),"one music: in pause, nothing goes on");
            await Play(apple);

            // Any page, not only those of music: a film in the large panel.
            WriteTone(folder.FullName,20,"film.wav");
            File.WriteAllText(Path.Combine(folder.FullName,"film.html"),"<title>Video</title><script>const levels=[];window.song=document.createElement('video');song.src='film.wav';song.volume=0.8;document.documentElement.append(song)</script>");
            var tabs=(Dictionary<string,Microsoft.Web.WebView2.Wpf.WebView2>)Get(window,"webTabs")!;
            await ((Task)Call(window,"Navigate","https://scout-film.invalid/film.html","WebProfile",null,false,"browser")!).WaitAsync(limit);
            var film=tabs["browser"].CoreWebView2;
            Check(await Until(async()=>await film.ExecuteScriptAsync("location.protocol+document.readyState")=="\"chrome-error:complete\""),"one music: the large panel opens");
            film.SetVirtualHostNameToFolderMapping("scout-film.invalid",folder.FullName,CoreWebView2HostResourceAccessKind.Allow);
            film.Navigate("https://scout-film.invalid/film.html");
            Check(await Until(async()=>await film.ExecuteScriptAsync("window.song?.duration>0")=="true"),"one music: the film is ready");
            await Play(film);
            Check(await Until(()=>Says(apple,"song.paused"))&&await Says(film,"!song.paused"),"one music: a film in any page stops the music");
            await Play(spotify);
            Check(await Until(()=>Says(film,"song.paused"))&&await Says(spotify,"!song.paused"),"one music: and the music stops the film");
            // The sound of a message is not something to listen to.
            await film.ExecuteScriptAsync("window.bell=new Audio('tone.wav');bell.play();0");
            await Task.Delay(4000);
            Check(await Says(spotify,"!song.paused"),"one music: a short sound of another page stops nothing");
        }
        finally
        {
            foreach(string id in new[]{"spotify-web","apple-music-web"})if(windows.TryGetValue(id,out var open))open.Finish();
            Call(window,"CloseLargeTab","browser",true);
            try{folder.Delete(true);}catch(IOException){}
        }
    }

    static void WriteTone(string folder,int seconds=2,string name="tone.wav")
    {
        using(var writer=new BinaryWriter(File.Create(Path.Combine(folder,name))))
        {
            const int rate=8000;int length=rate*seconds;
            writer.Write("RIFF"u8);writer.Write(36+length);writer.Write("WAVEfmt "u8);writer.Write(16);writer.Write((short)1);writer.Write((short)1);
            writer.Write(rate);writer.Write(rate);writer.Write((short)1);writer.Write((short)8);writer.Write("data"u8);writer.Write(length);
            for(int at=0;at<length;at++)writer.Write((byte)(128+60*Math.Sin(at*2*Math.PI*440/rate)));
        }
    }

    static void DrawRow(ListBox list,string name="song-row.png")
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
        using var file=File.Create(Path.Combine(AppContext.BaseDirectory,name));encoder.Save(file);
    }
}
