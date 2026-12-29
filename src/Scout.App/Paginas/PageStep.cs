using System;
using System.Text.Json;
namespace Scout;

/// <summary>Goes to another place of a page that is already open the way the user would, through its own link: nothing loads
/// again and the music goes on.</summary>
internal static class PageStep
{
    internal static bool SameSite(string? now,string address)
        =>Uri.TryCreate(now,UriKind.Absolute,out var here)&&Uri.TryCreate(address,UriKind.Absolute,out var there)&&Uri.Compare(here,there,UriComponents.SchemeAndServer,UriFormat.UriEscaped,StringComparison.OrdinalIgnoreCase)==0;

    /// <summary>Answers "here" when it is already there, "going" when the page took the link for itself, and "no" when it has to
    /// be loaded: there is no such link, or following it would load the page again.</summary>
    internal static string Script(string address)=>
        "(()=>{const plain=u=>{const a=new URL(u,location.href);return a.origin+a.pathname.replace(/\\/+$/,'')+a.search};const to=plain("+JsonSerializer.Serialize(address)+");"+
        "if(plain(location.href)===to)return 'here';"+
        "const roots=[document];for(let at=0;at<roots.length&&at<400;at++){const root=roots[at];"+
        "for(const link of root.querySelectorAll('a[href]')){let same=false;try{same=plain(link.href)===to}catch{}if(!same||link.target&&link.target!=='_self')continue;"+
        "let taken=false;const watch=e=>{taken=e.defaultPrevented;e.preventDefault()};addEventListener('click',watch,{once:true});link.click();removeEventListener('click',watch);return taken?'going':'no'}"+
        "for(const e of root.querySelectorAll('*'))if(e.shadowRoot)roots.push(e.shadowRoot)}return 'no'})()";
}
