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
