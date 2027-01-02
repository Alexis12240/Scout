using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
namespace Scout;

/// <summary>Whether a page is heard. The browser says so by listening to what comes out, but it does not hear everything: some protected
/// songs go straight to Windows. So its players are followed too, from the browser and without touching the page.</summary>
internal sealed class PageSound
{
    /// <summary>A shorter sound is a notice, not something to listen to.</summary>
    internal static readonly TimeSpan Notice=TimeSpan.FromSeconds(5);
    static readonly TimeSpan Settles=TimeSpan.FromMilliseconds(1200);
    static readonly ConditionalWeakTable<CoreWebView2,PageSound> known=[];

    readonly CoreWebView2 core;
    readonly PagePlayerLog players=new();
    bool quiet;
    int looks;

    /// <summary>Something begins to be heard.</summary>
    internal event Action? Heard;
    /// <summary>Something else starts in a page that was already heard, or that the browser still takes for one: another song, or the
    /// same one again.</summary>
    internal event Action? Again;
    /// <summary>When what is heard was started.</summary>
    internal DateTime Since{get;private set;}
    /// <summary>Nothing is heard any more.</summary>
    internal event Action? Silent;

    PageSound(CoreWebView2 core)
    {
        this.core=core;
        core.IsDocumentPlayingAudioChanged+=(_,_)=>{if(Audible){if(!quiet){Since=DateTime.UtcNow;Heard?.Invoke();}}else if(!Sounds)Silent?.Invoke();};
        core.GetDevToolsProtocolEventReceiver("Media.playerEventsAdded").DevToolsProtocolEventReceived+=(_,e)=>Follow(()=>players.Events(e.ParameterObjectAsJson));
        core.GetDevToolsProtocolEventReceiver("Media.playerPropertiesChanged").DevToolsProtocolEventReceived+=(_,e)=>Follow(()=>players.Properties(e.ParameterObjectAsJson));
        core.NavigationStarting+=(_,_)=>{if(quiet&&!Audible){quiet=false;Silent?.Invoke();}};
        core.CallDevToolsProtocolMethodAsync("Media.enable","{}").Observe("page-sound");
    }

    /// <summary>Begins to follow a page; the same one each time it is asked for.</summary>
    internal static PageSound Of(CoreWebView2 core)=>known.GetValue(core,made=>new(made));

    /// <summary>Heard now, whoever plays it.</summary>
    internal bool Sounds=>Audible||quiet;
    /// <summary>Something with sound is on its way, though it may have the volume off.</summary>
    internal bool Moves=>players.Playing;

    /// <summary>What it plays is long enough to be listened to. A page that does not say how long it is waited for.</summary>
    internal async Task<bool> Lasts()
    {
        for(var end=DateTime.UtcNow+Notice;DateTime.UtcNow<end;await Task.Delay(200))
        {
            if(!Sounds)return false;
            if(players.Longest>Notice.TotalSeconds)return true;
        }
        return Sounds;
    }

    bool Audible
    {
        get
        {
            try{return core.IsDocumentPlayingAudio;}
            catch(Exception error) when(Gone(error)){return false;}
        }
    }

    void Follow(Func<bool> read)
    {
        bool started=read();
        if(started&&Sounds)Again?.Invoke();
        else if(started)Look(DateTime.UtcNow).Observe("page-sound");
        else if(quiet&&!players.Playing){quiet=false;if(!Audible)Silent?.Invoke();}
    }

    /// <summary>The browser needs a moment to hear it. If it does not, the page is asked, as the moving covers are players too.</summary>
    async Task Look(DateTime since)
    {
        int mine=++looks;
        await Task.Delay(Settles);
        if(mine!=looks||!players.Playing||Audible||quiet)return;
        if(!await PagePlayers.Goes(core)||mine!=looks||!players.Playing)return;
        quiet=true;
        Since=since;
        Heard?.Invoke();
    }

    static bool Gone(Exception error)=>error is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException;
}
