using System.IO;
using System.Reflection;
using System.Text;
using Microsoft.Web.WebView2.Core;
using Scout;
using Scout.Core;
internal static partial class Program
{
    /// <summary>What was asked for sounds by itself, in the window of the order. The pages are invented ones, with the shape of the real ones and under
    /// their names: nothing goes out to the internet.</summary>
    static async Task RunSongPlayChecks(MainWindow window,Dictionary<string,WebWidgetWindow> windows,TimeSpan limit)
    {
        var island=typeof(MainWindow).GetField("islandHasSong",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var folder=Directory.CreateTempSubdirectory("scout-song-play-");
        async Task<bool> Until(Func<Task<bool>> ready,TimeSpan? patience=null)
        {
            for(var end=DateTime.UtcNow+(patience??limit);!await ready();await Task.Delay(50))if(DateTime.UtcNow>end)return false;
            return true;
        }
        try
        {
            WriteTone(folder.FullName,30);
            byte[] tone=File.ReadAllBytes(Path.Combine(folder.FullName,"tone.wav"));
            const string start="<!doctype html><meta charset='utf-8'><title>Prueba</title><main></main><script>const presses=[];let song=null;"+
                // The same button stops it and goes on, and says which of the two it would do.
                "function play(name){presses.push(name);const by=window.event?.target;if(song){song.paused?song.play():song.pause();return}song=new Audio('/tone.wav');song.loop=true;"+
                "song.onplay=()=>by?.setAttribute?.('aria-label','Pausar');song.onpause=()=>by?.setAttribute?.('aria-label','Reproducir');song.play()}"+
                "function add(html){document.querySelector('main').insertAdjacentHTML('beforeend',html)}";
            async Task<CoreWebView2> Serve(string id,Func<Uri,string> page)
            {
                await ((Task)Call(window,"OpenWebWindow",WebWidgetCatalog.FindById(id)!,null)!).WaitAsync(limit);
                var inside=(WebWidgetPage)Get(windows[id],"page")!;
                await inside.Start().WaitAsync(limit);
                Check(await Until(()=>Task.FromResult(inside.Core is not null&&inside.State is not WebPageState.Opening)),"song plays: the window of "+id+" is there");
                var core=inside.Core!;
                core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
                core.WebResourceRequested+=(_,e)=>
                {
                    var asked=new Uri(e.Request.Uri);
                    bool sound=asked.AbsolutePath=="/tone.wav";
                    e.Response=core.Environment.CreateWebResourceResponse(new MemoryStream(sound?tone:Encoding.UTF8.GetBytes(start+(OwnMusicPage(id,asked)??page(asked))+"</script>")),200,"OK","Content-Type: "+(sound?"audio/wav":"text/html; charset=utf-8"));
                };
                return core;
            }
            static async Task<string> Pressed(CoreWebView2 core)=>await core.ExecuteScriptAsync("typeof presses==='undefined'?'':presses.join()");

            island.SetValue(window,(Func<bool>)(()=>false));
            var apple=await Serve("apple-music-web",asked=>asked.AbsolutePath.EndsWith("/search",StringComparison.Ordinal)
                // The results take a moment, and what cannot be played with a button goes first.
                ?"setTimeout(()=>add(\"<div data-testid='top-search-list-result'><a href='/mx/music-video/x/1'>Video</a></div><div data-testid='top-search-list-result'><a href='\"+(location.search.includes('Shakira')?'/mx/artist/x/7':'/mx/album/x/5?i=52')+\"'>Primero</a></div>\"),500);"
                :asked.AbsolutePath.Contains("/artist/",StringComparison.Ordinal)
                ?"window.MusicKit={getInstance:()=>({playbackState:song?2:0})};add(\"<button data-testid='play-button' onclick=\\\"play('disco')\\\">Disco</button><div data-testid='track-lockup'><button data-testid='play-button' onclick=\\\"play('conocida')\\\">Conocida</button></div>\");"
                // Drawn before it hears: the first press is lost, as in the real one.
                :"window.MusicKit={getInstance:()=>({playbackState:song?2:0})};add(\"<div data-testid='track-list-item' class='row'><button data-testid='play-button'>Una</button></div><div data-testid='track-list-item' class='row songs-list-row--selected'><button data-testid='play-button'>Dos</button></div>\");"+
                 "setTimeout(()=>document.querySelectorAll('button').forEach(one=>one.onclick=()=>play(one.textContent)),1500);");
            Check(window.TrySongOrder("reproduce Noche de verano en Apple Music"),"song plays: asked for in Apple Music");
            Check(await Until(()=>Task.FromResult(apple.IsDocumentPlayingAudio)),"song plays: it sounds by itself ("+apple.Source+", "+await Pressed(apple)+")");
            await Task.Delay(3500);
            Check(await Pressed(apple)=="\"Dos\""&&apple.IsDocumentPlayingAudio,"song plays: the song that was found inside its album, pressed until it was heard and not once more ("+await Pressed(apple)+")");
            Check(window.TrySongOrder("reproduce Shakira en Apple Music")&&await Until(async()=>await Pressed(apple)=="\"conocida\""),"song plays: of an artist, the best known one ("+await Pressed(apple)+")");
            Check(window.TrySongOrder("busca Noche de verano en Apple Music")&&await Until(()=>Task.FromResult(apple.Source.EndsWith("/search?term=Noche%20de%20verano",StringComparison.Ordinal))),"song plays: only looked for");
            await Task.Delay(2500);
            Check(apple.Source.EndsWith("/search?term=Noche%20de%20verano",StringComparison.Ordinal)&&!apple.IsDocumentPlayingAudio,"song plays: it stays in the results and nothing sounds ("+apple.Source+")");

            var spotify=await Serve("spotify-web",asked=>"setTimeout(()=>add(\"<div data-testid='top-result-card'><a href='\"+(location.pathname.includes('Shakira')?'/intl-es/artist/7':'/playlist/7')+\"'>Mejor</a><button data-testid='play-button' onclick=\\\"play('mejor')\\\">Oír</button></div>"+
                "<div data-testid='tracklist-row'><button onclick=\\\"play('primera')\\\">Oír</button><button data-testid='more-button'>Más</button></div>\"),500);"+
                "const hear=play;if(location.pathname.includes('Tarde')){let lost=2;play=name=>{if(lost-->0)return;hear(name)}}"+
                "if(location.pathname.includes('Cuenta')){add(\"<button data-testid='login-button'>Entrar</button>\");play=name=>{if(document.querySelector('[data-testid=login-button]'))window.invited=(window.invited??0)+1;else hear(name)}}");
            Check(window.TrySongOrder("reproduce Noche de verano en Spotify")&&await Until(async()=>await Pressed(spotify)=="\"primera\""),"song plays: in Spotify, the first song and not a list of anybody ("+await Pressed(spotify)+")");
            Check(await Until(()=>Task.FromResult(spotify.IsDocumentPlayingAudio)),"song plays: and it sounds");
            // The player was still getting ready: the first press is lost.
            Check(window.TrySongOrder("reproduce Tarde en Spotify")&&await Until(()=>Task.FromResult(spotify.Source.Contains("Tarde",StringComparison.Ordinal)&&spotify.IsDocumentPlayingAudio),TimeSpan.FromSeconds(25)),"song plays: in Spotify, pressed again until it is heard");
            await Task.Delay(3000);
            Check(await Pressed(spotify)=="\"primera\""&&spotify.IsDocumentPlayingAudio,"song plays: and not once more ("+await Pressed(spotify)+")");
            // Without an account it invites to sign in, and the order waits.
            Check(window.TrySongOrder("reproduce Cuenta en Spotify")&&await Until(async()=>await spotify.ExecuteScriptAsync("window.invited??0")=="1"),"song plays: without an account, its invitation to sign in");
            await Task.Delay(3000);
            Check(await spotify.ExecuteScriptAsync("window.invited")=="1"&&!spotify.IsDocumentPlayingAudio,"song plays: only once");
            await spotify.ExecuteScriptAsync("document.querySelector('[data-testid=login-button]').remove()");
            Check(await Until(()=>Task.FromResult(spotify.IsDocumentPlayingAudio))&&await Pressed(spotify)=="\"primera\"","song plays: once signed in it plays by itself ("+await Pressed(spotify)+")");
            Check(window.TrySongOrder("reproduce Shakira en Spotify")&&await Until(async()=>await Pressed(spotify)=="\"mejor\""),"song plays: the artist, when that is the best result ("+await Pressed(spotify)+")");
            await Task.Delay(3000);
            Check(await Pressed(spotify)=="\"mejor\"","song plays: pressed once ("+await Pressed(spotify)+")");

            var youtube=await Serve("youtube-music",asked=>asked.AbsolutePath=="/search"
                ?"setTimeout(()=>add(\"<ytmusic-card-shelf-renderer><a href='channel/7'>Artista</a><a href='watch?v=abc&list=x'>Primera</a></ytmusic-card-shelf-renderer>\"),500);"
                :"play(new URL(location.href).searchParams.get('v'));");
            Check(window.TrySongOrder("reproduce Noche de verano en YouTube Music")&&await Until(()=>Task.FromResult(youtube.IsDocumentPlayingAudio))&&await Pressed(youtube)=="\"abc\"","song plays: in YouTube Music, the first song of the results ("+youtube.Source+")");

            await RunOwnMusicChecks(window,apple,spotify,youtube,Until);

            // As it starts by itself, the window leaves by itself.
            island.SetValue(window,(Func<bool>)(()=>true));
            Check(window.TrySongOrder("reproduce Shakira en Spotify")&&await Until(()=>Task.FromResult(spotify.IsDocumentPlayingAudio&&!windows["spotify-web"].IsVisible)),"song plays: and with the island ready, only the island stays");
            string presses=await Pressed(spotify);
            Check(window.TrySongOrder("reproduce Shakira en Spotify"),"song plays: asked for again while it plays");
            await Task.Delay(3000);
            Check(await Pressed(spotify)==presses&&spotify.IsDocumentPlayingAudio,"song plays: it goes on and is not stopped ("+presses+", then "+await Pressed(spotify)+")");
        }
        finally
        {
            island.SetValue(window,null);
            foreach(string id in new[]{"apple-music-web","spotify-web","youtube-music"})if(windows.TryGetValue(id,out var open))open.Finish();
            try{folder.Delete(true);}catch(IOException){}
        }
    }
}
