using System;
using System.Text.Json;
namespace Scout;

/// <summary>Tells when a page that has arrived can be used. Many arrive empty and draw themselves afterwards, so it waits for
/// something to press or write in, and for the page to stop growing. It only counts pieces: it does not read what they say.</summary>
internal sealed class PageCalm
{
    internal static readonly TimeSpan Every=TimeSpan.FromMilliseconds(250),
        /// <summary>From when the page arrives. Shown half done it is still better than waiting more.</summary>
        Longest=TimeSpan.FromSeconds(10),
        /// <summary>Without the page arriving, before it is said that it does not open.</summary>
        Arrival=TimeSpan.FromSeconds(25);

    /// <summary>With this much to use, something that still turns is a part of the page, like the time of a song.</summary>
    const int Plenty=8,Quiet=3;

    int all=-1,loads,still;

    /// <summary>Things to use on screen, whether something says it is loading, all the pieces, and what has been asked for.
    /// Nothing but -1 when what is there is the notice of the browser that it could not get to the page.</summary>
    internal const string Script=
        "(()=>{if(location.protocol==='chrome-error:')return [-1,0,0,0];const b=document.body;if(!b)return [0,0,0,0];"+
        "const seen=e=>{const r=e.getBoundingClientRect();return r.width>1&&r.height>1&&r.bottom>0&&r.right>0&&r.top<innerHeight&&r.left<innerWidth&&getComputedStyle(e).visibility!=='hidden'};"+
        "let use=0;for(const e of b.querySelectorAll('a[href],button,input:not([type=hidden]),textarea,select,[contenteditable=true],[role=button],[role=link],[role=textbox],[role=tab],[role=row]'))if(seen(e)&&++use>=20)break;"+
        "const busy=[...b.querySelectorAll('progress,[role=progressbar],[aria-busy=true]')].some(seen);"+
        "return [use,busy?1:0,document.getElementsByTagName('*').length,performance.getEntriesByType('resource').length];})()";

    /// <summary>The answer of the page, or null when it gave none.</summary>
    internal static int[]? Read(string answer)
    {
        try{return JsonSerializer.Deserialize<int[]>(answer) is {Length:4} read?read:null;}
        catch(JsonException){return null;}
    }

    internal static bool Missing(int[] page)=>page[0]<0;

    /// <summary>True once it can be used and has been still for a moment.</summary>
    internal bool Look(int[] page)
    {
        int use=page[0],now=page[2],asked=page[3];
        bool same=all>=0&&Math.Abs(now-all)<=Math.Max(3,all/50)&&asked-loads<=2;
        all=now;loads=asked;
        still=same&&use>0&&(page[1]==0||use>=Plenty)?still+1:0;
        return still>=Quiet;
    }
}
