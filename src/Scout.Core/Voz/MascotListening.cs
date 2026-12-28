// Explicit usings: like the rest of the mascot, it depends on nothing else.
using System;
namespace Scout.Core;

/// <summary>How the mascot is while it listens, in its grid of 256: where it is, how it leans and what shape it has.</summary>
/// <param name="Stretch">Taller and narrower above 0, the other way below.</param>
/// <param name="Round">1 is a ball, asleep.</param>
/// <param name="Turn">Whole turns of the star, in degrees; the eyes stay where they are.</param>
public readonly record struct ListeningPose(double BodyX,double BodyY,double Tilt,double Stretch,double Round,double Turn,
    double Up,double Right,double Down,double Left,double EyeX,double EyeY,double EyeHeight)
{
    /// <summary>How much further a point of the star at this angle goes, 0 being up and clockwise. Each of the four tips stretches by itself.</summary>
    public double Reach(double angle)
    {
        double reach=1;
        Add(Up,0);Add(Right,Math.PI/2);Add(Down,Math.PI);Add(Left,-Math.PI/2);
        return reach;
        void Add(double tip,double at)
        {
            double near=Math.Cos(angle-at);
            if(near>0)reach+=Math.Clamp(tip,-.3,.46)*Math.Pow(near,6);
        }
    }
}

/// <summary>
/// The mascot listening, as the user chose it on 28 December 2026 («Viva»). Asleep it is a ball; it wakes turning into the star,
/// leans towards the voice, and each syllable moves it in a different way. Quiet, it leans closer; loud, it jumps back; in a pause
/// it nods, and if nothing comes it waits moving its tips one after the other. The one gesture where its body changes shape:
/// the others, in <see cref="MascotReaction"/>, stay rigid. No sound is kept, only how loud it is.
/// </summary>
public sealed class MascotListening
{
    enum Stage{Off,Asleep,Awake,Resting}
    struct Part
    {
        internal double At,Speed,To;
        internal void Put(double value){At=To=value;Speed=0;}
        internal void Step(double dt,double seconds,double bounce)
        {
            double turn=2*Math.PI/seconds;int steps=Math.Max(1,(int)Math.Ceiling(dt/.002));double h=dt/steps;
            for(int i=0;i<steps;i++){Speed+=(turn*turn*(To-At)-2*(1-bounce)*turn*Speed)*h;At+=Speed*h;}
        }
        internal readonly bool Still(double near)=>Math.Abs(To-At)<near&&Math.Abs(Speed)<near*12;
    }
    const double Lively=1.3,OpenEyes=48,ClosedEyes=5,Ball=.92,NodSeconds=.4;
    // Which way the next syllable goes: to one side, up, to the other, arms out. Never twice the same in a row.
    static readonly int[] order=[0,2,1,3,0,1,3,2];
    Stage stage;
    Part tilt,x,y,stretch,round,turn,eyeX,eyeY,eyes,up,right,down,left;
    double time,awake,turned,nod,tap,quiet,look,swing,blink,blinkFor=.175;
    int side=1,lean=1,beats;
    bool words,spoke;

    /// <summary>It has something to do: draw it from <see cref="Pose"/>.</summary>
    public bool Active=>stage!=Stage.Off;
    /// <summary>It is attending, and not on its way back to what it was doing.</summary>
    public bool Attending=>stage is Stage.Asleep or Stage.Awake;
    public ListeningPose Pose
    {
        get
        {
            double shut=blink>0?1-.9*Math.Sin(Math.PI*blink/blinkFor):1;
            return new(x.At,y.At,tilt.At,Math.Clamp(stretch.At,-.2,.13),Math.Clamp(round.At,0,1),turn.At,up.At,right.At,down.At,left.At,
                eyeX.At,eyeY.At,Math.Clamp(eyes.At*shut,4,72));
        }
    }

    /// <summary>It may have been called, or the microphone is not open yet: a ball with its eyes closed.</summary>
    public void Sleep()
    {
        Clear();stage=Stage.Asleep;
        round.Put(Ball);eyes.Put(ClosedEyes);
    }

