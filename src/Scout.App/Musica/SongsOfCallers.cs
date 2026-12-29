using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
using Windows.Media.Control;
namespace Scout;

/// <summary>
/// The song that plays inside the very program that uses the microphone, as in another tab of the same browser. Windows gives both one
/// volume, so it cannot go down without lowering also the voice of a call: it is paused, and goes on when the microphone is free.
/// </summary>
internal static class SongsOfCallers
{
    static readonly SemaphoreSlim turn=new(1,1);
    static readonly HashSet<string> seen=new(StringComparer.OrdinalIgnoreCase),paused=new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Each program once while it talks: if somebody plays it again meanwhile, they want it.</summary>
    internal static async Task PauseAsync(IReadOnlyCollection<string> programs)
    {
        await turn.WaitAsync().ConfigureAwait(false);
        try
        {
            if(programs.All(seen.Contains))return;
            var media=await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().ConfigureAwait(false);
            foreach(var session in media.GetSessions())
            {
                string app=session.SourceAppUserModelId??"";
                if(!programs.Any(program=>!seen.Contains(program)&&ProgramFamily.IsMediaOf(app,program))||session.GetPlaybackInfo()?.PlaybackStatus!=GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)continue;
                if(await session.TryPauseAsync().AsTask().ConfigureAwait(false))paused.Add(app);
            }
            seen.UnionWith(programs);
        }
        catch(Exception error){FailureLog.RecordTolerated(error,"songs-of-callers");}
        finally{turn.Release();}
    }

    internal static async Task ResumeAsync()
    {
        await turn.WaitAsync().ConfigureAwait(false);
        try
        {
            seen.Clear();
            if(paused.Count==0)return;
            var media=await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().ConfigureAwait(false);
            foreach(var session in media.GetSessions())
                if(paused.Contains(session.SourceAppUserModelId??"")&&session.GetPlaybackInfo()?.PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)
                    await session.TryPlayAsync().AsTask().ConfigureAwait(false);
        }
        catch(Exception error){FailureLog.RecordTolerated(error,"songs-of-callers");}
        finally{paused.Clear();turn.Release();}
    }
}
