namespace Scout.Core;

/// <summary>Coalesces viewport requests while allowing only one native render pass at a time.</summary>
public sealed class PdfRenderQueue
{
    long requested;
    bool running;
    public void Request() => requested++;
    public bool TryBegin(out long revision)
    {
        revision=requested;
        if(running)return false;
        running=true;return true;
    }
    public bool Complete(long revision)
    {
        running=false;return revision!=requested;
    }
    public bool IsCurrent(long revision)=>revision==requested;
}