    /// <summary>It is listening. From asleep it wakes turning; in the bar, where it was already awake, it only leans.</summary>
    public void Attend()
    {
        if(stage==Stage.Awake)return;
        bool wakes=stage==Stage.Asleep;
        if(!wakes)Clear();
        stage=Stage.Awake;
        time=awake=turned=quiet=0;nod=tap=9;side=lean=1;beats=0;spoke=words=false;
        eyes.Speed=900;stretch.Speed=5*Lively;y.Speed=-300*Lively;
        up.Speed=3*Lively;right.Speed=4*Lively;down.Speed=5*Lively;left.Speed=6*Lively;
        if(wakes)turn.To=90;
    }

    /// <summary>A new word came out at its right.</summary>
    public void Word(){words=true;look=.32;}

    /// <summary>It understood: a turn, and then whatever gesture the answer has.</summary>
    public void Understand()
    {
        if(stage!=Stage.Awake){Rest();return;}
        turn.To=Math.Round(turn.To/90)*90+90;
        y.Speed-=330*Lively;stretch.Speed+=4*Lively;
        up.Speed+=7*Lively;right.Speed+=7*Lively;down.Speed+=7*Lively;left.Speed+=7*Lively;
        Rest();
    }

    /// <summary>Back to being the star of always.</summary>
    public void Rest(){if(stage!=Stage.Off)stage=Stage.Resting;}
    public void Stop(){Clear();stage=Stage.Off;}
    void Clear()
    {
        tilt.Put(0);x.Put(0);y.Put(0);stretch.Put(0);round.Put(0);turn.Put(0);eyeX.Put(0);eyeY.Put(0);eyes.Put(OpenEyes);
        up.Put(0);right.Put(0);down.Put(0);left.Put(0);
        blink=look=swing=0;
    }

    // --- What it hears

    const double Silence=-62,OverNoise=10,Rise=2.5,Apart=.15,Different=9;
    // What talking normally is with this microphone. It learns it as it goes, for as long as Scout runs.
    static double usual=-30;
    double noise=-60,before=-90,voice,sinceBeat=9;
    /// <summary>-1 when the voice is quiet for this microphone, 1 when it is loud.</summary>
    public int Loudness{get;private set;}
    /// <summary>For the checks: what talking normally is, in decibels.</summary>
    public static double Usual{get=>usual;set=>usual=value;}
    public int Beats=>beats;

    /// <param name="decibels">How loud it is now, as the microphone gives it, before any correction; 0 is the most there can be.</param>
    public void Hear(double decibels)
    {
        if(stage!=Stage.Awake||!double.IsFinite(decibels))return;
        noise=Math.Clamp(Math.Min(noise+.12,decibels),-80,-38);
        bool talking=decibels>Silence&&decibels>noise+OverNoise;
        double rise=decibels-before;before=decibels;
        if(!talking)return;
        if(!spoke)voice=decibels;
        spoke=true;quiet=0;
        // Between syllables the voice falls: how loud someone talks is in the high parts.
        voice+=(decibels-voice)*(decibels>voice?.3:.05);
        double over=voice-usual;
        Loudness=over<-Different?-1:over>Different?1:0;
        usual=Math.Clamp(usual+(voice-usual)*.004,-50,-14);
        if(rise>Rise&&sinceBeat>Apart)Syllable(Math.Clamp((decibels-usual+14)/28,0,1));
    }

    /// <param name="strength">0 to 1.</param>
    public void Syllable(double strength)
    {
        if(stage!=Stage.Awake)return;
        sinceBeat=0;
        double push=Lively*(.55+.7*strength);
        eyes.Speed+=100+200*strength;
        switch(order[beats++%order.Length])
        {
            case 0:swing=1;right.Speed+=9*push;left.Speed-=4*push;x.Speed+=150*push;break;
            case 1:swing=-1;left.Speed+=9*push;right.Speed-=4*push;x.Speed-=150*push;break;
            case 2:swing*=.3;y.Speed-=430*push;stretch.Speed+=5.5*push;up.Speed+=8*push;break;
            default:swing*=-.6;right.Speed+=8*push;left.Speed+=8*push;down.Speed-=4*push;stretch.Speed-=4*push;break;
        }
    }

