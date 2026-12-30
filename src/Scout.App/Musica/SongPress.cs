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

    // --- Their own music

    /// <summary>Where the page keeps what they like and their lists; null for a page that is not of music.</summary>
    internal static string? Home(string page,OwnMusic own)=>page switch
    {
        Spotify=>"https://open.spotify.com/collection/tracks",
        Apple=>"https://music.apple.com/library/all-playlists",
        YouTube=>own.Playlist is null?"https://music.youtube.com/playlist?list=LM":"https://music.youtube.com/library/playlists",
        _=>null
    };

    /// <summary>"out" when there is no account, and then there is nothing of theirs.</summary>
    internal static string Signed(string page)=>page switch
    {
        Apple=>Guarded("return location.hostname!=='music.apple.com'||document.querySelector('[data-testid=\"sign-in-button\"]')?'out':'in';"),
        YouTube=>Guarded("return location.hostname!=='music.youtube.com'||document.querySelector('ytmusic-nav-bar a[href*=\"ServiceLogin\"],a.sign-in-link')?'out':'in';"),
        _=>Account(page)!
    };

    /// <summary>The address of their list; "" while it is not in sight, and "many" when more than one could be. Null when the page is already there.</summary>
    internal static string? Find(string page,OwnMusic own)
    {
        if(own.Playlist is null&&page!=Apple)return null;
        string lists=page switch
        {
            Apple=>"[...document.querySelectorAll('a[href*=\"/library/playlist/\"]')].map(a=>[a.getAttribute('aria-label')||a.textContent,a.href])",
            YouTube=>"[...document.querySelectorAll('ytmusic-two-row-item-renderer a[href*=\"playlist?list=\"],ytmusic-guide-entry-renderer a[href*=\"playlist?list=\"]')].map(a=>[a.textContent||a.title,new URL(a.getAttribute('href'),location.origin+'/').href])",
            _=>"[...document.querySelectorAll('[id^=\"listrow-title-spotify:playlist:\"]')].map(one=>[one.textContent,'https://open.spotify.com/playlist/'+one.id.split(':').pop()])"
        };
        // The page names the favorites in the language of the account.
        string wanted=JsonSerializer.Serialize(own.Playlist is {} name?name.StartsWith("para ",StringComparison.OrdinalIgnoreCase)?new[]{name,name[5..]}:[name]:["Canciones favoritas","Favorite Songs","Favourite Songs"]);
        return Guarded("const plain=t=>(t??'').normalize('NFD').replace(/[\\u0300-\\u036f]/g,'').toLowerCase().replace(/[^\\p{L}\\p{N}]+/gu,' ').trim();"+
            "const all=new Map("+lists+".map(([name,link])=>[link,plain(name)]).filter(one=>one[1]));"+
            "for(const wanted of "+wanted+".map(plain)){for(const fits of [n=>n===wanted,n=>(' '+n+' ').includes(' '+wanted+' '),n=>wanted.split(' ').every(w=>(' '+n+' ').includes(' '+w+' '))]){"+
            "const found=[...all].filter(one=>fits(one[1]));if(found.length===1)return found[0][0];if(found.length>1)return 'many'}}return '';");
    }

    /// <summary>In YouTube Music, its first song, which goes on with the rest. Null where the list has its own button.</summary>
    /// <param name="any">Any of those in sight: asked for «algo de música», the first one would always be the same.</param>
    internal static string? Lead(string page,bool any=false)=>page==YouTube
        ?Guarded("return [...document.querySelectorAll('ytmusic-responsive-list-item-renderer a[href*=\"watch?\"]')].map(a=>a.href).filter(link=>new URL(link).searchParams.has('list')).at("+(any?"Math.floor(Math.random()*document.querySelectorAll('ytmusic-responsive-list-item-renderer a[href*=\"watch?\"]').length)":"0")+")??'';"):null;

    /// <summary>Like <see cref="Press"/>, on the page of a list.</summary>
    internal static string PressList(string page,string to)=>page==Spotify
        ?Guarded("if(location.pathname.split('/').pop()!==new URL("+Text(to)+").pathname.split('/').pop())return '';"+
            "const button=document.querySelector('[data-testid=\"action-bar-row\"] [data-testid=\"play-button\"]');if(!button||button.disabled)return '';"+
            "if(/^paus/i.test(button.getAttribute('aria-label')??''))return 'going';button.click();return 'pressed';")
        :Press(page,to);

    /// <summary>Only within the page itself.</summary>
    internal static bool Leads(string page,string address)=>MusicOrder.Address(page,"") is {} site&&PageStep.SameSite(site,address);

    static string Text(string text)=>JsonSerializer.Serialize(text);
    static string Guarded(string body)=>"(()=>{try{"+body+"}catch{return ''}})()";
}
