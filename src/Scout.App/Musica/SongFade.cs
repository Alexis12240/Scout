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
    static int rounds;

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
          return heard;
        }
        """;
    // True as soon as one of them plays again.
    const string Watch=
        """
        function(length){
          return new Promise(done=>{
            const end=again=>{clearTimeout(late);this.forEach(m=>m.removeEventListener('playing',played));done(again);};
            const played=()=>end(true),late=setTimeout(()=>end(false),length);
            this.forEach(m=>m.addEventListener('playing',played));
            if(this.some(m=>!m.paused))end(true);
          });
        }
        """;

    /// <summary>Several pages keep their players outside the document, so the browser is asked for all of them. Ends when the page is
    /// silent. It says whether something was stopped, and later whether it was played again before <paramref name="watch"/> went by.</summary>
    internal static async Task<(bool Found,Task<bool> Again)> Out(CoreWebView2 core,TimeSpan watch)
    {
        string group="scout-song-fade-"+ ++rounds;
        bool watching=false;
        try
        {
            // What is in the document is stopped first: asking for the rest makes the browser go through all its memory.
            string near=Id(await Ask("Runtime.evaluate",new{expression="[...document.querySelectorAll('audio,video')]",objectGroup=group}),"result");
            var (stopped,found)=await Stop(near);
            // What is known of outside it costs nothing; only when it is none of those is it looked for again.
            bool known=PagePlayers.Knows(core);
            if(!found)(stopped,found)=await Stop(await PagePlayers.Apart(core,group,again:false,Answer));
            if(!found&&known&&PageSound.Of(core).Moves)(stopped,found)=await Stop(await PagePlayers.Apart(core,group,again:true,Answer));
            var again=Again(stopped);
            watching=true;
            return (found,again);
        }
        finally{if(!watching)Release();}

        async Task<(string Stopped,bool Found)> Stop(string all)
        {
            string stopped=Id(await Ask("Runtime.callFunctionOn",new{objectId=all,functionDeclaration=Script,arguments=new[]{new{value=Length.TotalMilliseconds}},awaitPromise=true,objectGroup=group}),"result");
            using var said=JsonDocument.Parse(await Ask("Runtime.callFunctionOn",new{objectId=stopped,functionDeclaration="function(){return this.length;}",returnByValue=true}));
            return (stopped,said.RootElement.GetProperty("result").GetProperty("value").GetInt32()>0);
        }

        async Task<bool> Again(string stopped)
        {
            try
            {
                using var said=JsonDocument.Parse(await Ask("Runtime.callFunctionOn",new{objectId=stopped,functionDeclaration=Watch,arguments=new[]{new{value=watch.TotalMilliseconds}},awaitPromise=true,returnByValue=true},watch));
                return said.RootElement.GetProperty("result").TryGetProperty("value",out var played)&&played.ValueKind==JsonValueKind.True;
            }
            finally{Release();}
        }
        void Release()=>Ask("Runtime.releaseObjectGroup",new{objectGroup=group}).Observe("song-fade-release");
        async Task<string> Ask(string method,object what,TimeSpan more=default)=>await core.CallDevToolsProtocolMethodAsync(method,JsonSerializer.Serialize(what)).WaitAsync(Answer+more);
        static string Id(string answer,string name)
        {
            using var read=JsonDocument.Parse(answer);
            return read.RootElement.GetProperty(name).GetProperty("objectId").GetString()??"";
        }
    }
}
