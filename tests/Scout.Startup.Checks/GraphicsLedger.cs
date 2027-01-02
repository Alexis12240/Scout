using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

/// <summary>Counts what WPF asks the graphics card for and what it gives back. It has to be in place before the first window.</summary>
internal static unsafe class GraphicsLedger
{
    internal sealed record Piece(string Kind,uint Width,uint Height,uint Usage,long Bytes);
    static readonly ConcurrentDictionary<IntPtr,Piece> alive=[];
    static readonly ConcurrentDictionary<IntPtr,IntPtr> givesBack=[];
    static readonly ConcurrentDictionary<IntPtr,byte> devices=[];
    static delegate* unmanaged[Stdcall]<IntPtr,uint,uint,IntPtr,uint,IntPtr,IntPtr*,int> createDevice;
    static delegate* unmanaged[Stdcall]<IntPtr,uint,uint,IntPtr,uint,IntPtr,IntPtr,IntPtr*,int> createDeviceEx;
    static delegate* unmanaged[Stdcall]<IntPtr,uint,uint,uint,uint,uint,uint,IntPtr*,IntPtr,int> createTexture;
    static delegate* unmanaged[Stdcall]<IntPtr,uint,uint,uint,uint,uint,int,IntPtr*,IntPtr,int> createTarget;
    static delegate* unmanaged[Stdcall]<IntPtr,uint*,IntPtr*,int> createChain;
    static delegate* unmanaged[Stdcall]<IntPtr,IntPtr,IntPtr,IntPtr,IntPtr,uint,int> present;
    static long made,madeBytes,peak,total,shown;
    /// <summary>Frames that reached the screen.</summary>
    internal static long Shown=>Interlocked.Read(ref shown);
    static readonly ConcurrentDictionary<(string,uint,uint),int> sizes=[];

    internal static long Made=>Interlocked.Read(ref made);
    internal static double MadeMb=>Interlocked.Read(ref madeBytes)/1048576.0;
    internal static double AliveMb=>Interlocked.Read(ref total)/1048576.0;
    internal static double PeakMb=>Interlocked.Read(ref peak)/1048576.0;
    internal static int Devices=>devices.Count;
    internal static int Sizes=>sizes.Count;
    internal static void Restart(){Interlocked.Exchange(ref made,0);Interlocked.Exchange(ref madeBytes,0);Interlocked.Exchange(ref peak,Interlocked.Read(ref total));sizes.Clear();}
    internal static string Largest(int count)=>string.Join(", ",alive.Values.GroupBy(one=>(one.Kind,one.Width,one.Height,one.Usage)).OrderByDescending(all=>all.Sum(one=>one.Bytes)).Take(count).Select(all=>$"{all.Count()}x {all.Key.Kind} {all.Key.Width}x{all.Key.Height} u{all.Key.Usage:x}"));

    internal static void Open()
    {
        if(Direct3DCreate9Ex(32,out IntPtr api)<0)throw new InvalidOperationException("no Direct3D 9");
        var table=*(IntPtr**)api;
        createDevice=(delegate* unmanaged[Stdcall]<IntPtr,uint,uint,IntPtr,uint,IntPtr,IntPtr*,int>)Put(table+16,(IntPtr)(delegate* unmanaged[Stdcall]<IntPtr,uint,uint,IntPtr,uint,IntPtr,IntPtr*,int>)&OnDevice);
        createDeviceEx=(delegate* unmanaged[Stdcall]<IntPtr,uint,uint,IntPtr,uint,IntPtr,IntPtr,IntPtr*,int>)Put(table+20,(IntPtr)(delegate* unmanaged[Stdcall]<IntPtr,uint,uint,IntPtr,uint,IntPtr,IntPtr,IntPtr*,int>)&OnDeviceEx);
    }

    static IntPtr Put(IntPtr* slot,IntPtr with)
    {
        VirtualProtect((IntPtr)slot,(nuint)sizeof(IntPtr),0x40,out uint was);
        var before=*slot;*slot=with;
        VirtualProtect((IntPtr)slot,(nuint)sizeof(IntPtr),was,out _);
        return before;
    }

