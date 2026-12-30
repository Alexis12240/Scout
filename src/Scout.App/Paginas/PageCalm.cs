using System;
using System.Text.Json;
namespace Scout;

/// <summary>Tells when a page that has arrived can be used. Many arrive empty and draw themselves afterwards, so it waits for
/// something to press or write in, for the middle of the page to have something, and for it to stop growing. It only counts pieces: it does not read what they say.</summary>
internal sealed class PageCalm
{
    internal static readonly TimeSpan Every=TimeSpan.FromMilliseconds(200),
        /// <summary>From when the page arrives. Shown half done it is still better than waiting more.</summary>
        Longest=TimeSpan.FromSeconds(10),
        /// <summary>Without the page arriving, before it is said that it does not open.</summary>
        Arrival=TimeSpan.FromSeconds(25);

    /// <summary>With this much to use, something that still turns is a part of the page, like the time of a song.</summary>
    const int Plenty=8;
    /// <summary>Of the 36 places looked at in the middle of the page, those that have something when it is no longer only a
    /// frame around a wheel that turns, and when it is plainly drawn, whatever goes on arriving behind.</summary>
    const int Begun=4,Drawn=10;
    /// <summary>Looks without a change: for a page plainly drawn, for one with something in the middle, and for one that has almost nothing.</summary>
    const int Whole=2,Quiet=3,Bare=16;

    /// <summary>Once drawn, a page that takes longer to answer is preparing what is not seen, and it is not waited for.</summary>
    internal static readonly TimeSpan Answer=TimeSpan.FromMilliseconds(500);

    /// <summary>The last look found it plainly drawn, with plenty to use.</summary>
    internal bool Drew{get;private set;}

    int all=-1,loads,middle,still;

    /// <summary>Things to use on screen, whether something says it is loading, all the pieces, what has been asked for, and how
    /// much there is in the middle. Pages made of parts closed to the rest are looked at inside too.
    /// Nothing but -1 when what is there is the notice of the browser that it could not get to the page.</summary>
    internal const string Script=
        "(()=>{if(location.protocol==='chrome-error:')return [-1,0,0,0,0];const b=document.body;if(!b)return [0,0,0,0,0];"+
        "const W=innerWidth,H=innerHeight,seen=e=>{const r=e.getBoundingClientRect();return r.width>1&&r.height>1&&r.bottom>0&&r.right>0&&r.top<H&&r.left<W&&getComputedStyle(e).visibility!=='hidden'};"+
        "const uses='a[href],button,input:not([type=hidden]),textarea,select,[contenteditable=true],[role=button],[role=link],[role=textbox],[role=tab],[role=row]';"+
        "let use=0,busy=0,all=0;const roots=[document];for(let at=0;at<roots.length&&at<400;at++){const root=roots[at];"+
        "if(use<20)for(const e of root.querySelectorAll(uses))if(seen(e)&&++use>=20)break;"+
        "if(!busy&&[...root.querySelectorAll('progress,[role=progressbar],[aria-busy=true]')].some(seen))busy=1;"+
        "for(const e of root.querySelectorAll('*')){all++;if(e.shadowRoot)roots.push(e.shadowRoot)}}"+
        "const deep=(x,y)=>{let e=document.elementFromPoint(x,y);while(e&&e.shadowRoot){const next=e.shadowRoot.elementFromPoint(x,y);if(!next||next===e)break;e=next}return e};"+
        "const shows=e=>{if(!e)return false;const r=e.getBoundingClientRect();if(r.width*r.height>W*H*0.35)return /^(IMG|VIDEO|CANVAS)$/.test(e.tagName);"+
        "return /^(IMG|VIDEO|CANVAS|INPUT|TEXTAREA|SELECT|PICTURE)$/.test(e.tagName)||(e.textContent||'').trim().length>0||getComputedStyle(e).backgroundImage!=='none'||!!e.querySelector('img,video,canvas')};"+
        "let filled=0;for(let x=0;x<6;x++)for(let y=0;y<6;y++)if(shows(deep(W*(0.1+x*0.16),H*(0.2+y*0.12))))filled++;"+
        "return [use,busy,all,performance.getEntriesByType('resource').length,filled];})()";

    /// <summary>The answer of the page, or null when it gave none.</summary>
    internal static int[]? Read(string answer)
    {
        try{return JsonSerializer.Deserialize<int[]>(answer) is {Length:5} read?read:null;}
        catch(JsonException){return null;}
    }

    internal static bool Missing(int[] page)=>page[0]<0;

    /// <summary>True once it can be used and has been still for a moment.</summary>
    internal bool Look(int[] page)
    {
        int use=page[0],now=page[2],asked=page[3],filled=page[4];
        bool quiet=all>=0&&Math.Abs(now-all)<=Math.Max(3,all/50)&&asked-loads<=2;
        // Some never stop asking for things; what counts is what can be seen.
        bool drawn=all>=0&&filled>=Drawn&&use>=Plenty&&Math.Abs(filled-middle)<=2;
        all=now;loads=asked;middle=filled;
        still=(quiet||drawn)&&use>0&&(page[1]==0||use>=Plenty)?still+1:0;
        Drew=filled>=Drawn&&use>=Plenty;
        return still>=(Drew?Whole:filled>=Begun?Quiet:Bare);
    }
}
