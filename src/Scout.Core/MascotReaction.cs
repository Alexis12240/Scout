// Explicit usings: this file is also linked into Scout.Setup, which disables implicit usings.
using System;
using System.Linq;
namespace Scout.Core;
public enum MascotPhase { Idle,Attention,Exploring,Found,Updated,Empty,Error,Cancelled,Greeting,Typing,Selected,Launch,IdleGesture }
public readonly record struct MascotPose(double EyeX=0,double EyeY=0,double Tilt=0,double EyeHeight=48,double ScaleX=1,double ScaleY=1,MascotPhase Phase=MascotPhase.Idle,double Bob=0,double Happy=0,double Curious=0)
{public static MascotPose Neutral=>new(0,0,0,48,1,1);}

/// <summary>Query-generation-bound visual state. No query text, I/O, delays or
/// dependency on WPF; a publication never waits for a reaction.</summary>
public sealed class MascotReaction
{
    long revision,start,overlayAt;bool searching,found,pendingUpdate;
    MascotPhase overlay;MascotPose from=MascotPose.Neutral;
    public long Revision=>revision;
    static double Smooth(double t){t=Math.Clamp(t,0,1);return t*t*t*(t*(t*6-15)+10);}
    static double Mix(double a,double b,double t)=>a+(b-a)*t;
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
    public void Type(long now){if(!searching&&overlay!=MascotPhase.Typing)React(MascotPhase.Typing,now);}
    public void Selection(long now)=>React(MascotPhase.Selected,now);
    public void Launch(long now){searching=false;pendingUpdate=false;React(MascotPhase.Launch,now);}
    public void IdleGesture(long now){if(!searching&&overlay==MascotPhase.Idle)React(MascotPhase.IdleGesture,now);}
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
        int duration=overlay switch{MascotPhase.Found=>480,MascotPhase.Updated=>320,MascotPhase.Empty=>1150,MascotPhase.Error=>460,MascotPhase.Greeting=>900,MascotPhase.Selected=>600,MascotPhase.Launch=>550,MascotPhase.IdleGesture=>1150,_=>360};
        double u=Math.Clamp((double)(now-overlayAt)/duration,0,1),blend=Smooth(u),pulse=Math.Pow(Math.Sin(Math.PI*u),2);
        var pose=new MascotPose(Mix(from.EyeX,target.EyeX,blend),Mix(from.EyeY,target.EyeY,blend),Mix(from.Tilt,target.Tilt,blend),Mix(from.EyeHeight,target.EyeHeight,blend),Mix(from.ScaleX,target.ScaleX,blend),Mix(from.ScaleY,target.ScaleY,blend),overlay);
        pose=overlay switch
        {
            MascotPhase.Attention=>pose with{EyeHeight=pose.EyeHeight+4*pulse,ScaleX=pose.ScaleX-.025*pulse,ScaleY=pose.ScaleY+.025*pulse},
            MascotPhase.Found=>pose with{EyeX=pose.EyeX+6.4*pulse,EyeY=pose.EyeY+.9*pulse,EyeHeight=pose.EyeHeight+3*pulse,ScaleX=pose.ScaleX+.045*pulse,ScaleY=pose.ScaleY-.035*pulse,Bob=-7*pulse,Happy=pulse},
            MascotPhase.Updated=>pose with{EyeX=pose.EyeX+4.5*pulse,EyeY=pose.EyeY+1.5*pulse},
            MascotPhase.Empty=>pose with{EyeX=pose.EyeX-8*pulse,EyeY=pose.EyeY-1.5*pulse,Tilt=pose.Tilt+7*pulse,EyeHeight=pose.EyeHeight-8*pulse,Curious=pulse},
            MascotPhase.Greeting=>pose with{EyeX=pose.EyeX+7*pulse,Tilt=pose.Tilt+7*Math.Sin(u*Math.PI*3)*pulse,ScaleX=pose.ScaleX+.06*pulse,ScaleY=pose.ScaleY-.045*pulse,Bob=-8*pulse},
            MascotPhase.Typing=>pose with{EyeX=pose.EyeX+9*pulse,EyeY=pose.EyeY+1*pulse,Tilt=pose.Tilt-2*pulse},
            MascotPhase.Selected=>pose with{EyeX=pose.EyeX+10*pulse,Tilt=pose.Tilt+4*pulse,ScaleX=pose.ScaleX-.035*pulse,ScaleY=pose.ScaleY+.025*pulse},
            MascotPhase.Launch=>pose with{ScaleX=pose.ScaleX-.07*pulse,ScaleY=pose.ScaleY+.055*pulse,Bob=-13*pulse,Happy=.85*pulse},
            MascotPhase.IdleGesture=>pose with{EyeX=pose.EyeX+5*pulse,Tilt=pose.Tilt+2.5*pulse,ScaleX=pose.ScaleX+.009*pulse,ScaleY=pose.ScaleY-.006*pulse},
            MascotPhase.Error=>pose with{EyeY=pose.EyeY+6.2*pulse,EyeHeight=pose.EyeHeight-3*pulse},
            _=>pose
        };
        if(u>=1){overlay=MascotPhase.Idle;if(pendingUpdate){pendingUpdate=false;from=target;overlay=MascotPhase.Updated;overlayAt=now;}return target;}
        return pose;
    }
}
