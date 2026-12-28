using System;
using System.Text.Json;
namespace Scout;

/// <summary>How much a page has to shrink to be whole in a narrow place. Some are made for a wide window and are cut below a
/// width of their own. No WPF, so it can be checked anywhere.</summary>
/// <param name="needs">What is known of each site; the one all the pages share when it is not given.</param>
internal sealed class PageFit(PageNeeds? needs=null)
{
    /// <summary>Smaller than this it could not be read; from there on it is scrolled sideways.</summary>
    internal const double Least=0.6;
    /// <summary>What a page may stick out without anything of it being cut.</summary>
    internal const double Slack=14;
    internal const double Widest=2400;

    /// <summary>The width the page asks for, whatever it is given: how far it goes sideways, or the least width it has written down
    /// for a part that fills it. A row of covers also goes far, but it is made to be scrolled and says no width of its own.</summary>
    internal const string Script=
        "(()=>{const w=innerWidth,d=document;let n=Math.max(d.documentElement?d.documentElement.scrollWidth:0,d.body?d.body.scrollWidth:0),left=600;"+
        "const next=d.body?[d.body]:[];while(next.length&&left-->0){const e=next.shift();for(const c of e.children){const r=c.getBoundingClientRect();"+
        "if(r.width&&r.width<w*0.9)continue;const least=parseFloat(getComputedStyle(c).minWidth);"+
        "if(least>w&&r.left<w*0.1&&e.scrollWidth<=r.width+40)n=Math.max(n,Math.round(r.width));next.push(c);}}return [n,w];})()";

    /// <summary>The narrowest place where the page is still whole; zero when it is not known to ask for any.</summary>
    internal static double Narrowest(string address)
        =>Uri.TryCreate(address,UriKind.Absolute,out var at)&&PageNeeds.Shared.Of(at.Host) is {} need?Math.Ceiling(need*Least):0;

    readonly PageNeeds needs=needs??PageNeeds.Shared;
    string host="";
    double own=1;

    /// <summary>Another site starts over: what the user chose for one says nothing about the next.</summary>
    /// <returns>Whether it is another one.</returns>
    internal bool Visit(string? address)
    {
        string now=Uri.TryCreate(address,UriKind.Absolute,out var at)?at.Host:"";
        if(string.Equals(now,host,StringComparison.OrdinalIgnoreCase))return false;
        host=now;own=1;
        return true;
    }

    double Fitted(double width)=>width>0&&needs.Of(host) is {} need?Math.Clamp(width/need,Least,1):1;

    /// <param name="width">Of the place, as the page counts it with no zoom.</param>
    internal double Zoom(double width)=>Math.Clamp(Fitted(width)*own,0.25,4);

    /// <summary>Takes what the script answered. True when the page asks for more than was known.</summary>
    internal bool Learn(string? answer)
    {
        try
        {
            if(string.IsNullOrEmpty(answer)||JsonSerializer.Deserialize<double[]>(answer) is not [var content,var viewport])return false;
            if(host.Length==0||viewport<=0||content<=viewport+Slack||content>Widest)return false;
            if(needs.Of(host) is {} known&&content<=known+Slack)return false;
            needs.Learn(host,content);
            return true;
        }
        catch(JsonException){return false;}
    }

    /// <summary>The user made it larger or smaller; it stays so while the place changes size.</summary>
    internal void Choose(double zoom,double width)=>own=zoom/Fitted(width);
    internal void Restore()=>own=1;
}