    static void Watch(IntPtr device)
    {
        devices.TryAdd(device,0);
        var table=*(IntPtr**)device;
        lock(sizes)
        {
            var mine=(IntPtr)(delegate* unmanaged[Stdcall]<IntPtr,uint,uint,uint,uint,uint,uint,IntPtr*,IntPtr,int>)&OnTexture;
            if(table[23]==mine)return;
            createTexture=(delegate* unmanaged[Stdcall]<IntPtr,uint,uint,uint,uint,uint,uint,IntPtr*,IntPtr,int>)Put(table+23,mine);
            createTarget=(delegate* unmanaged[Stdcall]<IntPtr,uint,uint,uint,uint,uint,int,IntPtr*,IntPtr,int>)Put(table+28,(IntPtr)(delegate* unmanaged[Stdcall]<IntPtr,uint,uint,uint,uint,uint,int,IntPtr*,IntPtr,int>)&OnTarget);
            createChain=(delegate* unmanaged[Stdcall]<IntPtr,uint*,IntPtr*,int>)Put(table+13,(IntPtr)(delegate* unmanaged[Stdcall]<IntPtr,uint*,IntPtr*,int>)&OnChain);
        }
    }

    static void Note(IntPtr thing,string kind,uint width,uint height,uint usage,long bytes)
    {
        IntPtr real=thing;
        var table=*(IntPtr**)thing;
        // Its last hold may be let go of through a part of it, so what is counted is a mark that goes with it. A window is not marked.
        if(kind!="window")
        {
            var mark=(IntPtr*)NativeMemory.Alloc((nuint)(sizeof(IntPtr)*2));mark[0]=(IntPtr)marks;mark[1]=1;
            thing=(IntPtr)mark;
        }
        else lock(sizes)
            if(!givesBack.ContainsKey((IntPtr)table))
            {
                givesBack[(IntPtr)table]=table[2];
                Put(table+2,(IntPtr)(delegate* unmanaged[Stdcall]<IntPtr,uint>)&OnRelease);
            }
        if(alive.TryRemove(thing,out var gone))Interlocked.Add(ref total,-gone.Bytes);
        alive[thing]=new(kind,width,height,usage,bytes);
        long now=Interlocked.Add(ref total,bytes);if(now>Interlocked.Read(ref peak))Interlocked.Exchange(ref peak,now);
        Interlocked.Increment(ref made);Interlocked.Add(ref madeBytes,bytes);sizes.AddOrUpdate((kind,width,height),1,(_,n)=>n+1);
        if(real==thing)return;
        var name=mine;
        ((delegate* unmanaged[Stdcall]<IntPtr,Guid*,IntPtr,uint,uint,int>)(*(IntPtr**)real)[4])(real,&name,thing,(uint)sizeof(IntPtr),1);
        // From here on only the texture holds it.
        ((delegate* unmanaged[Stdcall]<IntPtr,uint>)marks[2])(thing);
    }

    static readonly IntPtr* marks=Marks();
    static readonly Guid mine=new("5b0e6a0f-6f0d-4d5e-9d0a-3a1b7c2f8e11");
    static IntPtr* Marks()
    {
        var table=(IntPtr*)NativeMemory.Alloc((nuint)(sizeof(IntPtr)*3));
        table[0]=(IntPtr)(delegate* unmanaged[Stdcall]<IntPtr,Guid*,IntPtr*,int>)&MarkAsked;
        table[1]=(IntPtr)(delegate* unmanaged[Stdcall]<IntPtr,uint>)&MarkHeld;
        table[2]=(IntPtr)(delegate* unmanaged[Stdcall]<IntPtr,uint>)&MarkLeft;
        return table;
    }
    [UnmanagedCallersOnly(CallConvs=[typeof(CallConvStdcall)])]
    static int MarkAsked(IntPtr self,Guid* what,IntPtr* answer){*answer=IntPtr.Zero;return unchecked((int)0x80004002);}
    [UnmanagedCallersOnly(CallConvs=[typeof(CallConvStdcall)])]
    static uint MarkHeld(IntPtr self)=>(uint)Interlocked.Increment(ref ((long*)self)[1]);
    [UnmanagedCallersOnly(CallConvs=[typeof(CallConvStdcall)])]
    static uint MarkLeft(IntPtr self)
    {
        long left=Interlocked.Decrement(ref ((long*)self)[1]);
        if(left==0){if(alive.TryRemove(self,out var gone))Interlocked.Add(ref total,-gone.Bytes);NativeMemory.Free((void*)self);}
        return (uint)left;
    }

