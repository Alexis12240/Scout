using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
namespace Scout;

/// <summary>Where a small window goes: beside the bar on the side with room, and under it when there is none. A page the
/// user pinned keeps its place, so whatever opens later looks for the next free one.</summary>
internal static class BesideBar
{
    /// <summary>Of its height, what a page needs to be of use.</summary>
    const double LeastShare=0.75;

    /// <summary>Only at the sides of the bar, where nothing else is; null without room.</summary>
    internal static Point? Side(Rect bar,Size size,Rect area,double gap,IReadOnlyCollection<Rect> taken)
    {
        var (corner,_)=Place(bar,size,area,gap,taken);
        var at=new Rect(corner,size);
        return at.Left>=bar.Right||at.Right<=bar.Left?taken.Any(other=>Covers(at,other))?null:corner:null;
    }

    /// <summary>All in the same measure. FromRight tells that it grows from its right edge.</summary>
    /// <param name="taken">What is already there and does not move.</param>
    internal static (Point Corner,bool FromRight) Place(Rect bar,Size size,Rect area,double gap,IReadOnlyCollection<Rect> taken)
    {
        double below=bar.Bottom+gap;
        (Point Corner,bool FromRight)[] places=
        [
            (new(bar.Right+gap,bar.Top),false),
            (new(bar.Left-gap-size.Width,bar.Top),true),
            (new(bar.Right-size.Width,below),true),
            (new(bar.Left,below),false)
        ];
        var fit=places.Select(place=>(At:Inside(place.Corner,size,area),place.FromRight,Fits:place.Corner.X>=area.Left&&place.Corner.X+size.Width<=area.Right)).ToArray();
        foreach(var (at,fromRight,fits) in fit)
            if(fits&&!taken.Any(other=>Covers(new Rect(at,size),other)))return (at,fromRight);
        // Nothing is free: where it would go with nothing pinned.
        var usual=fit.Take(2).FirstOrDefault(place=>place.Fits,fit[2]);
        return (usual.At,usual.FromRight);
    }

    /// <summary>What opens from another glass stays where that one was: it widens to both sides, and goes down only what it needs to
    /// leave the bar in sight. With a little less room than it asks for, it is shorter instead of covering the bar.</summary>
    /// <param name="from">The glass it comes from.</param>
    internal static (Point Corner,bool FromRight,Size Size) InPlace(Rect from,Rect bar,Size size,Rect area,double gap,IReadOnlyCollection<Rect> taken)
    {
        var usual=Place(bar,size,area,gap,taken);
        var there=new Rect(usual.Corner,size);
        // It fits beside the bar, with the same corner as the other.
        if(Covers(there,from)&&(there.Left>=bar.Right||there.Right<=bar.Left))return (usual.Corner,usual.FromRight,size);
        double middle=from.X+from.Width/2;
        // As far from the edge of the screen as from the bar, unless the other glass was already closer.
        double first=Math.Min(area.Left+gap,Math.Max(area.Left,from.Left)),last=Math.Max(area.Right-gap,Math.Min(area.Right,from.Right))-size.Width;
        double left=last<first?middle-size.Width/2:Math.Clamp(middle-size.Width/2,first,last),top=from.Y;
        if(left<bar.Right&&left+size.Width>bar.Left&&top<bar.Bottom+gap&&top+size.Height>bar.Top-gap)
        {
            double below=area.Bottom-bar.Bottom-gap,above=bar.Top-gap-area.Top;
            bool goesUp=below<size.Height&&above>below;
            double room=goesUp?above:below;
            if(room>=size.Height*LeastShare)size=new(size.Width,Math.Min(size.Height,room));
            top=goesUp?bar.Top-gap-size.Height:bar.Bottom+gap;
        }
        var at=new Rect(Inside(new(left,top),size,area),size);
        bool free=!taken.Any(other=>Covers(at,other)),clear=!Covers(at,bar);
        // Without room for it there, the usual place only if that one is better.
        if(!free||!clear&&!Covers(there,bar))return (usual.Corner,usual.FromRight,there.Size);
        return (at.TopLeft,middle<bar.X+bar.Width/2,size);
    }

    /// <summary>The nearest place where all of it is in sight.</summary>
    internal static Point Inside(Point corner,Size size,Rect area)
        =>new(Math.Clamp(corner.X,area.Left,Math.Max(area.Left,area.Right-size.Width)),Math.Clamp(corner.Y,area.Top,Math.Max(area.Top,area.Bottom-size.Height)));

    /// <summary>Windows that only touch do not cover each other.</summary>
    internal static bool Covers(Rect one,Rect other)=>Math.Min(one.Right,other.Right)-Math.Max(one.Left,other.Left)>1&&Math.Min(one.Bottom,other.Bottom)-Math.Max(one.Top,other.Top)>1;
}
