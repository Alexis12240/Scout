using System;
using System.Collections.Generic;
using System.Text.Json;
namespace Scout;

/// <summary>How much a page has to shrink to be whole in a narrow place. Some are made for a wide window and are cut below a
/// width of their own. No WPF, so it can be checked anywhere.</summary>
internal sealed class PageFit
{
    /// <summary>Smaller than this it could not be read; from there on it is scrolled sideways.</summary>
    internal const double Least=0.6;
    /// <summary>What a page may stick out without anything of it being cut.</summary>
    internal const double Slack=14;
    const double Widest=2400;

    /// <summary>The width the page asks for, whatever it is given: its own, or that of the part that is scrolled sideways when it
    /// takes the whole window. A row of covers also scrolls, but it is not as tall as the window.</summary>
    internal const string Script=
        "(()=>{const w=innerWidth,h=innerHeight,d=document;let n=Math.max(d.documentElement?d.documentElement.scrollWidth:0,d.body?d.body.scrollWidth:0);"+
        "const look=(e,deep)=>{for(const c of e.children){if(c.clientWidth<w*0.9||c.clientHeight<h*0.9)continue;"+
        "if(c.scrollWidth>c.clientWidth&&/auto|scroll/.test(getComputedStyle(c).overflowX))n=Math.max(n,c.scrollWidth);if(deep<12)look(c,deep+1);}};"+
        "if(d.body)look(d.body,0);return [n,w];})()";

    /// <summary>Measured with nobody signed in; whatever else a page asks for is learned from it.</summary>
    readonly Dictionary<string,double> needs=new(StringComparer.OrdinalIgnoreCase){["web.whatsapp.com"]=580,["open.spotify.com"]=800};
    string host="";
    double own=1;

    /// <summary>Another site starts over: what the user chose for one says nothing about the next.</summary>
    internal void Visit(string? address)
    {
        string now=Uri.TryCreate(address,UriKind.Absolute,out var at)?at.Host:"";
        if(string.Equals(now,host,StringComparison.OrdinalIgnoreCase))return;
        host=now;own=1;
    }

    double Fitted(double width)=>width>0&&needs.TryGetValue(host,out double need)?Math.Clamp(width/need,Least,1):1;

    /// <param name="width">Of the place, as the page counts it with no zoom.</param>
    internal double Zoom(double width)=>Math.Clamp(Fitted(width)*own,0.25,4);

    /// <summary>Takes what the script answered. True when the page asks for more than was known.</summary>
    internal bool Learn(string? answer)
    {
        try
        {
            if(string.IsNullOrEmpty(answer)||JsonSerializer.Deserialize<double[]>(answer) is not [var content,var viewport])return false;
            if(host.Length==0||viewport<=0||content<=viewport+Slack||content>Widest)return false;
            if(needs.TryGetValue(host,out double known)&&content<=known+Slack)return false;
            needs[host]=content;
            return true;
        }
        catch(JsonException){return false;}
    }

    /// <summary>The user made it larger or smaller; it stays so while the place changes size.</summary>
    internal void Choose(double zoom,double width)=>own=zoom/Fitted(width);
    internal void Restore()=>own=1;
}
