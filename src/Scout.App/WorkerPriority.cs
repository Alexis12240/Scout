using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Scout;

/// <summary>Puts a worker behind the windows of the person, for the processor and for the graphics card. It takes the same
/// share when nobody else wants it; with a frame waiting to be drawn, the frame goes first.</summary>
internal static class WorkerPriority
{
    const int BelowNormal = 1; // D3DKMT_SCHEDULINGPRIORITYCLASS_BELOW_NORMAL

    [DllImport("gdi32.dll", ExactSpelling = true)] static extern int D3DKMTSetProcessSchedulingPriorityClass(IntPtr process, int priority);

    /// <summary>Best effort: without it the worker answers just the same.</summary>
    internal static void Yield(Process process)
    {
        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
            _ = D3DKMTSetProcessSchedulingPriorityClass(process.Handle, BelowNormal);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or EntryPointNotFoundException) { }
    }
}
