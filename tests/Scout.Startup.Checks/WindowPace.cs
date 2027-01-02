using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

/// <summary>How evenly the window draws while something happens, and how long its thread was busy without a break.</summary>
internal sealed class WindowPace : IDisposable
{
    readonly DispatcherHooks hooks;
    readonly Dictionary<DispatcherOperation,long> begun=[];
    double busy,longest;string longestAt="";
    readonly List<(double Took,string What)> slow=[];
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
        if(took>15)slow.Add((took,Name(e.Operation)));if(took>longest){longest=took;longestAt=e.Operation.Priority.ToString();}
    }

    static string Name(DispatcherOperation operation)
    {
        var method=(typeof(DispatcherOperation).GetField("_method",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)?.GetValue(operation) as Delegate)?.Method;
        return $"{method?.DeclaringType?.Name}.{method?.Name} {operation.Priority}";
    }

    internal async Task Part(string name,Func<Task> act)
    {
        long begin=0;var counts=new Scout.FrameLog.Tally();long last=0;double stumble=0,stumbleAt=0;int moving=0;busy=0;longest=0;slow.Clear();longestAt="";
        void OnFrame(object? s,EventArgs e){long now=Stopwatch.GetTimestamp();if(last!=0&&Application.Current.Windows.OfType<Scout.MainWindow>().Any(shown=>shown.IslandsInMotion)){moving++;double gap=Stopwatch.GetElapsedTime(last,now).TotalMilliseconds;if(gap>stumble){stumble=gap;stumbleAt=Stopwatch.GetElapsedTime(begin,now).TotalMilliseconds;}}if(last!=0)counts.Add(name,Scout.FrameLoad.None,Stopwatch.GetElapsedTime(last,now).TotalMilliseconds);last=now;}
        double from=(DateTime.Now-Process.GetCurrentProcess().StartTime).TotalMilliseconds;
        begin=Stopwatch.GetTimestamp();CompositionTarget.Rendering+=OnFrame;
        var watch=Stopwatch.StartNew();
        try{await act();}finally{CompositionTarget.Rendering-=OnFrame;}
        var line=counts.Worst(1).FirstOrDefault();
        Console.WriteLine($"INFO smooth {name}: {watch.ElapsedMilliseconds} ms, {line.Frames} frames, {line.Late} late, worst {line.WorstMs:F0} ms; window thread {100*busy/watch.Elapsed.TotalMilliseconds:F0} %, longest {longest:F0} ms ({longestAt}); moving {moving} frames, worst {stumble:F0} ms after {stumbleAt:F0}; at {from:F0}");
        if(slow.Count>0)Console.WriteLine($"INFO slow {name}: "+string.Join("; ",slow.OrderByDescending(one=>one.Took).Take(6).Select(one=>$"{one.Took:F0} {one.What}")));
    }
    public void Dispose(){hooks.OperationStarted-=Started;hooks.OperationCompleted-=Ended;}
}
