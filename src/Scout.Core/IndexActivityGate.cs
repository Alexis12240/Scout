namespace Scout.Core;

public sealed record IndexActivitySnapshot(bool Paused,bool Suspended,bool Querying,int ForegroundSearches,bool Debouncing,TimeSpan SinceInput)
{
    public bool CanExecute=>!Paused&&!Suspended&&!Querying&&ForegroundSearches==0&&!Debouncing&&SinceInput>=TimeSpan.FromMilliseconds(350);
    public SemanticSessionMode Mode=>Suspended?SemanticSessionMode.Suspended:Paused?SemanticSessionMode.Paused:Querying?SemanticSessionMode.Waiting:SemanticSessionMode.Active;
}
public static class IndexActivityGate
{
    /// <param name="inference">The turn is an embedding batch: pace it by the inference policy.</param>
    public static async Task<bool> WaitAsync(Func<IndexActivitySnapshot> capture,CancellationToken token,Action? check=null,bool yieldOnPause=false,Action<IndexActivitySnapshot>? observe=null,bool inference=false)
    {
        ArgumentNullException.ThrowIfNull(capture);
        // Before anything that shares the graphics card or the processor with the window: it draws first.
        await ForegroundUse.WaitAsync(token).ConfigureAwait(false);
        await (inference?ResourceGovernor.Process.WaitForInferenceAsync(token):ResourceGovernor.Process.WaitAsync(token));
        while(true)
        {
            token.ThrowIfCancellationRequested();var state=capture();observe?.Invoke(state);
            if(state.CanExecute){check?.Invoke();return true;}
            if(yieldOnPause&&(state.Paused||state.Suspended))return false;
            check?.Invoke();await Task.Delay(75,token);
        }
    }
}
