// Explicit usings: this file is also linked into Scout.Setup, which disables implicit usings.
using System;
using System.Linq;
namespace Scout.Core;
public enum MascotPhase { Idle,Attention,Exploring,Found,Updated,Empty,Error,Cancelled,Greeting,Typing,Selected,Launch,IdleGesture }
public readonly record struct MascotPose(double EyeX=0,double EyeY=0,double Tilt=0,double EyeHeight=48,double ScaleX=1,double ScaleY=1,MascotPhase Phase=MascotPhase.Idle,double Bob=0,double Happy=0,double Curious=0,double BodyX=0)
{public static MascotPose Neutral=>new(0,0,0,48,1,1);}

/// <summary>Query-generation-bound visual state. No query text, I/O, delays or
/// dependency on WPF; a publication never waits for a reaction.
/// Gestures follow the user's approved animation blocks (Scout_Animaciones,
/// 26-oct-2026): Block 1 (no results, selection, "ceder el paso" B, typing peek,
/// blink) and Block 2 v0.7 (v0.5 eye exploration, Found B, Updated A). The body is
/// a rigid shape: only rotation, horizontal translation and gaze; never squash,
/// stretch, vertical hops or a changed face. Idle personality follows Block 3 v0.1
/// variant B "curiosidad natural" (chosen 17-nov-2026): five eye-only glances per
/// 28 s cycle. The greeting is not designed yet and stays a minimal eye notice.</summary>
public sealed class MascotReaction
{
    long revision,start,overlayAt,typingUntil;bool searching,found,pendingUpdate;
    MascotPhase overlay;MascotPose from=MascotPose.Neutral;
    public long Revision=>revision;
    static double Smooth(double t){t=Math.Clamp(t,0,1);return t*t*t*(t*(t*6-15)+10);}
    static double Mix(double a,double b,double t)=>a+(b-a)*t;
    static double Part(double u,double a,double b)=>Smooth((u-a)/(b-a));
    // Piecewise keyframes with the cubic smoothstep (3t²−2t³) of the approved labs.
    static double Key(double ms,params (double T,double V)[] keys)
    {
        if(ms<=keys[0].T)return keys[0].V;
        for(int i=1;i<keys.Length;i++)if(ms<=keys[i].T){double t=Math.Clamp((ms-keys[i-1].T)/(keys[i].T-keys[i-1].T),0,1);return Mix(keys[i-1].V,keys[i].V,t*t*(3-2*t));}
        return keys[^1].V;
    }
    static readonly (double X,double Y,int Travel,int Hold)[][] routes=
    [
        [(11,-15,350,230),(7,11,370,150),(-13,2,430,220),(11,-15,520,185),(-9,-11,330,190),(-5,13,420,165),(0,0,330,80)],
        [(-14,-8,330,140),(5,-15,470,250),(12,8,410,190),(-14,-8,540,170),(-3,15,390,200),(13,-6,410,160),(0,0,330,90)],
        [(8,12,400,180),(-12,-12,460,220),(14,-8,480,130),(8,12,390,190),(-8,7,410,185),(0,-13,350,190),(0,0,250,100)]
    ];
    public void Begin(long generation,long now)
    {
        from=Sample(now);revision=generation;start=overlayAt=now;searching=true;found=pendingUpdate=false;overlay=MascotPhase.Attention;
    }
    public void Continue(long generation,long now){revision=generation;start=now;searching=true;found=true;}
    public void Publish(long generation,int count,bool changed,bool complete,long now)
    {
        if(generation!=revision||overlay==MascotPhase.Error&&!searching)return;
        if(count>0&&!found){found=true;React(MascotPhase.Found,now);}
        else if(count>0&&changed)
        {
            if(overlay==MascotPhase.Found&&now-overlayAt<480)pendingUpdate=true;
            else React(MascotPhase.Updated,now);
        }
        if(complete){searching=false;if(count==0)React(MascotPhase.Empty,now);}
    }
    public void Fail(long generation,long now){if(generation==revision){searching=false;pendingUpdate=false;React(MascotPhase.Error,now);}}
    public void Cancel(long generation,long now){if(generation==revision){searching=false;pendingUpdate=false;React(MascotPhase.Cancelled,now);}}
    public void Greet(long now){if(!searching)React(MascotPhase.Greeting,now);}
    // Typing peek: each keystroke keeps the peek for 1400 ms after the last key.
    public void Type(long now){if(searching)return;typingUntil=now+1400;if(overlay!=MascotPhase.Typing)React(MascotPhase.Typing,now);}
    public void Selection(long now)=>React(MascotPhase.Selected,now);
    public void Launch(long now){searching=false;pendingUpdate=false;React(MascotPhase.Launch,now);}
    // Block 3 · B "curiosidad natural": start (ms in a 28 s cycle), duration, gaze.
    static readonly (int Start,int Duration,double X,double Y)[] curious=[(2800,860,7,-2),(6650,900,-6,4),(11300,930,3,-5),(15100,780,7,2),(21100,870,-5,-2)];
    const int IdleCycle=28000;
    int idleIndex;(int Duration,double X,double Y) idleGlance;
    /// <summary>Delay before the first idle glance after the mascot appears.</summary>
    public static int FirstIdleDelay=>curious[0].Start;
    /// <summary>Plays the next idle glance (only when nothing else is happening) and
    /// returns the delay in ms until the following one, keeping the B cycle's rhythm.</summary>
    public int IdleGesture(long now)
    {
        var glance=curious[idleIndex];
        if(!searching&&overlay==MascotPhase.Idle){idleGlance=(glance.Duration,glance.X,glance.Y);React(MascotPhase.IdleGesture,now);}
        int next=(idleIndex+1)%curious.Length;
        int delay=next==0?IdleCycle-glance.Start+curious[0].Start:curious[next].Start-glance.Start;
        idleIndex=next;return delay;
    }
    void React(MascotPhase phase,long now){from=Sample(now);overlay=phase;overlayAt=now;}
    public void Reset(){searching=found=pendingUpdate=false;overlay=MascotPhase.Idle;from=MascotPose.Neutral;}
    MascotPose Base(long now)
    {
        if(!searching)return MascotPose.Neutral;
        long elapsed=Math.Max(0,now-start-180);int cycle=0;double time=elapsed%routes.Sum(route=>route.Sum(p=>p.Travel+p.Hold));
        while(true){int length=routes[cycle%3].Sum(p=>p.Travel+p.Hold);if(time<length)break;time-=length;cycle++;}
        double x=0,y=0;int segment=0;
        foreach(var target in routes[cycle%3])
        {
            if(time<=target.Travel+target.Hold)
            {
                double t=Smooth(time/target.Travel),arc=time<target.Travel?Math.Pow(Math.Sin(Math.PI*t),2)*3.8*(segment%2==0?1:-1):0;
                double eyeX=Mix(x,target.X,t)+arc*.28,eyeY=Mix(y,target.Y,t)+arc;
                return new(eyeX,eyeY,Math.Clamp(eyeX*.065,-1.05,1.05),48,1,1,MascotPhase.Exploring);
            }
            time-=target.Travel+target.Hold;x=target.X;y=target.Y;segment++;
        }
        return MascotPose.Neutral;
    }
    public MascotPose Sample(long now)
    {
        var target=Base(now);if(overlay==MascotPhase.Idle)return target;
        double ms=now-overlayAt;
        int duration=overlay switch{MascotPhase.Found=>480,MascotPhase.Updated=>320,MascotPhase.Empty=>840,MascotPhase.Error=>460,MascotPhase.Cancelled=>480,
            MascotPhase.Selected=>680,MascotPhase.Launch=>720,MascotPhase.IdleGesture=>idleGlance.Duration,MascotPhase.Typing=>(int)Math.Max(130,typingUntil-overlayAt)+240,_=>360};
        double u=Math.Clamp(ms/duration,0,1),blend=Smooth(u),wave=Math.Pow(Math.Sin(Math.PI*u),2);
        // Each gesture starts from the pose it interrupts and settles on the base pose.
        var pose=new MascotPose(Mix(from.EyeX,target.EyeX,blend),Mix(from.EyeY,target.EyeY,blend),Mix(from.Tilt,target.Tilt,blend),Mix(from.EyeHeight,target.EyeHeight,blend),1,1,overlay,BodyX:Mix(from.BodyX,target.BodyX,blend));
        pose=overlay switch
        {
            // Start of a search / greeting: a short eye widening, no body motion.
            MascotPhase.Attention or MascotPhase.Greeting=>pose with{EyeHeight=pose.EyeHeight*(1+.08*wave)},
            // Block 3 · B: a brief glance, eased in and out; the body stays still.
            MascotPhase.IdleGesture=>pose with{EyeX=pose.EyeX+idleGlance.X*Glance(u),EyeY=pose.EyeY+idleGlance.Y*Glance(u)},
            // Block 2 · Found B: a brief look toward the result, then the centre.
            MascotPhase.Found=>Found(pose,u),
            // Block 2 · Updated A: a quick glance at the new batch, no second celebration.
            MascotPhase.Updated=>Updated(pose,u),
            // Block 1 · no results: rigid "no" with pauses and damping.
            MascotPhase.Empty=>pose with
            {
                Tilt=pose.Tilt+Key(ms,(0,0),(120,-7),(240,-7),(395,8),(500,8),(620,-4),(715,2),(840,0)),
                EyeX=pose.EyeX+Key(ms,(0,0),(60,-5),(240,-5),(315,5),(500,5),(590,-2),(760,0),(840,0)),
                BodyX=pose.BodyX+Key(ms,(0,0),(120,-2),(240,-2),(395,2),(500,2),(620,-1),(840,0))
            },
            // Block 1 · selection: eyes lead (0–105 ms), body confirms (105–235), hold, return without rebound.
            MascotPhase.Selected=>pose with
            {
                EyeX=pose.EyeX+Key(ms,(0,0),(105,10),(440,10),(680,0)),EyeY=pose.EyeY+Key(ms,(0,0),(105,7),(440,7),(680,0)),
                Tilt=pose.Tilt+Key(ms,(0,0),(105,0),(235,3.4),(440,3.4),(680,0)),BodyX=pose.BodyX+Key(ms,(0,0),(105,0),(235,2),(440,2),(680,0))
            },
            // Block 1 · open an app, "ceder el paso" B (720 ms): look, then make way.
            MascotPhase.Launch=>pose with
            {
                EyeX=pose.EyeX+Key(ms,(0,0),(108,10),(575,10),(720,0)),EyeY=pose.EyeY+Key(ms,(0,0),(108,3),(575,3),(720,0)),
                BodyX=pose.BodyX+Key(ms,(0,0),(368,-34),(575,-34),(720,0)),Tilt=pose.Tilt+Key(ms,(0,0),(368,-2.8),(575,-2.8),(720,0))
            },
            // Block 1 · typing peek: +19 u gaze and +5° in 130 ms, held while typing, 240 ms quadratic return.
            MascotPhase.Typing=>Typing(pose,ms,duration),
            // Errors and cancellations only return to the centre (no negation gesture).
            _=>pose
        };
        if(u>=1){overlay=MascotPhase.Idle;if(pendingUpdate){pendingUpdate=false;from=target;overlay=MascotPhase.Updated;overlayAt=now;}return target;}
        return pose;
    }
    static double Glance(double u)
    {
        static double Ease(double v){double t=Math.Clamp(v,0,1);return t*t*(3-2*t);}
        return Math.Min(Ease(u/.27),1-Ease((u-.63)/.37));
    }
    static MascotPose Found(MascotPose pose,double u)
    {
        double aim=Part(u,.10,.40)*(1-Part(u,.58,.94)),wave=Math.Pow(Math.Sin(Math.PI*u),2);
        return pose with{EyeX=pose.EyeX+6.4*aim,EyeY=pose.EyeY+.9*aim,Tilt=pose.Tilt+.55*aim,EyeHeight=pose.EyeHeight*(1+.06*wave)};
    }
    static MascotPose Updated(MascotPose pose,double u)
    {
        double glance=Part(u,.08,.32)*(1-Part(u,.53,.91));
        return pose with{EyeX=pose.EyeX+5.6*glance,EyeY=pose.EyeY+.7*glance,Tilt=pose.Tilt+.2*glance};
    }
    static MascotPose Typing(MascotPose pose,double ms,int duration)
    {
        double hold=duration-240,peek;
        if(ms<=130){double t=ms/130;peek=t*t*(3-2*t);}
        else if(ms<=hold)peek=1;
        else{double t=Math.Clamp((ms-hold)/240,0,1);peek=1-t*t;}
        return pose with{EyeX=pose.EyeX+19*peek,Tilt=pose.Tilt+5*peek};
    }
}
