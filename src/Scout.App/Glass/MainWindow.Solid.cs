using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Glass;
namespace Scout;

/// <summary>Turning transparency off or on blends every piece of glass in sight with its solid material, and it can change its
/// mind half way. High contrast is immediate, and so is losing sight of the desktop: the text is protected first.</summary>
public partial class MainWindow
{
    readonly List<GlassVeil> veils=[];
    bool turningSolid,solidArrived,veilsWait;
    DispatcherTimer? veilsTimer;

    /// <summary>True while the glass still has to stay as it is, under what covers it.</summary>
    bool BlendGlass(in GlassLook look,Func<Brush> solid)
    {
        bool chosen=look.Frosted&&!look.Wanted;
        if(solidArrived)return false;
        if(look.Contrast||exiting||!IsVisible||Motion.Level==MotionLevel.None||look.Wanted&&!look.Live)
        {
            DropVeils();
            return false;
        }
        if(turningSolid)
        {
            if(chosen)return true;
            turningSolid=false;
            foreach(var veil in veils.ToArray())veil.Lift();
            veils.Clear();
            return false;
        }
        if(chosen==!glassLive||lastLiquidRefractionSnapshot is not {Unread:false})return false;
        DropVeils();
        var brush=chosen?solid():BarTint.Background;
        foreach(var tint in GlassInSight())
            if(GlassVeil.Over(tint,brush,look.Edge) is {} veil)veils.Add(veil);
        if(veils.Count==0)return false;
        if(chosen)
        {
            turningSolid=true;
            for(int i=0;i<veils.Count;i++)veils[i].Come(i==0?SolidArrived:null);
            return true;
        }
        // The glass is dressed under them, and they go once it has something to show.
        foreach(var veil in veils)veil.Cover();
        veilsWait=true;
        if(veilsTimer is null){veilsTimer=new(){Interval=TimeSpan.FromMilliseconds(150)};veilsTimer.Tick+=(_,_)=>LiftVeils();}
        veilsTimer.Start();
        return false;
    }

    void SolidArrived()
    {
        turningSolid=false;
        if(exiting)return;
        solidArrived=true;
        try{ApplyLiquidRefractionState(force:true);}finally{solidArrived=false;}
        DropVeils();
    }

    void LiftVeils()
    {
        if(!veilsWait)return;
        veilsWait=false;
        veilsTimer?.Stop();
        foreach(var veil in veils.ToArray())veil.Lift();
        veils.Clear();
    }

    void DropVeils()
    {
        turningSolid=veilsWait=false;
        veilsTimer?.Stop();
        foreach(var veil in veils)veil.Drop();
        veils.Clear();
    }

    IEnumerable<Border> GlassInSight()
    {
        yield return BarTint;
        yield return ResultsTint;
        if(NowPlayingStrip is not null)yield return NowPlayingStrip.GlassTint;
        if(widgetsPanel is not null)yield return widgetsPanel.Tint;
        foreach(var page in webWidgets.Values)yield return page.GlassLayer;
        foreach(var notice in new[]{countdownNotice,newsNotice,ownNotice})if(notice is not null)yield return notice.GlassLayer;
        if(timerCapsule is not null)yield return timerCapsule.GlassLayer;
    }
}
