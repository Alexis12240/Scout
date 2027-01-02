using System;
using System.Collections.Generic;
using System.Linq;
using Scout.Core;
namespace Scout;

/// <summary>What belongs to the session of each web page, so turning one off can erase it. No WPF, so it can be checked
/// anywhere.</summary>
internal static class WebSession
{
    /// <summary>The site of the page and the one where its account signs in.</summary>
    static string[] Sites(string page)=>page switch
    {
        "whatsapp-web"=>["whatsapp.com"],
        "apple-music-web"=>["apple.com"],
        "spotify-web"=>["spotify.com"],
        "google-calendar"=>["google.com"],
        "youtube-music"=>["youtube.com","google.com"],
        "outlook-calendar"=>["live.com","outlook.com","microsoft.com","microsoftonline.com"],
        _=>[]
    };

    /// <summary>Whether the browser of Scout keeps its sessions in the same folder as these pages. Then closing one here
    /// also closes it there, and that is said first.</summary>
    internal static readonly bool SharedWithBrowser=true;

    /// <summary>The cookie each site only has with a session open. Only its name is looked at. A page that is not here has
    /// none that can be trusted.</summary>
    static (string Site,string Cookie)? Mark(string page)=>page.ToLowerInvariant() switch
    {
        "apple-music-web"=>("apple.com","media-user-token"),
        "spotify-web"=>("spotify.com","sp_dc"),
        "google-calendar"=>("google.com","SID"),
        "youtube-music"=>("youtube.com","LOGIN_INFO"),
        _=>null
    };

    /// <summary>Whether it can be told that the page has a session.</summary>
    internal static bool Tells(string page)=>Mark(page) is not null;

    internal static bool SignedIn(string page,IEnumerable<(string Name,string Host)> cookies)
        =>Mark(page) is {} mark&&cookies.Any(cookie=>cookie.Name==mark.Cookie&&Owns([mark.Site],cookie.Host));

    /// <summary>Google leads here when it does not accept a browser inside another program.</summary>
    internal static bool IsRefusal(string? address)
        =>Uri.TryCreate(address,UriKind.Absolute,out var at)&&at.Host=="accounts.google.com"
            &&(at.AbsolutePath.EndsWith("/signin/rejected",StringComparison.Ordinal)||at.Query.Contains("disallowed_useragent",StringComparison.Ordinal));

    /// <summary>Who opens the door of the page, to name them when they do not.</summary>
    internal static string Keeper(WebWidgetDescriptor page)=>Sites(page.Id.ToLowerInvariant()).Contains("google.com")?"Google":page.Title;

    /// <summary>Every site of the page, also the ones another page uses.</summary>
    internal static IReadOnlyList<string> All(string page)=>Sites(page.ToLowerInvariant());

    /// <summary>Where these sites keep things besides their cookies: their pages and the ones where the account signs in.</summary>
    static readonly string[] Doors=
    [
        "web.whatsapp.com","www.whatsapp.com",
        "music.apple.com","authorize.music.apple.com","auth.music.apple.com","idmsa.apple.com","appleid.apple.com","account.apple.com","www.apple.com",
        "open.spotify.com","accounts.spotify.com","challenge.spotify.com","www.spotify.com",
        "calendar.google.com","accounts.google.com","myaccount.google.com","www.google.com",
        "music.youtube.com","www.youtube.com","accounts.youtube.com",
        "outlook.live.com","login.live.com","account.live.com","login.microsoftonline.com","account.microsoft.com","www.microsoft.com"
    ];

    /// <summary>Every address of these sites to empty. One of another site, that another page may still use, is left alone.</summary>
    /// <param name="page">The address of the page.</param>
    /// <param name="cookies">The hosts that had left a cookie, which may start with a dot.</param>
    internal static IReadOnlyList<string> Origins(string page,IReadOnlyList<string> sites,IEnumerable<string> cookies)
        =>[..Doors.Concat(cookies.Select(host=>host.TrimStart('.').ToLowerInvariant())).Where(host=>Owns(sites,host)).Select(host=>"https://"+host)
            .Prepend(new Uri(page).GetLeftPart(UriPartial.Authority)).Distinct()];

    /// <summary>The other pages that lose their session with this one.</summary>
    internal static IReadOnlyList<WebWidgetDescriptor> Together(string page,IEnumerable<string> on)
        =>[..WebWidgetCatalog.ResolveEnabled(on).Where(other=>!string.Equals(other.Id,page,StringComparison.OrdinalIgnoreCase)&&All(other.Id).Intersect(All(page)).Any())];

    /// <summary>The sites to erase; one that another page still on also uses stays.</summary>
    internal static IReadOnlyList<string> Leaving(string page,IEnumerable<string> stillOn)
    {
        var kept=stillOn.Where(id=>!string.Equals(id,page,StringComparison.OrdinalIgnoreCase)).SelectMany(id=>Sites(id.ToLowerInvariant())).ToHashSet();
        return [..Sites(page.ToLowerInvariant()).Where(site=>!kept.Contains(site))];
    }

    /// <summary>The other page that keeps the same account open, if there is one.</summary>
    internal static WebWidgetDescriptor? Shared(string page,IEnumerable<string> stillOn)
        =>WebWidgetCatalog.ResolveEnabled(stillOn.Where(id=>!string.Equals(id,page,StringComparison.OrdinalIgnoreCase))).FirstOrDefault(other=>Sites(other.Id).Intersect(Sites(page.ToLowerInvariant())).Any());

    /// <param name="host">Of a cookie, which may start with a dot, or of an address.</param>
    internal static bool Owns(IEnumerable<string> sites,string host)
    {
        host=host.TrimStart('.').ToLowerInvariant();
        return sites.Any(site=>host==site||host.EndsWith("."+site,StringComparison.Ordinal)||site=="google.com"&&GoogleOfACountry(host));
    }

    static bool GoogleOfACountry(string host)
    {
        var parts=host.Split('.');
        int at=Array.LastIndexOf(parts,"google");
        return at>=0&&parts.Length-at-1 is 1 or 2&&parts[(at+1)..].All(part=>part.Length is 2 or 3);
    }
}
