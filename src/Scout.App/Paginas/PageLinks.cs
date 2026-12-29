using System;
using Scout.Core;
namespace Scout;

/// <summary>Where a link goes when a page asks for another window. No WPF, so it can be checked anywhere.</summary>
internal static class PageLinks
{
    internal enum Way{Nowhere,InScout,Outside}

    /// <param name="page">The web widget it comes from.</param>
    internal static Way For(string page,string? address,bool asked)
    {
        if(!asked)return Way.Nowhere;
        // It opens empty and the page writes its address later, as many sign-ins do.
        if(string.IsNullOrEmpty(address)||address.StartsWith("about:blank",StringComparison.OrdinalIgnoreCase))return Way.InScout;
        if(!Queries.IsWeb(address))return Way.Nowhere;
        // Only Scout has the session of the service; the browser of the user would ask for it again.
        return WebSession.Owns(WebSession.All(page),new Uri(address).Host)?Way.InScout:Way.Outside;
    }
}
