using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Scout;

/// <summary>The handler of the application only covers the window. An exception in any other thread with messages of its own
/// would close Scout.</summary>
internal static class SecondaryDispatcher
{
    internal static void KeepScoutOpen(this Dispatcher dispatcher, string origin)
    {
        var failures = new DispatcherFailureGate();
        dispatcher.UnhandledException += (_, e) =>
        {
            if (DispatcherFailurePolicy.MustTerminate(e.Exception))
            {
                return;
            }
            e.Handled = true;
            FailureLog.Record(e.Exception, origin);
            if (!failures.Allow(DateTime.UtcNow))
            {
                // It only fails: what this thread does is lost, and Scout goes on.
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
            }
        };
    }
}

/// <summary>Decides which dispatcher failures leave the process unusable.</summary>
internal static class DispatcherFailurePolicy
{
    // MIL/UCE facility: the WPF render thread failed and the window cannot recover.
    const int CompositionFacilityMask = unchecked((int)0xFFFF0000);
    const int CompositionFacility = unchecked((int)0x88980000);

    internal static bool MustTerminate(Exception error)
    {
        var root = Unwrap(error);
        return root is OutOfMemoryException
            or AccessViolationException
            or SEHException
            or InvalidProgramException
            || (root.HResult & CompositionFacilityMask) == CompositionFacility;
    }

    static Exception Unwrap(Exception error)
    {
        var current = error;
        while (current.InnerException is { } inner
            && current is TargetInvocationException or AggregateException)
        {
            current = inner;
        }
        return current;
    }
}

/// <summary>
/// Stops absorbing dispatcher failures when they repeat in a tight burst, e.g.
/// a layout pass that throws every frame. Continuing would only spin the UI.
/// </summary>
internal sealed class DispatcherFailureGate
{
    internal const int BurstLimit = 30;
    internal static readonly TimeSpan BurstWindow = TimeSpan.FromSeconds(10);

    DateTime windowStart = DateTime.MinValue;
    int countInWindow;

    internal bool Allow(DateTime now)
    {
        if (now - windowStart > BurstWindow)
        {
            windowStart = now;
            countInWindow = 0;
        }
        countInWindow++;
        return countInWindow <= BurstLimit;
    }
}
