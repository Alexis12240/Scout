using System;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;
public partial class MainWindow
{
    // These adapters marshal only UI ownership. Physical execution stays awaited
    // on a worker, including its synchronous prefix and every durable checkpoint.
    void SemanticUi(Action action){if(Dispatcher.CheckAccess())action();else Dispatcher.Invoke(action);}
    T SemanticUi<T>(Func<T> read)=>Dispatcher.CheckAccess()?read():Dispatcher.Invoke(read);
    Task SemanticUiAsync(Func<Task> action)=>Dispatcher.CheckAccess()?action():Dispatcher.InvokeAsync(action).Task.Unwrap();
    Task<T> SemanticUiAsync<T>(Func<Task<T>> action)=>Dispatcher.CheckAccess()?action():Dispatcher.InvokeAsync(action).Task.Unwrap();
    internal static Task<DurableWorkGraph> OpenSemanticGraphAsync(string path,CancellationToken token)=>Task.Run(()=>new DurableWorkGraph(path),token);
    internal static Task<TextUnitOutcome> ExecuteTextUnitAsync(TextUnitExecutor executor,WorkDispatch selected,bool continuing,SemanticDocumentOptions options,SemanticDocumentHost host,CancellationToken token)
        =>Task.Run(()=>executor.RunAsync(selected,continuing,options,host,token),token);
}
