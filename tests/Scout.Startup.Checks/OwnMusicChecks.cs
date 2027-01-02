using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Scout;
internal static partial class Program
{
    /// <summary>What the invented pages of <see cref="RunSongPlayChecks"/> have under the addresses of the user's own music; null for the rest.</summary>
    static string? OwnMusicPage(string id,Uri asked)
    {
        string path=asked.AbsolutePath;
        // Drawn after a moment, as the real ones.
        static string Later(string html)=>"setTimeout(()=>add(`"+html+"`),500);";
        static string Links(string each,params (string Name,string Address)[] lists)=>string.Concat(lists.Select(one=>string.Format(each,one.Name,one.Address)));
        switch(id)
        {
            case "apple-music-web" when path.EndsWith("/library/all-playlists",StringComparison.Ordinal):
                return Later(Links("<a href='/library/playlist/{1}'>{0}</a>",("Canciones favoritas","p.favoritas"),("Gym 2026","p.gym"),("Viaje al mar","p.mar"),("Viaje al norte","p.norte")));
            case "apple-music-web" when path.Contains("/library/playlist/",StringComparison.Ordinal):
                return "window.MusicKit={getInstance:()=>({playbackState:song?2:0})};"+Later("<div data-testid='track-list-item'><button data-testid='play-button' onclick=\"play(location.pathname.split('/').pop())\">Oír</button></div><div data-testid='track-list-item'><button data-testid='play-button' onclick=\"play('otra')\">Oír</button></div>");
            case "spotify-web" when path.StartsWith("/collection",StringComparison.Ordinal)||path=="/playlist/manejar":
                // Without an account there is nothing here but the invitation.
                return "if(!localStorage.account)add(`<button data-testid='login-button'>Entrar</button>`);else "+
                    Later("<div id='listrow-title-spotify:playlist:manejar'>Para manejar</div><div data-testid='action-bar-row'><button data-testid='play-button' onclick=\"play(location.pathname.split('/').pop())\">Oír</button></div>");
            case "youtube-music" when path=="/playlist":
                return Later("<ytmusic-responsive-list-item-renderer><a href='channel/7'>Artista</a><a href='watch?v=de-${new URL(location.href).searchParams.get('list')}&list=x'>Primera</a></ytmusic-responsive-list-item-renderer>");
            case "youtube-music" when path=="/library/playlists":
                return Later("<ytmusic-two-row-item-renderer><a href='playlist?list=fiesta'>Fiesta</a></ytmusic-two-row-item-renderer>");
            default:return null;
        }
    }

    /// <summary>«Mis favoritos», «mi playlist del gym»: what is theirs, and never another thing instead.</summary>
    static async Task RunOwnMusicChecks(MainWindow window,CoreWebView2 apple,CoreWebView2 spotify,CoreWebView2 youtube,Func<Func<Task<bool>>,TimeSpan?,Task<bool>> until)
    {
        string Notice()=>((TextBlock)Get(window,"Toast")!).Text;
        static async Task<string> Pressed(CoreWebView2 core)=>await core.ExecuteScriptAsync("typeof presses==='undefined'?'':presses.join()");
        async Task Plays(CoreWebView2 core,string text,string pressed)
        {
            Check(window.TrySongOrder(text),$"own music: «{text}» is understood");
            Check(await until(async()=>await Pressed(core)=="\""+pressed+"\""&&core.IsDocumentPlayingAudio,TimeSpan.FromSeconds(30)),$"own music: and it plays that ({core.Source}, {await Pressed(core)}, {Notice()})");
        }
        await Plays(apple,"Reproduce mis favoritos de Apple Music","p.favoritas");
        await Task.Delay(3000);
        Check(await Pressed(apple)=="\"p.favoritas\""&&apple.IsDocumentPlayingAudio,"own music: pressed once ("+await Pressed(apple)+")");
        await Plays(apple,"pon mi playlist del gym en Apple Music","p.gym");
        await Plays(apple,"pon algo en Apple Music","p.favoritas"); // Nothing in particular: something they like.

        // More than one could be, or none: it says so and plays nothing.
        Check(window.TrySongOrder("reproduce mi playlist Viaje en Apple Music")&&await until(()=>Task.FromResult(Notice().StartsWith("Hay varias playlists",StringComparison.Ordinal)),null),"own music: with two that could be, it does not choose ("+Notice()+")");
        Check(window.TrySongOrder("reproduce mi playlist Boda en Apple Music")&&await until(()=>Task.FromResult(Notice().StartsWith("No encuentro «Boda»",StringComparison.Ordinal)),TimeSpan.FromSeconds(30)),"own music: what is not there, it says ("+Notice()+")");
        await Task.Delay(1500);
        Check(!apple.IsDocumentPlayingAudio&&apple.Source.EndsWith("/library/all-playlists",StringComparison.Ordinal),"own music: and nothing else is put instead ("+apple.Source+")");

        // Without an account it waits, and goes on by itself.
        Check(window.TrySongOrder("reproduce lo que me gusta en Spotify")&&await until(()=>Task.FromResult(Notice().StartsWith("Inicia sesión en Spotify",StringComparison.Ordinal)),null),"own music: without an account, it asks to sign in ("+Notice()+")");
        await spotify.ExecuteScriptAsync("localStorage.account=1;document.querySelector('[data-testid=login-button]').remove()");
        Check(await until(async()=>await Pressed(spotify)=="\"tracks\""&&spotify.IsDocumentPlayingAudio,TimeSpan.FromSeconds(30)),"own music: once signed in it plays ("+spotify.Source+", "+await Pressed(spotify)+")");
        await Plays(spotify,"pon mi playlist Para manejar en Spotify","manejar");
        await spotify.ExecuteScriptAsync("localStorage.clear()");

        await Plays(youtube,"pon mis me gusta en YouTube Music","de-LM");
        await Plays(youtube,"reproduce mi playlist fiesta en YouTube Music","de-fiesta");
        await Plays(youtube,"Pon algo de música en YouTube Music","de-LM");
    }
}
