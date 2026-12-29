using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Scout.Core;
namespace Scout;

/// <summary>The width each site asks for, learned from its pages. The large panel and the small windows share it, so a page is
/// the same size in both, and whole from the first moment. No WPF, so it can be checked anywhere.</summary>
/// <param name="file">Where it is kept, or null for only while Scout is open.</param>
internal sealed class PageNeeds(string? file=null,Func<DateTime>? clock=null)
{
    /// <summary>A page changes, and it is only ever seen to ask for more: after a while it is learned again.</summary>
    internal static readonly TimeSpan Lasts=TimeSpan.FromDays(30);
    internal sealed record Need(double Width,DateTime Learned);

    internal static PageNeeds Shared{get;set;}=new();

    /// <summary>What they ask for before anybody says otherwise; whatever else is learned from them. WhatsApp never says it: it is
    /// whole from 580, but its list of chats takes almost half and a photo in a chat is cut. From 880 the photo fits beside it.</summary>
    static readonly Dictionary<string,double> Known=new(StringComparer.OrdinalIgnoreCase){["web.whatsapp.com"]=880,["open.spotify.com"]=800};

    readonly Func<DateTime> now=clock??(()=>DateTime.UtcNow);
    Dictionary<string,Need>? learned;
    Dictionary<string,Need> Learned=>learned??=Read();

    /// <summary>Null when it is not known to ask for any.</summary>
    internal double? Of(string host)
    {
        double? known=Known.TryGetValue(host,out double first)?first:null;
        return Learned.TryGetValue(host,out var need)&&now()-need.Learned<Lasts?Math.Max(need.Width,known??0):known;
    }

    internal void Learn(string host,double width)
    {
        Learned[host]=new(width,now());
        if(file is null||!IsOurs(host))return;
        var kept=Learned.Where(one=>IsOurs(one.Key)).ToDictionary(one=>one.Key,one=>one.Value);
        try{Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,JsonSerializer.Serialize(kept));}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
    }

    /// <summary>Only the shortcuts of Scout are written down: the rest would say which sites the user goes to.</summary>
    static bool IsOurs(string host)=>WebWidgetCatalog.Presets.Any(page=>string.Equals(new Uri(page.Url).Host,host,StringComparison.OrdinalIgnoreCase));

    Dictionary<string,Need> Read()
    {
        var good=new Dictionary<string,Need>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if(file is null||!File.Exists(file))return good;
            foreach(var (host,need) in JsonSerializer.Deserialize<Dictionary<string,Need>>(File.ReadAllText(file))??[])
                if(need is {Width:>0 and <=PageFit.Widest}&&IsOurs(host))good[host]=need;
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException){}
        return good;
    }
}
