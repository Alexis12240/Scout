using System;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
namespace Scout;

/// <summary>What a page plays, asked of the page itself and not of Windows: whether it sounds, and to stop it or go on.
/// What it does is always «this way», never «the other way», so asking twice does no harm.</summary>
internal sealed class PagePlayers : IAsyncDisposable
{
    static readonly TimeSpan Answer=TimeSpan.FromSeconds(2);
    static int rounds;
    readonly CoreWebView2 core;
    readonly string group="scout-page-players-"+ ++rounds;
    string players="";

    // What is silent on purpose, like the moving covers, is left alone. The prototypes also come in the list, and they cannot be asked.
    const string Mine="const mine=[...this].filter(m=>{try{return !m.muted&&m.volume>0&&(m.duration>0||!!m.currentSrc);}catch{return false;}});";
    const string Count="function(){"+Mine+"return mine.length;}";
    const string Now="function(){"+Mine+"return mine.some(m=>!m.paused&&!m.ended);}";
    const string Stop="function(){"+Mine+"mine.forEach(m=>m.pause());return true;}";
    // With several, the one that was already on its way.
    const string Go="function(){"+Mine+"if(mine.some(m=>!m.paused&&!m.ended))return true;const next=mine.find(m=>m.currentTime>0&&!m.ended)??mine[0];next.play().catch(()=>{});return true;}";

    /// <summary>For those outside the document the browser goes through all the memory of the page, which stands still meanwhile: seconds
    /// in a large one. So it is done once, and what was found is remembered without keeping it alive.</summary>
    static readonly TimeSpan Search=TimeSpan.FromSeconds(15);
    sealed class Outside{internal string? Known;internal Task<string>? Looking;}
    static readonly ConditionalWeakTable<CoreWebView2,Outside> outside=[];
    const string Weak="function(){return [...this].map(m=>new WeakRef(m));}";
    const string Alive="function(){return this.map(m=>m.deref()).filter(m=>m);}";

    PagePlayers(CoreWebView2 core)=>this.core=core;

    /// <summary>Whether they have been looked for already; some may have come since.</summary>
    internal static bool Knows(CoreWebView2 core)=>outside.TryGetValue(core,out var kept)&&kept.Known is not null;

    /// <summary>The last time they were looked for.</summary>
    internal static Task? Searched(CoreWebView2 core)=>outside.TryGetValue(core,out var kept)?kept.Looking:null;

    /// <summary>The players outside the document, as a list of the page in <paramref name="group"/>. With <paramref name="again"/>,
    /// what was known is not enough. It waits what is asked; the search goes on, and serves the next time.</summary>
    internal static async Task<string> Apart(CoreWebView2 core,string group,bool again,TimeSpan patience)
    {
        var kept=outside.GetOrCreateValue(core);
        if(again||kept.Known is null)
        {
            if(kept.Looking is not {IsCompleted:false})
            {
                kept.Looking=Look();
                // Whoever asked may have stopped waiting for it.
                _=kept.Looking.ContinueWith(static ended=>_=ended.Exception,TaskContinuationOptions.OnlyOnFaulted);
            }
            await kept.Looking.WaitAsync(patience);
        }
        try{return await List(kept.Known!);}
        // The page went somewhere else, and what was known went with it.
        catch(Exception error) when(!again&&error is System.Runtime.InteropServices.COMException or ArgumentException or System.Collections.Generic.KeyNotFoundException){kept.Known=null;return await Apart(core,group,true,patience);}

        async Task<string> List(string known)=>Id(await Ask(core,"Runtime.callFunctionOn",new{objectId=known,functionDeclaration=Alive,objectGroup=group},Answer),"result");
        async Task<string> Look()
        {
            string all="scout-page-search-"+ ++rounds;
            try
            {
                string kind=Id(await Ask(core,"Runtime.evaluate",new{expression="HTMLMediaElement.prototype",objectGroup=all},Answer),"result");
                string found=Id(await Ask(core,"Runtime.queryObjects",new{prototypeObjectId=kind,objectGroup=all},Search),"objects");
                return kept.Known=Id(await Ask(core,"Runtime.callFunctionOn",new{objectId=found,functionDeclaration=Weak,objectGroup="scout-page-known"},Answer),"result");
            }
            finally{Release(core,all);}
        }
    }

