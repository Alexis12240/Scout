using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
namespace Scout.Core;

/// <summary>What one program is playing, with its own volume: the one Windows keeps for each program, not that of the speakers.</summary>
public abstract class SoundSession
{
    /// <summary>This very sound.</summary>
    public abstract string Id{get;}
    /// <summary>The program it belongs to. Windows remembers the volume for it, also after it closes.</summary>
    public abstract string Program{get;}
    public abstract bool Playing{get;}
    /// <summary>Its program is using the microphone: it may be the voice of a call, so it is not touched.</summary>
    public virtual bool Speaking=>false;
    /// <summary>0 to 1.</summary>
    public abstract float Volume{get;set;}
}

/// <summary>
/// While the microphone is open, for Scout or for another program, what the others play goes down, and comes back when it closes. Windows remembers the volume of
/// each program, so what is owed is written down before touching anything: if Scout ends badly, the next one pays it back.
/// A volume that somebody moved meanwhile is theirs and is left alone.
/// </summary>
/// <param name="sessions">What is being played now by other programs.</param>
/// <param name="file">Where what is owed is written down.</param>
public sealed class MusicDucking(Func<IReadOnlyList<SoundSession>> sessions,Func<string> file,Action<Exception> tolerated)
{
    /// <summary>What is left of the volume, some 16 decibels less: it is still heard, and the voice is over it.</summary>
    public const float Left=.15f;
    const float Same=.02f,Audible=.02f;
    const int Steps=8;
    /// <summary>How long going down and coming back take, and how long it waits before coming back: «pausa» must not make the song
    /// louder for a moment just before it stops.</summary>
    public TimeSpan Down{get;init;}=TimeSpan.FromMilliseconds(120);
    public TimeSpan Up{get;init;}=TimeSpan.FromMilliseconds(400);
    public TimeSpan Before{get;init;}=TimeSpan.FromMilliseconds(350);

    public sealed class Debt
    {
        public string Id{get;set;}="";
        public string Program{get;set;}="";
        public float Was{get;set;}
        /// <summary>The last volume that Scout gave it.</summary>
        public float Now{get;set;}
    }

    readonly object gate=new();
    readonly object work=new();
    List<Debt>? owed; // Guarded by work.
    bool mine,others,lowered,again;
    bool Wanted=>mine||others;
    readonly HashSet<string> seen=[]; // What was already playing in this turn. Guarded by work.
    Task? running;

    /// <summary>Scout opens the microphone. It does not wait. Opened again right after closing, nothing had come back up yet: what has
    /// begun to play in between goes down too.</summary>
    public void Begin()=>Want(ref mine,true,look:true);
    /// <summary>Scout closed it. It does not wait either.</summary>
    public void End()=>Want(ref mine,false);
    /// <summary>Whether another program is using it. Told again while it lasts, what has begun to play since then goes down too.</summary>
    public void Others(bool use)=>Want(ref others,use,look:use);

    void Want(ref bool who,bool low,bool look=false)
    {
        lock(gate)
        {
            who=low;
            again|=look&&lowered;
            Monitor.PulseAll(gate);
            if(running is null&&(Wanted!=lowered||again))running=Task.Run(Follow);
        }
    }

    void Follow()
    {
        while(true)
        {
            bool low,look;
            lock(gate)
            {
                look=again&&lowered&&Wanted;again=false;
                if(Wanted==lowered&&!look){running=null;Monitor.PulseAll(gate);return;}
                low=Wanted;
                if(!low&&Before>TimeSpan.Zero)
                {
                    // It is opened again right away: it never came back up.
                    var until=DateTime.UtcNow+Before;
                    while(!Wanted&&!hurry&&DateTime.UtcNow<until)Monitor.Wait(gate,until-DateTime.UtcNow is {Ticks:>0} left?left:TimeSpan.FromMilliseconds(1));
                    if(Wanted)continue;
                }
            }
            try{lock(work){if(look)Look();else if(low)Lower();else Return();}}
            catch(Exception error){tolerated(error);}
            lock(gate)lowered=low;
        }
    }
    volatile bool hurry;

    /// <summary>Scout is leaving: everything goes back now, and this waits for it, but never for long.</summary>
    public void Finish(TimeSpan patience)
    {
        lock(gate)
        {
            hurry=true;mine=others=false;
            Monitor.PulseAll(gate);
            if(running is null&&lowered)running=Task.Run(Follow);
            var until=DateTime.UtcNow+patience;
            while(running is not null&&until-DateTime.UtcNow is {Ticks:>0} left)Monitor.Wait(gate,left);
            hurry=false;
        }
    }

    /// <summary>The Scout before this one ended without giving the volume back.</summary>
    public void Recover()
    {
        lock(gate)if(lowered||running is not null)return;
        try{lock(work)if(Owed.Count>0)Return(slowly:false);}
        catch(Exception error){tolerated(error);}
    }

    List<Debt> Owed=>owed??=Read();

