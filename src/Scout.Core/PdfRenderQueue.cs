namespace Scout.Core;

/// <summary>Coalesces viewport requests while allowing only one native render pass at a time.</summary>
public sealed class PdfRenderQueue
{
    long requested;
    bool running;
    readonly object gate=new();
    public void Request() { lock(gate) requested++; }
    public bool TryBegin(out long revision)
    {
        lock(gate) {
        revision=requested;
        if(running)return false;
        running=true;return true; }
    }
    public bool Complete(long revision)
    {
        lock(gate) { running=false;return revision!=requested; }
    }
    public bool IsCurrent(long revision){lock(gate)return revision==requested;}
}
