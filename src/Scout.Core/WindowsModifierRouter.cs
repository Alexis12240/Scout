namespace Scout.Core;

public enum WindowsKeyDisposition { Pass, Block, Replay }
public sealed record WindowsKeyRoute(WindowsKeyDisposition Disposition,int[] Prefix,bool Tap=false)
{
    public static WindowsKeyRoute Pass {get;}=new(WindowsKeyDisposition.Pass,[]);
    public static WindowsKeyRoute Block {get;}=new(WindowsKeyDisposition.Block,[]);
}

// A dual-role modifier: a tap never delivers Win-down to the shell. On a chord
// the caller submits the withheld prefix and current event in one ordered batch.
public sealed class WindowsModifierRouter
{
    readonly List<int> held=[];
    readonly HashSet<int> other=[];
    readonly HashSet<int> failedKeys=[];
    bool delivered,used,faulted;
    public bool HasWithheldWinHold=>held.Count>0&&!delivered&&!faulted;
    public bool CanRenew(Func<int,bool> isPressed)=>!held.Concat(other).Concat(new[]{0x5B,0x5C,0x10,0x11,0x12}).Distinct().Any(isPressed);
    public void Reset(){held.Clear();other.Clear();failedKeys.Clear();delivered=used=faulted=false;}
    public WindowsKeyRoute Process(int key,bool down,bool modifierHeld=false)
    {
        bool win=key is 0x5B or 0x5C;
        if(!win)
        {
            if(down)other.Add(key);else other.Remove(key);
            if(failedKeys.Contains(key)){if(!down)failedKeys.Remove(key);return WindowsKeyRoute.Block;}
            if(down&&held.Count>0)
            {
                used=true;
                if(faulted){failedKeys.Add(key);return WindowsKeyRoute.Block;}
                if(!delivered){delivered=true;return new(WindowsKeyDisposition.Replay,held.ToArray());}
            }
            return WindowsKeyRoute.Pass;
        }
        if(down)
        {
            if(held.Contains(key))return delivered?WindowsKeyRoute.Pass:WindowsKeyRoute.Block;
            if(held.Count==0){used=modifierHeld||other.Count>0;delivered=used;faulted=false;}
            held.Add(key);
            if(delivered)return WindowsKeyRoute.Pass;
            if(held.Count>1){used=delivered=true;return new(WindowsKeyDisposition.Replay,held.ToArray());}
            return WindowsKeyRoute.Block;
        }
        if(!held.Remove(key))return WindowsKeyRoute.Pass;
        bool passed=delivered,tap=held.Count==0&&!used&&!faulted;
        if(held.Count==0)delivered=used=faulted=false;
        return passed?WindowsKeyRoute.Pass:new(WindowsKeyDisposition.Block,[],tap);
    }
    public WindowsKeyRoute MouseUsed()
    {
        if(held.Count==0)return WindowsKeyRoute.Pass;
        used=true;if(faulted)return WindowsKeyRoute.Block;
        if(delivered)return WindowsKeyRoute.Pass;
        delivered=true;return new(WindowsKeyDisposition.Replay,held.ToArray());
    }
    // A failed batch must not turn the intended shortcut into ordinary typing.
    public void ReplayFailed(int? currentKey=null)
    {
        delivered=false;used=faulted=true;if(currentKey is int key&&key is not (0x5B or 0x5C))failedKeys.Add(key);
    }
}
