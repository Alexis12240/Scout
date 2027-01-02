namespace Scout.Core;

public enum WindowsKeyDisposition { Pass, Block, Replay }
/// <summary>The Windows key alone, held: it began, it was let go, or another key turned it into a normal shortcut of Windows.</summary>
public enum WindowsHold { None, Started, Released, Broken }
public sealed record WindowsKeyRoute(WindowsKeyDisposition Disposition,int[] Prefix,bool Tap=false,WindowsHold Hold=WindowsHold.None)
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
    bool delivered,used,faulted,holding;
    public bool HasWithheldWinHold=>held.Count>0&&!delivered&&!faulted;
    public bool CanRenew(Func<int,bool> isPressed)=>!held.Concat(other).Concat(new[]{0x5B,0x5C,0x10,0x11,0x12}).Distinct().Any(isPressed);
    public void Reset(){held.Clear();other.Clear();failedKeys.Clear();delivered=used=faulted=holding=false;}
    /// <summary>
    /// A key let go while Windows did not tell (an administrator window or the lock screen in front) is not still down.
    /// Counted as down, it would turn the next tap into a shortcut of Windows, and Start would open instead of Scout.
    /// </summary>
    public void ForgetLost(Func<int,bool> isPressed)
    {
        other.RemoveWhere(key=>!isPressed(key));
        // While it is withheld nobody else sees the key as down: only the one already given to Windows can be asked for.
        if(delivered&&held.Count>0&&!held.Exists(key=>isPressed(key))){held.Clear();delivered=used=faulted=holding=false;}
    }
    /// <summary>The time of a tap has passed and the key is still down, alone. From here its release is not a tap.</summary>
    /// <returns>Whether it counts as held.</returns>
    public bool Hold()
    {
        if(!HasWithheldWinHold||used||holding||held.Count!=1)return false;
        return holding=true;
    }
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
                if(!delivered){delivered=true;return new(WindowsKeyDisposition.Replay,held.ToArray(),Hold:EndHold(WindowsHold.Broken));}
            }
            return WindowsKeyRoute.Pass;
        }
        if(down)
        {
            if(held.Contains(key))return delivered?WindowsKeyRoute.Pass:WindowsKeyRoute.Block;
            if(held.Count==0){used=modifierHeld||other.Count>0;delivered=used;faulted=false;}
            held.Add(key);
            if(delivered)return WindowsKeyRoute.Pass;
            if(held.Count>1){used=delivered=true;return new(WindowsKeyDisposition.Replay,held.ToArray(),Hold:EndHold(WindowsHold.Broken));}
            return WindowsKeyRoute.Block;
        }
        if(!held.Remove(key))return WindowsKeyRoute.Pass;
        bool passed=delivered,tap=held.Count==0&&!used&&!faulted&&!holding;
        var ended=EndHold(WindowsHold.Released);
        if(held.Count==0)delivered=used=faulted=false;
        return passed?WindowsKeyRoute.Pass:new(WindowsKeyDisposition.Block,[],tap,ended);
    }
    WindowsHold EndHold(WindowsHold how){bool was=holding;holding=false;return was?how:WindowsHold.None;}
    public WindowsKeyRoute MouseUsed()
    {
        // Whoever talks with the key held can still use the mouse.
        if(held.Count==0||holding)return WindowsKeyRoute.Pass;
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