    // --- Each frame

    /// <param name="dt">Seconds since the last one.</param>
    public void Advance(double dt)
    {
        if(stage==Stage.Off||dt<=0)return;
        dt=Math.Min(dt,.05);
        time+=dt;sinceBeat+=dt;blink=Math.Max(0,blink-dt);
        bool on=stage==Stage.Awake;
        if(on)Listen(dt);
        else
        {
            tilt.To=x.To=y.To=stretch.To=eyeX.To=eyeY.To=up.To=right.To=down.To=left.To=0;
            round.To=stage==Stage.Asleep?Ball:0;eyes.To=stage==Stage.Asleep?ClosedEyes:OpenEyes;
        }
        tilt.Step(dt,on?.34:.24,on?.3:0);x.Step(dt,.36,on?.2:0);y.Step(dt,.3,on?.32:.1);
        stretch.Step(dt,.3,.38);round.Step(dt,.3,.05);turn.Step(dt,.42,.16);
        eyeX.Step(dt,.15,0);eyeY.Step(dt,.14,0);eyes.Step(dt,.24,on?.3:0);
        up.Step(dt,.3,.34);right.Step(dt,.3,.34);down.Step(dt,.3,.34);left.Step(dt,.3,.34);
        if(stage==Stage.Resting&&tilt.Still(.05)&&x.Still(.1)&&y.Still(.1)&&turn.Still(.2)&&stretch.Still(.002)&&round.Still(.002)&&eyes.Still(.2)&&eyeX.Still(.1)
            &&up.Still(.002)&&right.Still(.002)&&down.Still(.002)&&left.Still(.002))Stop();
    }

    void Listen(double dt)
    {
        awake+=dt;turned+=dt;nod+=dt;tap+=dt;quiet+=dt;look=Math.Max(0,look-dt);
        bool talking=quiet<.2;
        swing*=Math.Exp(-dt*(talking?.9:4));
        // A phrase ended: it nods once. If nothing else comes, it changes side and waits.
        if(spoke&&quiet>.32&&nod>5){nod=0;spoke=false;Shut(.26);swing=0;stretch.Speed-=4.5*Lively;tap=-.3;}
        if(!talking&&quiet>1.05&&turned>1.5&&awake>2){side=-side;turned=0;Shut(.2);}
        if(turned>.1)lean=side; // The eyes go first.
        double wave=Math.Sin(time*2.4),nodding=nod<NodSeconds?Math.Sin(Math.PI*nod/NodSeconds):0;
        tilt.To=(lean*(Loudness<0?10:Loudness>0?3:6)+swing*15*Lively+wave*1.6)*(1-.55*nodding)+(Loudness<0?5:0);
        x.To=lean*(Loudness<0?13:Loudness>0?-7:7)+swing*13*Lively;
        y.To=Loudness<0?6:0;stretch.To=.025*wave;round.To=Loudness<0?.3:0;
        eyeX.To=words?look>0?19:side>0?13:6:turned is >1.1 and <1.9&&awake>1.2?0:side*9;
        eyeY.To=(words?0:-5)+(Loudness<0?2:0)+12*nodding;
        eyes.To=Loudness<0?33:Loudness>0?63:52;
        double rest=Loudness>0?.09*Lively:.03*wave;
        up.To=Loudness<0?.42*Lively:rest+Tapping(0);right.To=Loudness<0?0:rest+Tapping(1);
        down.To=Loudness<0?-.1:rest+Tapping(2);left.To=Loudness<0?0:rest+Tapping(3);

        // One tip after the other, like fingers on a table.
        double Tapping(int tip)
        {
            if(talking||tap is <=0 or >=8)return 0;
            double u=tap%1.5/.17-tip;
            return u is >0 and <1.6?.3*Lively*Math.Pow(Math.Sin(Math.PI*u/1.6),2):0;
        }
    }

    void Shut(double seconds)=>blink=blinkFor=seconds;
}
