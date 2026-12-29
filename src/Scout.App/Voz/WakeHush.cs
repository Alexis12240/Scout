using System;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

/// <summary>
/// Making sure that it was «Hey Scout» takes a second or two, and what is asked comes right behind: with the music loud it would be heard
/// mixed with the song. So it goes down with the suspicion. If it was nothing it comes back, and for a while suspicions leave it alone:
/// a song that sounds like the call must not make itself go up and down.
/// </summary>
internal static class WakeHush
{
    internal static TimeSpan Longest=TimeSpan.FromSeconds(4),UntilDictation=TimeSpan.FromSeconds(1.5),Distrust=TimeSpan.FromSeconds(30);
    static readonly object key=new(),gate=new();
    static long distrusted;
    static int round,notes;

    internal static void Suspected()
    {
        lock(gate)
        {
            if(Environment.TickCount64<distrusted){Note("suspected-again");return;}
            Note("suspected");
            OtherSounds.Music.Begin(key);
            Leave(++round,Longest);
        }
    }

    /// <summary>The dictation opens its own microphone now: until then the music does not come back up.</summary>
    internal static void Confirmed(){lock(gate){Note("confirmed");distrusted=0;Leave(++round,UntilDictation);}}

    /// <param name="why">In one word, for the report.</param>
    internal static void Dismissed(string? why=null)
    {
        lock(gate){Note("dismissed",why);round++;distrusted=Environment.TickCount64+(long)Distrust.TotalMilliseconds;OtherSounds.Music.End(key);}
    }

    // For the report: when, never what was heard. A television may be suspected all day, and the other notes need their room.
    static void Note(string what,string? why=null)
    {
        if(++notes<=200)DiagnosticEventLog.Record(DiagnosticEventLog.Create("wake-word","wake-word",what,why),static()=>ScoutSettings.DataDirectory).Observe("wake-hush");
    }

    static void Leave(int mine,TimeSpan after)=>Task.Delay(after).ContinueWith(_=>{lock(gate)if(mine==round)OtherSounds.Music.End(key);},CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default).Observe("wake-hush");
}
