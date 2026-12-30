using System;
using System.Collections.Generic;
using System.Linq;
namespace Scout.Core;

/// <summary>
/// Whether somebody is talking to a program, or it just keeps the microphone. The tools that clean or watch the sound of a laptop have
/// it open all day: if they counted, the music would always be low and nothing would change when somebody does begin to talk.
/// </summary>
public sealed class MicrophoneTurns
{
    /// <summary>A program without a window, such as one for dictation, may be listened to for this long.</summary>
    public static readonly TimeSpan WithoutWindow=TimeSpan.FromMinutes(1);
    /// <summary>And one with a window but without anybody's voice, as a page that forgot to let go of it, for this long. A call has the voice of the other.</summary>
    public static readonly TimeSpan WithoutVoice=TimeSpan.FromMinutes(5);
    readonly Dictionary<int,(TimeSpan Since,bool Steady)> users=[];
    bool looked;

    /// <param name="recording">The processes that are recording now.</param>
    /// <param name="hasWindow">Whether the program of a process shows a window. Only asked when it matters.</param>
    /// <param name="hasVoice">Whether the program of a process also sounds.</param>
    /// <returns>Those that somebody is talking to.</returns>
    public IReadOnlyList<int> Look(IReadOnlyCollection<int> recording,TimeSpan now,Func<int,bool> hasWindow,Func<int,bool> hasVoice)
    {
        foreach(int gone in users.Keys.Where(id=>!recording.Contains(id)).ToArray())users.Remove(gone);
        foreach(int id in recording)
        {
            // What was already there when Scout began to look has been there for who knows how long.
            if(!users.TryGetValue(id,out var user))users[id]=user=(now,!looked);
            if(!user.Steady&&(now-user.Since>WithoutWindow&&!hasWindow(id)||now-user.Since>WithoutVoice&&!hasVoice(id)))users[id]=user with{Steady=true};
        }
        looked=true;
        return [..users.Where(user=>!user.Value.Steady).Select(user=>user.Key)];
    }

    /// <summary>Somebody turned the music up with these at the microphone: that is how they want it while they stay.</summary>
    public void Settle()
    {
        foreach(int id in users.Keys.ToArray())users[id]=users[id] with{Steady=true};
    }
}
