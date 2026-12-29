using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
namespace Scout;

/// <summary>Keeps Windows aware of the next hour, away from the window. No WPF, so it can be checked anywhere.</summary>
/// <param name="write">The next one of all and the next alarm; null when there is none.</param>
/// <param name="failed">Once, the first time Windows does not take it.</param>
internal sealed class ReminderWake(Action<DateTime?,DateTime?> write,Action<Exception> failed)
{
    readonly object gate=new();
    (DateTime? Next,DateTime? Alarm)? wanted,written;
    Task working=Task.CompletedTask;
    bool told;

    /// <summary>What has already rung waits for Scout to be opened, not for an hour.</summary>
    /// <param name="timer">When the countdown ends: it rings like an alarm.</param>
    internal static (DateTime? Next,DateTime? Alarm) Hours(IEnumerable<Reminder> kept,DateTime? timer,DateTime now)
    {
        var coming=kept.Select(one=>(one.Again is {} again&&one.At<=now?again.Next(one.At,now):one.At,one.Alarm)).Concat(timer is {} ends?[(ends,true)]:[]).Where(one=>one.Item1>now).OrderBy(one=>one.Item1).ToArray();
        return (coming.Length==0?null:coming[0].Item1,coming.Where(one=>one.Item2).Select(one=>(DateTime?)one.Item1).FirstOrDefault());
    }

    /// <summary>Cheap when nothing changed, so it can be asked at every look.</summary>
    internal void Update(IEnumerable<Reminder> kept,DateTime? timer,DateTime now)
    {
        lock(gate)
        {
            wanted=Hours(kept,timer,now);
            if(wanted!=written&&working.IsCompleted)working=Task.Run(Work);
        }
    }
    /// <summary>Before Scout closes.</summary>
    internal void Finish(TimeSpan most)
    {
        Task last;
        lock(gate)last=working;
        last.Wait(most);
    }

    void Work()
    {
        while(true)
        {
            (DateTime? Next,DateTime? Alarm) now;
            lock(gate)
            {
                // Said inside the lock, so what comes right after starts again.
                if(wanted is not {} asked||asked==written){working=Task.CompletedTask;return;}
                now=asked;
            }
            try{write(now.Next,now.Alarm);}
            catch(Exception error)
            {
                bool first=!told;told=true;
                if(first)failed(error);
            }
            // Also when it could not: it is tried again with the next hour, not every five seconds.
            lock(gate)written=now;
        }
    }
}
