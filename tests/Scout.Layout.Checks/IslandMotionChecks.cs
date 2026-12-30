using System.Windows;
using Scout.Glass;

/// <summary>The islands must leave each other as one liquid: attached, then stretched, then broken; without a jump.</summary>
internal static class IslandMotionChecks
{
    public static void Run()
    {
        var playerRest=new Rect(160,82,410,64);
        var panelRest=new Rect(0,82,730,480);
        Check("player",t=>LiquidIslandMotion.Player(t,playerRest),playerRest);
        Check("results",t=>LiquidIslandMotion.Panel(t,panelRest,730),panelRest);
        CheckReturn("player",(t,c)=>LiquidIslandMotion.Player(t,playerRest,c),playerRest);
        CheckReturn("results",(t,c)=>LiquidIslandMotion.Panel(t,panelRest,730,c),panelRest);
        CheckCapsule();
        Console.WriteLine("PASS islands: joined until the break, neck thins steadily, one break, continuous in both directions, stretch within the reserved room.");
    }

    /// <summary>The bar opens out of a capsule and closes into it, always centred, inside the window and with time to be seen.</summary>
    static void CheckCapsule()
    {
        var bar=new Size(710,74);
        Require(CapsuleMotion.Box(0,bar)==new Rect(318,0,74,74)&&CapsuleMotion.Box(1,bar)==new Rect(0,0,710,74),"capsule: from as wide as it is tall to the whole bar");
        double before=0;bool full=false;
        for(int i=1;i<=1000;i++)
        {
            double open=CapsuleMotion.Open.At(i*0.001);var box=CapsuleMotion.Box(open,bar);
            Require(Math.Abs(box.X+box.Width/2-355)<1e-9&&box.X>-10,"capsule: centred, and its bounce stays inside the window");
            Require(Math.Abs(open-before)<0.02,"capsule: opens without a jump");before=open;
            if(i==200)full=CapsuleMotion.Content(open)>0.9;
        }
        Require(full,"capsule: the text is there after 200 ms");
        foreach(bool swallows in new[]{false,true})
        {
            double end=CapsuleMotion.LeaveSeconds(swallows),hold=swallows?CapsuleMotion.SwallowHold:0;
            Require(end<=0.30&&CapsuleMotion.LeaveOpacity(end,swallows)==0&&CapsuleMotion.LeaveOpacity(end-0.1,swallows)==1,"capsule: whole until it is small, and gone in time");
            double left=1-CapsuleMotion.Close.At(end-0.05-hold);
            Require(CapsuleMotion.Box(left,bar).Width<bar.Width*0.35,"capsule: it is already small when it fades");
        }
        Require(CapsuleMotion.SwallowSeconds<CapsuleMotion.LeaveSeconds(true)-0.05,"capsule: the drop is inside before the bar goes");
    }

    static void Check(string name,Func<double,IslandPose> pose,Rect rest)
    {
        const int steps=2000;
        double upper=rest.Top-LiquidIslandMotion.Gap;
        var last=pose(1.0/steps);double lastJoined=double.MaxValue;double openWhileJoined=0;
        for(int i=2;i<=steps;i++)
        {
            double t=(double)i/steps;var now=pose(t);
            double step=Math.Max(Math.Max(Math.Abs(now.Box.Top-last.Box.Top),Math.Abs(now.Box.Bottom-last.Box.Bottom)),Math.Abs(now.Box.Width-last.Box.Width));
            Require(step<rest.Height*0.02+1.0,$"{name}: jump of {step:F1} at {t:F3}");
            double joined=LiquidIslandMotion.JoinedWidth(now,upper);
            if(t<LiquidIslandMotion.Break-0.01)Require(joined>0,$"{name}: separated too early at {t:F3}");
            if(t>LiquidIslandMotion.Break+0.01)Require(joined==0,$"{name}: still joined at {t:F3}");
            if(now.Box.Top>upper)
            {
                Require(joined<=lastJoined+0.001,$"{name}: neck widens at {t:F3}");
                lastJoined=joined;
                if(joined>0)openWhileJoined=t*1.0;
            }
            Require(now.Box.Bottom<=rest.Bottom+LiquidIslandMotion.Headroom,$"{name}: leaves the reserved room at {t:F3}");
            last=now;
        }
        Require(openWhileJoined-LiquidIslandMotion.Detach>0.3,$"{name}: the stretched neck is too brief to be seen");
        Require(pose(1).Box==rest&&pose(1).Content==1&&!pose(1).Neck.Active&&!pose(0).Visible,$"{name}: rest states");
        Require(Math.Abs(last.Box.Top-rest.Top)<0.2,$"{name}: does not land at rest");
    }

    /// <summary>Returning goes only one way: no hop outwards before merging, and the liquid only widens once it touches.</summary>
    static void CheckReturn(string name,Func<double,double,IslandPose> pose,Rect rest)
    {
        const int steps=2000;
        double upper=rest.Top-LiquidIslandMotion.Gap;
        var last=pose(1,1);double joinedBefore=0;
        for(int i=steps-1;i>0;i--)
        {
            double t=(double)i/steps;var now=pose(t,1);
            Require(now.Box.Top<=last.Box.Top+1e-6&&now.Box.Bottom<=last.Box.Bottom+1e-6,$"{name}: hops away while returning at {t:F3}");
            Require(last.Box.Top-now.Box.Top<1&&last.Box.Bottom-now.Box.Bottom<rest.Height*0.02+1,$"{name}: jump while returning at {t:F3}");
            if(now.Box.Top>upper)
            {
                double joined=LiquidIslandMotion.JoinedWidth(now,upper);
                Require(joined>=joinedBefore-1e-6,$"{name}: neck thins while returning at {t:F3}");
                joinedBefore=joined;
            }
            last=now;
        }
        Require(last.Box.Bottom<=upper+0.5,$"{name}: does not end inside the island above");
        // A change of mind blends the two shapes: no step may be larger than the blend itself allows.
        for(double t=0.05;t<1;t+=0.05)for(double c=0;c<1;c+=0.02)
            Require(Math.Abs(pose(t,c+0.02).Box.Top-pose(t,c).Box.Top)<1.5,$"{name}: changing direction jumps at {t:F2}");
    }

    static void Require(bool condition,string message){if(!condition)throw new Exception(message);}
}
