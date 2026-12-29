using System;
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
