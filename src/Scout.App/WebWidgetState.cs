using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
namespace Scout;

/// <summary>The size each web page was left at. It lives with the sessions of the pages, and goes with them.</summary>
internal sealed class WebWidgetState(string file)
{
    internal const double DefaultWidth=400,DefaultHeight=520,LeastWidth=320,LeastHeight=360,Most=4000;
    internal sealed record Size(double Width,double Height);

    Dictionary<string,Size>? sizes;

    internal Size SizeOf(string page)=>Sizes.TryGetValue(page,out var size)?Fit(size):new(DefaultWidth,DefaultHeight);

    internal void Keep(string page,double width,double height)
    {
        var size=Fit(new(Math.Round(width),Math.Round(height)));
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
    internal void MarkOpened(string page){if(!Opened(page))Write(page,new(DefaultWidth,DefaultHeight));}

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

    static Size Fit(Size size)=>new(Clamp(size.Width,LeastWidth,DefaultWidth),Clamp(size.Height,LeastHeight,DefaultHeight));
    static double Clamp(double value,double least,double fallback)=>double.IsFinite(value)?Math.Clamp(value,least,Most):fallback;
}
