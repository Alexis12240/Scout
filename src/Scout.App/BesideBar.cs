using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
namespace Scout;

/// <summary>Where a small window goes: beside the bar on the side with room, and under it when there is none. A page the
/// user pinned keeps its place, so whatever opens later looks for the next free one.</summary>
internal static class BesideBar
{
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

    /// <summary>The nearest place where all of it is in sight.</summary>
    internal static Point Inside(Point corner,Size size,Rect area)
        =>new(Math.Clamp(corner.X,area.Left,Math.Max(area.Left,area.Right-size.Width)),Math.Clamp(corner.Y,area.Top,Math.Max(area.Top,area.Bottom-size.Height)));

    /// <summary>Windows that only touch do not cover each other.</summary>
    internal static bool Covers(Rect one,Rect other)=>Math.Min(one.Right,other.Right)-Math.Max(one.Left,other.Left)>1&&Math.Min(one.Bottom,other.Bottom)-Math.Max(one.Top,other.Top)>1;
}
