using System;
using System.Collections.Generic;
using Scout.Core;
namespace Scout;

/// <summary>The shortcuts of the welcome of each page of music. They are ordinary addresses of the service, like the ones of its
/// own menu. No WPF, so it can be checked anywhere.</summary>
internal static class MusicPlaces
{
    internal enum Kind{Home,Library,Liked,New}
    internal sealed record Place(Kind Kind,string Address);

    /// <summary>Empty for a page that is not of music: that one opens at once.</summary>
    internal static IReadOnlyList<Place> Of(WebWidgetDescriptor page)=>page.Id switch
    {
        "spotify-web"=>[new(Kind.Home,page.Url),new(Kind.Library,"https://open.spotify.com/collection"),new(Kind.Liked,"https://open.spotify.com/collection/tracks")],
        "apple-music-web"=>[new(Kind.Home,Apple("home")),new(Kind.Library,Apple("library/recently-added")),new(Kind.New,Apple("new"))],
        "youtube-music"=>[new(Kind.Home,page.Url),new(Kind.Library,"https://music.youtube.com/library"),new(Kind.Liked,"https://music.youtube.com/playlist?list=LM")],
        _=>[]
    };

    // Without the country it goes to the shop of the United States.
    static string Apple(string place)=>$"https://music.apple.com/{MusicOrder.Country(null)}/{place}";

    internal static string Name(Kind kind,bool english)=>kind switch
    {
        Kind.Home=>english?"Home":"Inicio",
        Kind.Library=>english?"Your library":"Tu biblioteca",
        Kind.Liked=>english?"Liked songs":"Tus me gusta",
        _=>english?"New":"Novedades"
    };
}
