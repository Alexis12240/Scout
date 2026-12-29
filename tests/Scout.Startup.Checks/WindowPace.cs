using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Threading;

/// <summary>How evenly the window draws while something happens, and how long its thread was busy without a break.</summary>
internal sealed class WindowPace : IDisposable
{
    readonly DispatcherHooks hooks;
    readonly Dictionary<DispatcherOperation,long> begun=[];
    double busy,longest;string longestAt="";
    internal double Longest=>longest;

    internal WindowPace(Dispatcher dispatcher)
    {
        hooks=dispatcher.Hooks;hooks.OperationStarted+=Started;hooks.OperationCompleted+=Ended;
    }
    void Started(object? s,DispatcherHookEventArgs e)=>begun[e.Operation]=Stopwatch.GetTimestamp();
    void Ended(object? s,DispatcherHookEventArgs e)
    {
        if(!begun.Remove(e.Operation,out long at))return;
        double took=Stopwatch.GetElapsedTime(at).TotalMilliseconds;busy+=took;
        if(took>longest){longest=took;longestAt=e.Operation.Priority.ToString();}
    }

    internal async Task Part(string name,Func<Task> act)
    {
        var counts=new Scout.FrameLog.Tally();long last=0;busy=0;longest=0;longestAt="";
        void OnFrame(object? s,EventArgs e){long now=Stopwatch.GetTimestamp();if(last!=0)counts.Add(name,Scout.FrameLoad.None,Stopwatch.GetElapsedTime(last,now).TotalMilliseconds);last=now;}
        double from=(DateTime.Now-Process.GetCurrentProcess().StartTime).TotalMilliseconds;
        CompositionTarget.Rendering+=OnFrame;
        var watch=Stopwatch.StartNew();
        try{await act();}finally{CompositionTarget.Rendering-=OnFrame;}
        var line=counts.Worst(1).FirstOrDefault();
        Console.WriteLine($"INFO smooth {name}: {watch.ElapsedMilliseconds} ms, {line.Frames} frames, {line.Late} late, worst {line.WorstMs:F0} ms; window thread {100*busy/watch.Elapsed.TotalMilliseconds:F0} %, longest {longest:F0} ms ({longestAt}); at {from:F0}");
    }
    public void Dispose(){hooks.OperationStarted-=Started;hooks.OperationCompleted-=Ended;}
}
