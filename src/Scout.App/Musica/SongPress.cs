using System;
using System.Text.Json;
namespace Scout;

/// <summary>Plays what was asked for as the user would, in the page itself and once for each order: in Apple Music and in YouTube Music it
/// follows the first result, and then the first one presses its play button; in Spotify the button is already beside the result.</summary>
internal static class SongPress
{
    /// <summary>With a slow connection. Later than this, the page stays as it is and the user chooses.</summary>
    internal static readonly TimeSpan Longest=TimeSpan.FromSeconds(30),Look=TimeSpan.FromMilliseconds(250),Again=TimeSpan.FromSeconds(2.5);
    const string Apple="apple-music-web",Spotify="spotify-web",YouTube="youtube-music";

    /// <summary>Apple Music arrives already drawn, and it may not hear the first press yet; the player of Spotify may still be getting ready.</summary>
    internal static int Presses(string page)=>page is Apple or Spotify?4:1;

    /// <summary>To sign in, with the order still waiting.</summary>
    internal static readonly TimeSpan SignIn=TimeSpan.FromMinutes(5);

    /// <summary>"out" when the page plays nothing without an account and there is none. While it is being written, the page is another one.</summary>
    internal static string? Account(string page)=>page==Spotify
        ?Guarded("return location.hostname!=='open.spotify.com'||document.querySelector('[data-testid=\"login-button\"]')?'out':'in';"):null;

    /// <summary>The address of the first result, or "" while there is none. The search has to be the one that was asked for: for a moment the
    /// page may still be the one before. Null when there is no need to go anywhere.</summary>
    internal static string? First(string page,string song)=>page switch
    {
        Apple=>Guarded("const here=new URL(location.href);if(!/\\/search$/.test(here.pathname)||here.searchParams.get('term')!=="+Text(song)+")return '';"+
            "for(const one of document.querySelectorAll('[data-testid=\"top-search-result\"],[data-testid=\"top-search-list-result\"]')){"+
            "const link=(one.matches('a[href]')?one:one.querySelector('a[href]'))?.href;if(link&&/\\/(artist|album|song|playlist)\\//.test(new URL(link).pathname))return link}return '';"),
        // Its first song, also when the best result is an artist; the page plays it by itself when it gets there.
        YouTube=>Guarded("const here=new URL(location.href);if(here.pathname!=='/search'||here.searchParams.get('q')!=="+Text(song)+")return '';"+
            "return [...document.querySelectorAll('ytmusic-card-shelf-renderer a[href],ytmusic-responsive-list-item-renderer a[href]')].map(one=>one.href).find(link=>{const to=new URL(link);return to.pathname==='/watch'&&to.searchParams.has('v')})??'';"),
        _=>null
    };

    /// <summary>"pressed"; "going" when there is nothing more to do; "" when there is nothing to press yet or this is another place.</summary>
    /// <param name="to">Where the first result led, or what was looked for when it led nowhere.</param>
    internal static string Press(string page,string to)=>page switch
    {
        Apple=>Guarded("const last=u=>new URL(u,location.href).pathname.split('/').pop();if(last(location.href)!==last("+Text(to)+"))return '';"+
            // 0, 4, 5 and 10 are the states of its player in which nothing sounds and nothing is about to.
            "const state=window.MusicKit?.getInstance?.()?.playbackState;if(state===undefined)return '';if(![0,4,5,10].includes(state))return 'going';"+
            // The song that was looked for inside its album, the best known one of an artist, or the first of an album or a list.
            "const button=['[data-testid=\"track-list-item\"][class*=\"--selected\"] [data-testid=\"play-button\"]','main [data-testid=\"track-lockup\"] [data-testid=\"play-button\"]',"+
            "'main [data-testid=\"track-list-item\"] [data-testid=\"play-button\"]','main [data-testid=\"play-button\"]'].map(one=>document.querySelector(one)).find(one=>one&&!one.disabled);"+
            "if(!button)return '';button.click();return 'pressed';"),
        Spotify=>Guarded("const at=location.pathname.split('/');if(decodeURIComponent(at[at.indexOf('search')+1]??'')!=="+Text(to)+"||!at.includes('search'))return '';"+
            "const row=document.querySelector('[data-testid=\"tracklist-row\"] button');if(!row)return '';"+
            // The best result may be a list of anybody; an artist or an album is what was asked for.
            "const card=document.querySelector('[data-testid=\"top-result-card\"]'),kind=card?.querySelector('a[href]')?.getAttribute('href')??'';"+
            "const button=/\\/(artist|album)\\//.test(kind)&&card.querySelector('[data-testid=\"play-button\"]')||row;"+
            // Asked for again while it plays, the same button would stop it.
            "if(/^paus/i.test(button.getAttribute('aria-label')??''))return 'going';button.click();return 'pressed';"),
        _=>Guarded("return 'going';")
    };

    /// <summary>Only within the page itself.</summary>
    internal static bool Leads(string page,string address)=>MusicOrder.Address(page,"") is {} site&&PageStep.SameSite(site,address);

    static string Text(string text)=>JsonSerializer.Serialize(text);
    static string Guarded(string body)=>"(()=>{try{"+body+"}catch{return ''}})()";
}
