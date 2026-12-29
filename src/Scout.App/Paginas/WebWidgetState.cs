using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Scout.Core;
namespace Scout;

/// <summary>The size each web page was left at. It lives with the sessions of the pages, and goes with them.</summary>
internal sealed class WebWidgetState(string file)
{
    internal const double DefaultWidth=400,DefaultHeight=520,LeastWidth=320,LeastHeight=360,Most=4000;
    internal sealed record Size(double Width,double Height);

    Dictionary<string,Size>? sizes;

    /// <summary>What the glass takes from the page at both sides.</summary>
    internal const double Sides=30;
    /// <summary>And above and below, with its buttons.</summary>
    internal const double Above=72;
    /// <summary>Narrower, the page would be cut.</summary>
    internal static double LeastWidthOf(string page)=>Math.Max(LeastWidth,PageFit.Narrowest(WebWidgetCatalog.FindById(page)?.Url??"")+Sides);

    /// <summary>These two ask for a wide window, and at 400 they had to shrink until they could hardly be read.</summary>
    static Size First(string page)=>page.ToLowerInvariant() switch
    {
        // Its list of chats and the chat, side by side.
        "whatsapp-web"=>new(780,620),
        "spotify-web"=>new(640,620),
        _=>new(DefaultWidth,DefaultHeight)
    };

    // The first size is written down on opening a page, without anybody having chosen it, and it has been others before.
    static bool Untouched(string page,Size size)=>size==new Size(DefaultWidth,DefaultHeight)||page.ToLowerInvariant() switch
    {
        "whatsapp-web"=>size==new Size(520,560)||size==new Size(640,620),
        "spotify-web"=>size==new Size(560,560),
        _=>false
    };
    internal Size SizeOf(string page)=>Sizes.TryGetValue(page,out var size)&&!Untouched(page,size)?Fit(page,size):First(page);

    internal void Keep(string page,double width,double height)
    {
        var size=Fit(page,new(Math.Round(width),Math.Round(height)));
        if(!Opened(page)||SizeOf(page)!=size)Write(page,size);
    }

    void Write(string page,Size size)
    {
        Sizes[page]=size;
        try{Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,JsonSerializer.Serialize(sizes));}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
    }

    /// <summary>Whether the user has ever opened it here: until then there is no session that could have news.</summary>
    internal bool Opened(string page)=>Sizes.ContainsKey(page);
    internal void MarkOpened(string page){if(!Opened(page))Write(page,First(page));}

    internal void Forget(string page)
    {
        if(!Sizes.Remove(page))return;
        try{File.WriteAllText(file,JsonSerializer.Serialize(sizes));}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
    }

    Dictionary<string,Size> Sizes=>sizes??=Read();

    Dictionary<string,Size> Read()
    {
        Dictionary<string,Size>? read=null;
        try{if(File.Exists(file))read=JsonSerializer.Deserialize<Dictionary<string,Size>>(File.ReadAllText(file));}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException){}
        var good=new Dictionary<string,Size>(StringComparer.OrdinalIgnoreCase);
        foreach(var (page,size) in read??[])if(size is not null)good[page]=size;
        return good;
    }

    static Size Fit(string page,Size size)=>new(Clamp(size.Width,LeastWidthOf(page),First(page).Width),Clamp(size.Height,LeastHeight,First(page).Height));
    static double Clamp(double value,double least,double fallback)=>double.IsFinite(value)?Math.Clamp(value,least,Most):fallback;
}
