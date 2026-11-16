using System;
using System.Collections.Generic;
using System.Threading;
namespace Scout.Shell;
// The key is owned by this receiver before any input is emitted. Only a real
// bare-Win request creates a ticket; unrelated/private-key messages do nothing.
internal sealed class ScoutRegisteredShortcut:IDisposable
{
    sealed class Ticket(int tick){internal readonly int Tick=tick;internal int Cancelled;}
    readonly object gate=new();readonly Queue<Ticket> pending=new();
    readonly IntPtr receiver;readonly int id;readonly Action<int> received;readonly Func<ushort,uint> emit;
    int stopped;
    internal ushort Key {get;}
    internal int Pending {get{lock(gate){int count=0;foreach(var ticket in pending)if(Volatile.Read(ref ticket.Cancelled)==0)count++;return count;}}}
    internal ScoutRegisteredShortcut(IntPtr receiver,int id,Action<int> received,Func<ushort,uint>? emit=null)
    {
        this.receiver=receiver;this.id=id;this.received=received;this.emit=emit??Native.SendRegisteredShortcut;
        for(ushort key=0x87;key>=0x7c;key--)if(Native.RegisterHotKey(receiver,id,0x4000,key)){Key=key;break;}
        if(Key==0)throw new InvalidOperationException("Windows no permitio reservar el canal del atajo de Scout. Usa el atajo alternativo.");
    }
    internal void Dispatch()
    {
        Ticket ticket=new(Environment.TickCount&0xFFFFFF);
        lock(gate)
        {
            if(stopped!=0)return;
            while(pending.TryPeek(out var first)&&Volatile.Read(ref first.Cancelled)!=0)pending.Dequeue();
            if(pending.Count>=32)throw new InvalidOperationException("El canal del atajo de Scout esta ocupado.");
            pending.Enqueue(ticket);
        }
        uint accepted;
        try{accepted=emit(Key);}catch{Volatile.Write(ref ticket.Cancelled,1);throw;}
        if(accepted==0)Volatile.Write(ref ticket.Cancelled,1);
        if(accepted!=2)throw new InvalidOperationException("Windows no acepto el canal del atajo de Scout.");
    }
    internal bool Receive(int message,IntPtr wParam,IntPtr lParam)
    {
        if(message!=0x0312||wParam.ToInt64()!=id||((lParam.ToInt64()>>16)&0xffff)!=Key)return false;
        Ticket? selected=null;
        lock(gate)
        {
            if(stopped!=0)return true;
            while(pending.TryDequeue(out var ticket))if(Volatile.Read(ref ticket.Cancelled)==0){selected=ticket;break;}
        }
        // Run on the registered window's native hotkey handler, where Windows
        // grants foreground activation. Never invoke the callback under a lock.
        if(selected is not null)received(selected.Tick);
        return true;
    }
    public void Dispose()
    {
        lock(gate){if(stopped!=0)return;stopped=1;pending.Clear();}
        Native.UnregisterHotKey(receiver,id);
    }
}