    [UnmanagedCallersOnly(CallConvs=[typeof(CallConvStdcall)])]
    static int OnDevice(IntPtr self,uint adapter,uint type,IntPtr window,uint flags,IntPtr how,IntPtr* device)
    {
        int result=createDevice(self,adapter,type,window,flags,how,device);if(result>=0)Watch(*device);return result;
    }
    [UnmanagedCallersOnly(CallConvs=[typeof(CallConvStdcall)])]
    static int OnDeviceEx(IntPtr self,uint adapter,uint type,IntPtr window,uint flags,IntPtr how,IntPtr mode,IntPtr* device)
    {
        int result=createDeviceEx(self,adapter,type,window,flags,how,mode,device);if(result>=0)Watch(*device);return result;
    }
    [UnmanagedCallersOnly(CallConvs=[typeof(CallConvStdcall)])]
    static int OnTexture(IntPtr self,uint width,uint height,uint levels,uint usage,uint format,uint pool,IntPtr* texture,IntPtr shared)
    {
        int result=createTexture(self,width,height,levels,usage,format,pool,texture,shared);
        // Pool 2 is the memory of the computer.
        if(result>=0&&pool!=2)Note(*texture,(usage&1)!=0?"target":"picture",width,height,usage,(long)width*height*4);
        return result;
    }
    [UnmanagedCallersOnly(CallConvs=[typeof(CallConvStdcall)])]
    static int OnTarget(IntPtr self,uint width,uint height,uint format,uint samples,uint quality,int lockable,IntPtr* target,IntPtr shared)
    {
        int result=createTarget(self,width,height,format,samples,quality,lockable,target,shared);
        if(result>=0)Note(*target,"surface",width,height,samples,(long)width*height*4*Math.Max(1,samples));
        return result;
    }
    [UnmanagedCallersOnly(CallConvs=[typeof(CallConvStdcall)])]
    static int OnPresent(IntPtr self,IntPtr from,IntPtr to,IntPtr window,IntPtr dirty,uint flags)
    {
        Interlocked.Increment(ref shown);return present(self,from,to,window,dirty,flags);
    }
    [UnmanagedCallersOnly(CallConvs=[typeof(CallConvStdcall)])]
    static int OnChain(IntPtr self,uint* how,IntPtr* chain)
    {
        int result=createChain(self,how,chain);
        if(result>=0)
        {
            Note(*chain,"window",how[0],how[1],how[3],(long)how[0]*how[1]*4*Math.Max(1,how[3]));
            var table=*(IntPtr**)*chain;var ours=(IntPtr)(delegate* unmanaged[Stdcall]<IntPtr,IntPtr,IntPtr,IntPtr,IntPtr,uint,int>)&OnPresent;
            lock(sizes)if(table[3]!=ours)present=(delegate* unmanaged[Stdcall]<IntPtr,IntPtr,IntPtr,IntPtr,IntPtr,uint,int>)Put(table+3,ours);
        }
        return result;
    }
    [UnmanagedCallersOnly(CallConvs=[typeof(CallConvStdcall)])]
    static uint OnRelease(IntPtr self)
    {
        var before=(delegate* unmanaged[Stdcall]<IntPtr,uint>)givesBack[*(IntPtr*)self];
        uint left=before(self);
        if(left==0&&alive.TryRemove(self,out var gone))Interlocked.Add(ref total,-gone.Bytes);
        return left;
    }

    [DllImport("d3d9.dll")]static extern int Direct3DCreate9Ex(uint version,out IntPtr api);
    [DllImport("kernel32.dll")]static extern bool VirtualProtect(IntPtr at,nuint size,uint how,out uint before);
}
