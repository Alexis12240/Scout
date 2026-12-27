using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
namespace Scout;

/// <summary>Lowers what a page plays until it is silent and pauses it there. The page keeps its own volume for the next time.</summary>
internal static class SongFade
{
    internal static readonly TimeSpan Length=TimeSpan.FromMilliseconds(450);
    static readonly TimeSpan Answer=TimeSpan.FromSeconds(4);
    const string Group="scout-song-fade";

    // What is silent on purpose, like the moving covers, is left alone. The prototypes also come in the list, and they cannot be asked.
    const string Script=
        """
        async function(length){
          const heard=this.filter(m=>{try{return !m.paused&&!m.ended&&!m.muted&&m.volume>0;}catch{return false;}});
          await Promise.all(heard.map(m=>new Promise(done=>{
            const from=m.volume,start=performance.now();
            const step=()=>{
              const left=1-(performance.now()-start)/length;
              if(left>0&&!m.paused){m.volume=from*left*left;setTimeout(step,16);return;}
              m.pause();m.volume=from;done();
            };
            step();
          })));
          return heard.length;
        }
        """;

    /// <summary>How many players it stopped. Several pages keep theirs outside the document, so the browser is asked for all of them.</summary>
    internal static async Task<int> Out(CoreWebView2 core)
    {
        try
        {
            string players=Id(await Ask("Runtime.evaluate",new{expression="HTMLMediaElement.prototype",objectGroup=Group}),"result");
            string all=Id(await Ask("Runtime.queryObjects",new{prototypeObjectId=players,objectGroup=Group}),"objects");
            using var said=JsonDocument.Parse(await Ask("Runtime.callFunctionOn",new{objectId=all,functionDeclaration=Script,arguments=new[]{new{value=Length.TotalMilliseconds}},awaitPromise=true,returnByValue=true}));
            return said.RootElement.GetProperty("result").TryGetProperty("value",out var count)&&count.TryGetInt32(out int stopped)?stopped:0;
        }
        finally{Ask("Runtime.releaseObjectGroup",new{objectGroup=Group}).Observe("song-fade-release");}

        Task<string> Ask(string method,object what)=>core.CallDevToolsProtocolMethodAsync(method,JsonSerializer.Serialize(what)).WaitAsync(Answer);
        static string Id(string answer,string name)
        {
            using var read=JsonDocument.Parse(answer);
            return read.RootElement.GetProperty(name).GetProperty("objectId").GetString()??"";
        }
    }
}
