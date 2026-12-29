using System;
using Scout.Core;
namespace Scout;

/// <summary>Apart from the rest, which the keyboard program also uses and has no screens.</summary>
internal static partial class Native
{
    /// <summary>To the next screen, in the same part of it. A maximized window stays maximized there.</summary>
    internal static bool MoveToOtherScreen(WindowTarget target)
    {
        if(!ValidExternal(target))return false;
        var screens=System.Windows.Forms.Screen.AllScreens;
        if(screens.Length<2)return false;
        int here=Array.FindIndex(screens,screen=>screen.DeviceName==System.Windows.Forms.Screen.FromHandle(target.Handle).DeviceName);
        static WindowWorkRect Work(System.Windows.Forms.Screen screen)=>new(screen.WorkingArea.Left,screen.WorkingArea.Top,screen.WorkingArea.Right,screen.WorkingArea.Bottom);
        WindowWorkRect from=Work(screens[Math.Max(0,here)]),to=Work(screens[(here+1)%screens.Length]);
        bool whole=IsZoomed(target.Handle);
        // Restoring has to be over before it is measured.
        if((whole||IsIconic(target.Handle))&&!ShowWindow(target.Handle,SwRestore)&&!IsWindowVisible(target.Handle))return false;
        if(!GetWindowRect(target.Handle,out var at))return false;
        var place=WindowLayoutMath.ComputeMove(new(at.Left,at.Top,at.Right,at.Bottom),from,to);
        if(!SetWindowPos(target.Handle,IntPtr.Zero,place.X,place.Y,place.Width,place.Height,SwpNoZOrder))return false;
        if(whole)ShowWindow(target.Handle,SwMaximize);
        SetForegroundWindow(target.Handle);
        return true;
    }
}