    void Lower()
    {
        // A program that closed while it was low comes back low: what it had is what was owed to it.
        var before=Owed;
        var lowering=new List<(SoundSession Sound,Debt Debt)>();
        seen.Clear();
        foreach(var sound in sessions())
        {
            if(!sound.Playing||sound.Speaking)continue;
            seen.Add(sound.Id);
            float volume=sound.Volume;
            var old=Find(before,sound);
            float was=old is not null&&Math.Abs(volume-old.Now)<Same?old.Was:volume;
            if(was<Audible)continue;
            lowering.Add((sound,new(){Id=sound.Id,Program=sound.Program,Was=was,Now=was*Left}));
        }
        owed=[..before.Where(debt=>!lowering.Any(one=>one.Debt.Id==debt.Id||one.Debt.Program==debt.Program)),..lowering.Select(one=>one.Debt)];
        if(lowering.Count==0)return;
        Write();
        Move([..lowering.Select(one=>(one.Sound,one.Debt,one.Sound.Volume,one.Debt.Was*Left))],Down);
    }

    /// <summary>It is already low and stays so for long, as in a call: a song that begins goes down, and a program that takes the
    /// microphone gets its volume back. What was playing and was moved by somebody stays as they left it.</summary>
    void Look()
    {
        var moves=new List<(SoundSession,Debt,float,float)>();
        var next=new List<Debt>(Owed);
        foreach(var sound in sessions())
        {
            var debt=Find(next,sound);
            float volume=sound.Volume;
            bool low=debt is not null&&Math.Abs(volume-debt.Now)<Same;
            if(sound.Speaking)
            {
                if(!low)continue;
                next.Remove(debt!);seen.Remove(sound.Id);
                moves.Add((sound,debt!,volume,debt!.Was));
            }
            else if(sound.Playing&&seen.Add(sound.Id)&&(low||volume>=Audible))
            {
                if(low&&debt!.Id==sound.Id)continue;
                // The program was moved by somebody meanwhile: its next song too is as they want it.
                if(debt is not null&&!low&&Math.Abs(volume-debt.Was)>=Same)continue;
                // Another song of the same program comes with the volume that Scout left.
                float was=low?debt!.Was:volume;
                var fresh=new Debt{Id=sound.Id,Program=sound.Program,Was=was,Now=was*Left};
                next.Add(fresh);
                if(!low)moves.Add((sound,fresh,volume,fresh.Now));
            }
        }
        if(moves.Count==0&&next.Count==Owed.Count)return;
        // While they move, what is written is the most that can be owed.
        var after=next;
        owed=[..after,..Owed.Where(debt=>!after.Contains(debt))];
        Write();
        Move(moves,Down);
        owed=after;
        Write();
    }

    void Return(bool slowly=true)
    {
        var paid=new HashSet<Debt>();
        var rising=new List<(SoundSession,Debt,float,float)>();
        foreach(var sound in sessions())
        {
            if(Find(Owed,sound) is not {} debt)continue;
            float volume=sound.Volume;
            paid.Add(debt);
            if(Math.Abs(volume-debt.Now)<Same)rising.Add((sound,debt,volume,debt.Was));
        }
        Move(rising,slowly&&!hurry?Up:TimeSpan.Zero);
        // What is owed to a program that is no longer there waits for it.
        owed=[..Owed.Where(debt=>!paid.Any(done=>done.Program==debt.Program))];
        Write();
    }

    static Debt? Find(List<Debt> debts,SoundSession sound)=>debts.FirstOrDefault(debt=>debt.Id==sound.Id)??debts.FirstOrDefault(debt=>debt.Program==sound.Program);

    void Move(List<(SoundSession Sound,Debt Debt,float From,float To)> moves,TimeSpan time)
    {
        if(moves.Count==0)return;
        int steps=time>TimeSpan.Zero?Steps:1;
        var last=new Dictionary<SoundSession,float>();
        for(int step=1;step<=steps;step++)
        {
            if(hurry)step=steps;
            foreach(var (sound,debt,from,to) in moves)
            {
                try
                {
                    // Somebody took hold of it on the way.
                    if(last.TryGetValue(sound,out float mine)&&Math.Abs(sound.Volume-mine)>Same)continue;
                    float next=step==steps?to:from+(to-from)*step/steps;
                    sound.Volume=next;last[sound]=next;
                }
                catch(Exception error){if(step==steps)tolerated(error);} // The program closed meanwhile.
            }
            if(step<steps)Thread.Sleep(time/steps);
        }
    }

    List<Debt> Read()
    {
        try{return File.Exists(file())?JsonSerializer.Deserialize<List<Debt>>(File.ReadAllText(file()))?.Where(debt=>debt is {Was:>0 and <=1,Now:>=0 and <=1}).ToList()??[]:[];}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException){tolerated(error);return [];}
    }

    void Write()
    {
        for(int attempt=1;;attempt++)
        {
            try
            {
                if(Owed.Count==0){if(File.Exists(file()))File.Delete(file());return;}
                Directory.CreateDirectory(Path.GetDirectoryName(file())!);
                File.WriteAllText(file(),JsonSerializer.Serialize(Owed));
                return;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException)
            {
                // Another program, such as an antivirus, may have it open for a moment. An old note would pay back what is no longer owed.
                if(attempt==6){tolerated(error);return;}
                Thread.Sleep(20*attempt);
            }
        }
    }
}
