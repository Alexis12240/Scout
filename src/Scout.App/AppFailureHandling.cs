using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Scout;

public partial class App
{
    readonly DispatcherFailureGate dispatcherFailures = new();

    // Installed only for the launcher process: worker modes return before this.
    void InstallFailureHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
    }

    void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        bool keepAlive = !DispatcherFailurePolicy.MustTerminate(e.Exception)
            && dispatcherFailures.Allow(DateTime.UtcNow);
        if (!keepAlive)
        {
            // Let it propagate: the domain handler records it synchronously.
            return;
        }
        // A failed timer tick or event handler must not close the launcher.
        e.Handled = true;
        FailureLog.Record(e.Exception, "dispatcher");
    }

    static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        FailureLog.Record(e.Exception, "unobserved-task");
        e.SetObserved();
    }

    static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception error)
        {
            FailureLog.RecordNow(error, "unhandled", e.IsTerminating);
        }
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
