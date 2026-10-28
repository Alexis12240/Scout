namespace Scout.Core;

public sealed record IndexActivitySnapshot(bool Paused,bool Suspended,bool Querying,int ForegroundSearches,bool Debouncing,TimeSpan SinceInput)
{
    public bool CanExecute=>!Paused&&!Suspended&&!Querying&&ForegroundSearches==0&&!Debouncing&&SinceInput>=TimeSpan.FromMilliseconds(350);
    public SemanticSessionMode Mode=>Suspended?SemanticSessionMode.Suspended:Paused?SemanticSessionMode.Paused:Querying?SemanticSessionMode.Waiting:SemanticSessionMode.Active;
}
public static class IndexActivityGate
{
    public static async Task<bool> WaitAsync(Func<IndexActivitySnapshot> capture,CancellationToken token,Action? check=null,bool yieldOnPause=false,Action<IndexActivitySnapshot>? observe=null)
    {
        ArgumentNullException.ThrowIfNull(capture);await ResourceGovernor.Process.WaitAsync(token);
        while(true)
        {
            token.ThrowIfCancellationRequested();var state=capture();observe?.Invoke(state);
            if(state.CanExecute){check?.Invoke();return true;}
            if(yieldOnPause&&(state.Paused||state.Suspended))return false;
            check?.Invoke();await Task.Delay(75,token);
        }
    }
}
