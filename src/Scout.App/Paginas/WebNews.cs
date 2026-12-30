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
    bool raised;
    DateTime? since,rose;

    internal int Unread{get;private set;}
    internal bool Any=>Unread>seen||raised;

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
        if(more)rose=utcNow();
        Unread=count;
        return more&&Any;
    }

    /// <summary>The page raised a notice. When it also counts in its title, that count is the good one. Some count conversations,
    /// though, and another message in the same one leaves it as it was: it is news all the same.</summary>
    internal bool Notice(string? title)
    {
        if(CountFrom(title)>0)
        {
            if(Title(title))return true;
            // The title has just told of this one.
            if(Any&&utcNow()-rose<Doubt)return false;
        }
        else{since=null;Unread++;}
        raised=true;
        return true;
    }

    /// <summary>Takes a lower count once it has lasted: read on the phone, for instance. True when it changed.</summary>
    internal bool Settle()
    {
        if(since is not {} from||utcNow()-from<Doubt)return false;
        since=null;
        Unread=lower;seen=Math.Min(seen,Unread);
        raised=false;
        return true;
    }

    /// <summary>The page is in front of the user: nothing in it is news.</summary>
    internal void Seen(){seen=Unread;raised=false;}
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
        =>pages.Where(page=>Rings(page)&&opened(page.Id)).Take(MostPages).ToArray();

    /// <summary>A message that comes late is of little use, so these pages stay connected out of sight instead of sleeping.</summary>
    internal static bool Listens(WebWidgetDescriptor page)=>page.IconKey=="message-circle";

    /// <summary>A page asleep forgets that it was playing, and between two songs there is a silence.</summary>
    internal static readonly TimeSpan MusicSleeps=TimeSpan.FromMinutes(3),MusicLeaves=TimeSpan.FromMinutes(15);

    /// <summary>What to do with a page out of sight that has nothing to announce, and when to look again.</summary>
    /// <param name="quiet">Since it was last seen or heard.</param>
    internal static (bool Sleeps,bool Leaves,TimeSpan Next) Quiet(TimeSpan quiet,bool played,int unloadAfterSeconds)
    {
        var sleeps=played?MusicSleeps:TimeSpan.Zero;
        var leaves=played?MusicLeaves:TimeSpan.FromSeconds(Math.Max(WebWidgetCatalog.MinUnloadAfterIdleSeconds,unloadAfterSeconds));
        if(quiet>=leaves)return (true,true,TimeSpan.Zero);
        var next=(quiet<sleeps?sleeps:leaves)-quiet;
        return (quiet>=sleeps,false,next<TimeSpan.FromSeconds(1)?TimeSpan.FromSeconds(1):next);
    }

    /// <summary>Scout only hears the notices a page raises by itself, not the ones it hands to the part of it that works in the
    /// background. Asked for one of those, the page raises it by itself.</summary>
    internal static string NoticeScriptFor(WebWidgetDescriptor page)=>"if(location.host==="+System.Text.Json.JsonSerializer.Serialize(new Uri(page.Url).Host)+")"+NoticeScript;

    /// <summary>Music has nothing to say.</summary>
    internal static bool Rings(WebWidgetDescriptor page)=>page.IconKey!="music";

    const string NoticeScript=
        "(()=>{const kind=globalThis.ServiceWorkerRegistration&&ServiceWorkerRegistration.prototype;"+
        "if(!kind||!kind.showNotification||typeof Notification!=='function')return;"+
        "const own=kind.showNotification;"+
        "kind.showNotification=function(title,options){"+
        "if(Notification.permission!=='granted')return own.apply(this,arguments);"+
        "try{const {actions,...rest}=options||{};new Notification(title,rest);return Promise.resolve();}"+
        "catch(error){return own.apply(this,arguments);}};})()";

    internal static string Words(WebWidgetDescriptor page,int count,bool english)=>page.IconKey=="message-circle"
        ?english?$"{count} unread {(count==1?"message":"messages")}":$"{count} {(count==1?"mensaje":"mensajes")} sin leer"
        :english?$"{count} new {(count==1?"notice":"notices")}":$"{count} {(count==1?"aviso nuevo":"avisos nuevos")}";
}
