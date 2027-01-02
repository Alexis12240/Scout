using System;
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
    const string Mine="const mine=[...this].filter(m=>{try{return !m.muted&&m.volume>0&&m.duration>0;}catch{return false;}});";
    const string Count="function(){"+Mine+"return mine.length;}";
    const string Now="function(){"+Mine+"return mine.some(m=>!m.paused&&!m.ended);}";
    const string Stop="function(){"+Mine+"mine.forEach(m=>m.pause());return true;}";
    // With several, the one that was already on its way.
    const string Go="function(){"+Mine+"if(mine.some(m=>!m.paused&&!m.ended))return true;const next=mine.find(m=>m.currentTime>0&&!m.ended)??mine[0];next.play().catch(()=>{});return true;}";

    PagePlayers(CoreWebView2 core)=>this.core=core;

    /// <summary>Null when the page has nothing to play. The document is looked at first; only when it has nothing, or what it has is
    /// stopped while the page is heard, the browser is asked for the players that some pages keep outside it, which costs more.</summary>
    internal static async Task<PagePlayers?> Find(CoreWebView2 core)
    {
        var sound=PageSound.Of(core);
        var found=new PagePlayers(core);
        bool any=false;
        try
        {
            found.players=Id(await found.Ask("Runtime.evaluate",new{expression="[...document.querySelectorAll('audio,video')]",objectGroup=found.group}),"result");
            any=(await found.Call(Count)).GetInt32()>0;
            if(!any||(sound.Sounds||sound.Moves)&&!await found.Playing())
            {
                string kind=Id(await found.Ask("Runtime.evaluate",new{expression="HTMLMediaElement.prototype",objectGroup=found.group}),"result");
                found.players=Id(await found.Ask("Runtime.queryObjects",new{prototypeObjectId=kind,objectGroup=found.group}),"objects");
                any=(await found.Call(Count)).GetInt32()>0;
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
            await using var found=await Find(core);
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
    async Task<string> Ask(string method,object what)=>await core.CallDevToolsProtocolMethodAsync(method,JsonSerializer.Serialize(what)).WaitAsync(Answer);
    static string Id(string answer,string name)
    {
        using var read=JsonDocument.Parse(answer);
        return read.RootElement.GetProperty(name).GetProperty("objectId").GetString()??"";
    }

    public ValueTask DisposeAsync()
    {
        try{Ask("Runtime.releaseObjectGroup",new{objectGroup=group}).Observe("page-players-release");}
        catch(Exception error) when(error is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException){}
        return ValueTask.CompletedTask;
    }
}
