using System;
using System.Threading;
using System.Threading.Tasks;
namespace Scout;
internal sealed class SemanticQuantumYieldException:Scout.Core.MediaQuantumYieldException {}
public partial class MainWindow
{
    async Task WaitForMediaTurn(CancellationToken token,Action? check=null)
    {
        await WaitForIndexTurn(token,check,yieldOnPause:true);
        token.ThrowIfCancellationRequested();
        if(SemanticUi(()=>semanticPaused||semanticSuspended))throw new SemanticQuantumYieldException();
    }
}
