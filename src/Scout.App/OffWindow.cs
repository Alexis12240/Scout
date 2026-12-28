using System;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
namespace Scout;

/// <summary>Runs what can wait for another program, for a network folder or for a prompt of Windows on a thread of its own.
/// The window thread only draws and answers: while it waits, Scout looks frozen.</summary>
internal static class OffWindow
{
    internal static Task Run(Action work)=>Run(()=>{work();return true;});

    /// <summary>The shell and the clipboard ask for an STA thread, which the shared pool does not have.</summary>
    internal static Task<T> Run<T>(Func<T> work)
    {
        var done=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>
        {
            try{done.SetResult(work());}
            catch(Exception error){done.SetException(error);}
            // WPF keeps what it opened for this thread until its dispatcher ends.
            finally{Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown();}
        }){IsBackground=true,Name="Scout off window"};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    /// <summary>Opens a page or a folder without leaving. <paramref name="failed"/> runs on the thread that asked.</summary>
    internal static async void OpenAside(Action open,string origin,Action? failed=null)
    {
        try{await Run(open);}
        catch(Exception error) when(error is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            FailureLog.RecordTolerated(error,origin);
            failed?.Invoke();
        }
    }
}
