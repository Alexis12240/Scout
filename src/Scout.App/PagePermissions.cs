using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Scout.Core;
namespace Scout;

internal enum PageAsk{Copied,Notices}

/// <param name="Site">With its protocol, as in https://example.com.</param>
/// <param name="Allowed">None once the user wants to be asked again.</param>
/// <param name="Waiting">Changed in Settings, and the browser does not know yet: it only listens while a page is open.</param>
internal sealed record PageAnswer(string Site,PageAsk What,bool? Allowed,bool Waiting);

/// <summary>What the user answered to each page, to be seen and changed without opening it. The browser has the last word on
/// what it lets through. No WPF, so it can be checked anywhere.</summary>
internal sealed class PagePermissions(string file)
{
    readonly List<PageAnswer> known=[];
    bool read;

    internal event Action? Changed;

    /// <summary>The site alone, or nothing if it is not a secure address.</summary>
    internal static string? SiteOf(string? address)=>
        Uri.TryCreate(address,UriKind.Absolute,out var site)&&site.Scheme==Uri.UriSchemeHttps&&site.Host.Length>0?site.GetLeftPart(UriPartial.Authority).ToLowerInvariant():null;

    internal bool? Of(string site,PageAsk what){Read();return known.Find(one=>one.Site==site&&one.What==what)?.Allowed;}
    internal IReadOnlyList<PageAnswer> Waiting{get{Read();return [..known.Where(one=>one.Waiting)];}}

    /// <summary>Whatever has an answer. The notices of a web shortcut that is on are left out: its own switch decides them.</summary>
    internal IReadOnlyList<PageAnswer> Shown(IEnumerable<string> enabledPages)
    {
        Read();
        var own=WebWidgetCatalog.ResolveEnabled([..enabledPages]).Select(page=>SiteOf(page.Url)).ToHashSet();
        return [..known.Where(one=>one.Allowed is not null&&!(one.What==PageAsk.Notices&&own.Contains(one.Site))).OrderBy(one=>one.Site,StringComparer.Ordinal).ThenBy(one=>one.What)];
    }

    /// <summary>Answered on the page itself, and the browser keeps it too.</summary>
    internal void Answered(string site,PageAsk what,bool allowed)=>Put(new(site,what,allowed,false));
    /// <summary>Changed in Settings; with nothing, the page has to ask again.</summary>
    internal void Change(string site,PageAsk what,bool? allowed){if(Of(site,what)!=allowed)Put(new(site,what,allowed,true));}

    /// <summary>The browser has it now, unless the user changed it again in the meantime.</summary>
    internal void Applied(PageAnswer answer)
    {
        Read();
        int at=known.IndexOf(answer);
        if(at<0)return;
        if(answer.Allowed is null)known.RemoveAt(at);else known[at]=answer with{Waiting=false};
        Write();
    }

    /// <summary>What the browser already had, from before this list or from a switch of Scout.</summary>
    internal void Learn(string site,PageAsk what,bool allowed)
    {
        Read();
        var mine=known.Find(one=>one.Site==site&&one.What==what);
        if(mine is not null?mine.Waiting||mine.Allowed==allowed:what==PageAsk.Notices&&WebWidgetCatalog.Presets.Any(page=>SiteOf(page.Url)==site))return;
        Put(new(site,what,allowed,false));
    }

    void Put(PageAnswer answer)
    {
        Read();
        known.RemoveAll(one=>one.Site==answer.Site&&one.What==answer.What);
        known.Add(answer);
        Write();
        Changed?.Invoke();
    }

    void Read()
    {
        if(read)return;
        read=true;
        List<PageAnswer>? kept=null;
        try{if(File.Exists(file))kept=JsonSerializer.Deserialize<List<PageAnswer>>(File.ReadAllText(file));}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException){}
        foreach(var one in kept??[])
            if(one is not null&&SiteOf(one.Site)==one.Site&&Enum.IsDefined(one.What)&&(one.Allowed is not null||one.Waiting)&&!known.Exists(other=>other.Site==one.Site&&other.What==one.What))known.Add(one);
    }

    void Write()
    {
        try{Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,JsonSerializer.Serialize(known));}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
    }
}
