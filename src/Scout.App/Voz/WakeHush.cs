using System;
using System.Threading;
using System.Threading.Tasks;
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
    static int round;

    internal static void Suspected()
    {
        lock(gate)
        {
            if(Environment.TickCount64<distrusted)return;
            OtherSounds.Music.Begin(key);
            Leave(++round,Longest);
        }
    }

    /// <summary>The dictation opens its own microphone now: until then the music does not come back up.</summary>
    internal static void Confirmed(){lock(gate){distrusted=0;Leave(++round,UntilDictation);}}

    internal static void Dismissed()
    {
        lock(gate){round++;distrusted=Environment.TickCount64+(long)Distrust.TotalMilliseconds;OtherSounds.Music.End(key);}
    }

    static void Leave(int mine,TimeSpan after)=>Task.Delay(after).ContinueWith(_=>{lock(gate)if(mine==round)OtherSounds.Music.End(key);},CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default).Observe("wake-hush");
}
