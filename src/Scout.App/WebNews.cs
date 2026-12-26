using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Scout.Core;
namespace Scout;

/// <summary>Whether a web page has something new. Scout does not read the page: it goes by the count the page puts in its
/// title and by the notices the page itself raises.</summary>
internal sealed partial class WebNews(Func<DateTime> utcNow)
{
    /// <summary>Some pages take the count off the title for a moment, to blink; only a lower count that stays is believed.</summary>
    internal static readonly TimeSpan Doubt=TimeSpan.FromSeconds(5);

    int seen,lower;
    DateTime? since;

    internal int Unread{get;private set;}
    internal bool Any=>Unread>seen;

    [GeneratedRegex(@"^\s*\((\d{1,3})\+?\)")]
    private static partial Regex Counter();
    internal static int CountFrom(string? title)=>Counter().Match(title??"") is {Success:true} match?int.Parse(match.Groups[1].ValueSpan,NumberStyles.None,CultureInfo.InvariantCulture):0;

    /// <summary>True when there is more than before, and so something to announce.</summary>
    internal bool Title(string? title)
    {
        int count=CountFrom(title);
        if(count<Unread)
        {
            if(since is null||lower!=count){since=utcNow();lower=count;}
            Settle();
            return false;
        }
        since=null;
        bool more=count>Unread;
        Unread=count;
        return more&&Any;
    }

    /// <summary>The page raised a notice. When it also counts in its title, that count is the good one.</summary>
    internal bool Notice(string? title)
    {
        int count=CountFrom(title);
        if(count>0)return Title(title);
        since=null;
        Unread++;
        return true;
    }

    /// <summary>Takes a lower count once it has lasted: read on the phone, for instance. True when it changed.</summary>
    internal bool Settle()
    {
        if(since is not {} from||utcNow()-from<Doubt)return false;
        since=null;
        Unread=lower;seen=Math.Min(seen,Unread);
        return true;
    }

    /// <summary>The page is in front of the user: nothing in it is news.</summary>
    internal void Seen()=>seen=Unread;
}

/// <summary>When a page that sleeps is woken to look for news, and which pages get to.</summary>
internal static class WebNap
{
    internal const int MostPages=2;
    internal static readonly TimeSpan Awake=TimeSpan.FromSeconds(12),FirstLook=TimeSpan.FromSeconds(30);

    /// <summary>Every two minutes; every five once an hour has gone by without using it.</summary>
    internal static TimeSpan Every(TimeSpan unused)=>unused<TimeSpan.FromHours(1)?TimeSpan.FromMinutes(2):TimeSpan.FromMinutes(5);

    /// <summary>The first two the user has on and has opened at least once. Music has nothing to count.</summary>
    internal static IReadOnlyList<WebWidgetDescriptor> Watched(IEnumerable<WebWidgetDescriptor> pages,Func<string,bool> opened)
        =>pages.Where(page=>page.IconKey!="music"&&opened(page.Id)).Take(MostPages).ToArray();

    internal static string Words(WebWidgetDescriptor page,int count,bool english)=>page.IconKey=="message-circle"
        ?english?$"{count} unread {(count==1?"message":"messages")}":$"{count} {(count==1?"mensaje":"mensajes")} sin leer"
        :english?$"{count} new {(count==1?"notice":"notices")}":$"{count} {(count==1?"aviso nuevo":"avisos nuevos")}";
}
