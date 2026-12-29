namespace Scout.Core;
public sealed class WinTap
{
    readonly HashSet<int> windows=[];readonly HashSet<int> others=[];bool used;
    public void Reset(){windows.Clear();others.Clear();used=false;}
    public void MouseUsed(){if(windows.Count>0)used=true;}
    public bool Process(int key,bool down,bool modifierHeld=false)
    {
        bool win=key is 0x5B or 0x5C;
        if(down)
        {
            if(win){if(windows.Contains(key))return false;if(windows.Count==0)used=modifierHeld||others.Count>0;else used=true;windows.Add(key);}
            else{others.Add(key);if(windows.Count>0)used=true;}
            return false;
        }
        if(!win){others.Remove(key);return false;}
        if(!windows.Remove(key))return false;return windows.Count==0&&!used;
    }
}