    /// <summary>Null when the page has nothing to play. The document is looked at first; only when it has nothing, or what it has is
    /// stopped while the page is heard, the browser is asked for the players that some pages keep outside it, which costs more.</summary>
    /// <param name="atAnyCost">False when the browser knows of nothing on its way: then the page is not stopped to look for it.</param>
    internal static async Task<PagePlayers?> Find(CoreWebView2 core,TimeSpan? patience=null,bool atAnyCost=true)
    {
        var sound=PageSound.Of(core);
        var found=new PagePlayers(core);
        bool any=false;
        try
        {
            found.players=Id(await found.Ask("Runtime.evaluate",new{expression="[...document.querySelectorAll('audio,video')]",objectGroup=found.group}),"result");
            any=(await found.Call(Count)).GetInt32()>0;
            bool near=any;
            if((atAnyCost||Knows(core))&&(!near||(sound.Sounds||sound.Moves)&&!await found.Playing()))
            {
                string document=found.players;
                try
                {
                    bool known=Knows(core);
                    found.players=await Apart(core,found.group,again:false,patience??Answer);
                    any=(await found.Call(Count)).GetInt32()>0;
                    // Something sounds and it is none of those: it came later. The moving covers are on their way too, and with a
                    // player in sight they are not worth stopping the page for.
                    if(known&&sound.Moves&&(!near||sound.Sounds)&&!(any&&await found.Playing()))
                    {
                        found.players=await Apart(core,found.group,again:true,patience??Answer);
                        any=(await found.Call(Count)).GetInt32()>0;
                    }
                }
                catch(TimeoutException) when(near){any=false;}
                if(near&&!any){found.players=document;any=true;}
            }
            return any?found:null;
        }
        finally{if(!any)await found.DisposeAsync();}
    }

    /// <summary>Whether something is on its way in the page, also when it is silent for a while. False when it does not answer.</summary>
    internal static async Task<bool> Goes(CoreWebView2 core)
    {
        try
        {
            await using var found=await Find(core,Search,atAnyCost:PageSound.Of(core).Moves);
            return found is not null&&await found.Playing();
        }
        catch(Exception error) when(error is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException or TimeoutException or JsonException or System.Collections.Generic.KeyNotFoundException){return false;}
    }

    internal async Task<bool> Playing()=>(await Call(Now)).GetBoolean();
    internal async Task Set(bool playing)=>await Call(playing?Go:Stop);

    async Task<JsonElement> Call(string function)
    {
        using var said=JsonDocument.Parse(await Ask("Runtime.callFunctionOn",new{objectId=players,functionDeclaration=function,returnByValue=true,userGesture=true}));
        return said.RootElement.GetProperty("result").GetProperty("value").Clone();
    }
    Task<string> Ask(string method,object what)=>Ask(core,method,what,Answer);
    static async Task<string> Ask(CoreWebView2 core,string method,object what,TimeSpan patience)=>await core.CallDevToolsProtocolMethodAsync(method,JsonSerializer.Serialize(what)).WaitAsync(patience);
    static string Id(string answer,string name)
    {
        using var read=JsonDocument.Parse(answer);
        return read.RootElement.GetProperty(name).GetProperty("objectId").GetString()??"";
    }

    /// <summary>Nobody waits for it, so the page may take its time.</summary>
    static void Release(CoreWebView2 core,string group)
    {
        try{Ask(core,"Runtime.releaseObjectGroup",new{objectGroup=group},Search).Observe("page-players-release");}
        catch(Exception error) when(error is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException){}
    }

    public ValueTask DisposeAsync(){Release(core,group);return ValueTask.CompletedTask;}
}
