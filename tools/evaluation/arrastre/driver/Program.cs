using System.Diagnostics;using System.Runtime.InteropServices;using System.Text;using System.Text.Json;
// driver <Scout.exe> <hook.dll> <outdir> <mode> <cycles> <idle|-> <jit 0/1> <compact 0/1> [semantic 0/1]
unsafe class D
{
    [DllImport("dxgi.dll")]static extern int CreateDXGIFactory1(in Guid g,out IntPtr f);
    [DllImport("d3d11.dll")]static extern int D3D11CreateDevice(IntPtr a,int t,IntPtr s,uint f,IntPtr l,uint c,uint v,out IntPtr d,out int fl,out IntPtr ctx);
    [DllImport("kernel32.dll")]static extern bool GetSystemTimes(out long i,out long k,out long u);
    [StructLayout(LayoutKind.Sequential)]struct FI{public long Present,Mouse;public uint Acc;public int Co,Pr,X,Y,V;public uint Meta,Shape;}
    [StructLayout(LayoutKind.Sequential)]struct RC{public int L,T,R,B;}
    [StructLayout(LayoutKind.Sequential)]struct MV{public int X,Y;public RC D;}
    static void* S(IntPtr p,int i)=>(*(void***)p)[i];
    static double Cpu(int ms){GetSystemTimes(out var i,out var k,out var u);Thread.Sleep(ms);GetSystemTimes(out var i2,out var k2,out var u2);double t=(k2-k)+(u2-u);return t<=0?0:100*(1-(i2-i)/t);}
    static IntPtr Dev,Ctx,Stage;static readonly bool Pix=Environment.GetEnvironmentVariable("SCOUT_BENCH_OFFSET")=="1";const int PY=430,PH=240;
    [StructLayout(LayoutKind.Sequential)]struct TD{public uint W,H,Mips,Arr,Fmt,SC,SQ,Usage,Bind,Cpu,Misc;}[StructLayout(LayoutKind.Sequential)]struct MS{public IntPtr P;public uint Row,Dep;}[StructLayout(LayoutKind.Sequential)]struct BX{public uint L,T,F,R,B,K;}
    // Lo que de verdad salio por pantalla: 30 filas de grises, una de cada 8.
    static void Grab(IntPtr res,long at,BinaryWriter w)
    {
        if(Marshal.QueryInterface(res,new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"),out var tex)<0)return;
        if(Stage==default){var d=new TD{W=1920,H=PH,Mips=1,Arr=1,Fmt=87,SC=1,Usage=3,Cpu=0x20000};IntPtr s;if(((delegate* unmanaged<IntPtr,TD*,void*,IntPtr*,int>)S(Dev,5))(Dev,&d,null,&s)<0){Marshal.Release(tex);return;}Stage=s;}
        var b=new BX{L=0,T=PY,F=0,R=1920,B=PY+PH,K=1};((delegate* unmanaged<IntPtr,IntPtr,uint,uint,uint,uint,IntPtr,uint,BX*,void>)S(Ctx,46))(Ctx,Stage,0,0,0,0,tex,0,&b);Marshal.Release(tex);
        MS m;if(((delegate* unmanaged<IntPtr,IntPtr,uint,uint,uint,MS*,int>)S(Ctx,14))(Ctx,Stage,0,1,0,&m)<0)return;
        var g=new byte[1920*30];for(int y=0;y<30;y++){byte* q=(byte*)m.P+(long)m.Row*y*8;for(int x=0;x<1920;x++)g[y*1920+x]=(byte)((q[x*4]*29+q[x*4+1]*150+q[x*4+2]*77)>>8);}
        ((delegate* unmanaged<IntPtr,IntPtr,uint,void>)S(Ctx,15))(Ctx,Stage,0);w.Write(at);w.Write(g);
    }
    static IntPtr Duplicate()
    {
        CreateDXGIFactory1(new Guid("770aae78-f26f-4dba-a829-253c83d1b387"),out var f);
        for(uint a=0;;a++){IntPtr ad;if(((delegate* unmanaged<IntPtr,uint,IntPtr*,int>)S(f,12))(f,a,&ad)<0)return default;IntPtr o;
            if(((delegate* unmanaged<IntPtr,uint,IntPtr*,int>)S(ad,7))(ad,0,&o)<0)continue;
            D3D11CreateDevice(ad,0,default,0x20,default,0,7,out var dev,out _,out var cx);Dev=dev;Ctx=cx;Stage=default;Marshal.QueryInterface(o,new Guid("00cddea8-939b-4b83-a340-a685226666cc"),out var o1);IntPtr d;
            return ((delegate* unmanaged<IntPtr,IntPtr,IntPtr*,int>)S(o1,22))(o1,dev,&d)<0?default:d;}
    }
    static volatile bool stop;
    static void Watch(string file)
    {
        var sb=new StringBuilder();var d=Duplicate();byte[] m=new byte[65536];using var px=Pix?new BinaryWriter(new BufferedStream(File.Create(file+".px"),1<<24)):null;string go=Path.Combine(Path.GetDirectoryName(file),"exponer");
        while(!stop){if(d==default){Thread.Sleep(200);d=Duplicate();continue;}FI i;IntPtr r;int h=((delegate* unmanaged<IntPtr,uint,FI*,IntPtr*,int>)S(d,8))(d,50,&i,&r);
            if(h==unchecked((int)0x887A0027))continue;if(h<0){Marshal.Release(d);d=default;continue;}
            if(i.Present!=0){if(Pix&&File.Exists(go))Grab(r,i.Present,px);int l=99999,t=99999,rr=-1,b=-1;if(i.Meta>0){if(m.Length<i.Meta)m=new byte[i.Meta];fixed(byte* p=m){uint s;if(((delegate* unmanaged<IntPtr,uint,void*,uint*,int>)S(d,10))(d,(uint)m.Length,p,&s)>=0)for(int k=0;k<s/sizeof(MV);k++){var q=((MV*)p)[k].D;l=Math.Min(l,q.L);t=Math.Min(t,q.T);rr=Math.Max(rr,q.R);b=Math.Max(b,q.B);}
                if(((delegate* unmanaged<IntPtr,uint,void*,uint*,int>)S(d,9))(d,(uint)m.Length,p,&s)>=0)for(int k=0;k<s/sizeof(RC);k++){var q=((RC*)p)[k];l=Math.Min(l,q.L);t=Math.Min(t,q.T);rr=Math.Max(rr,q.R);b=Math.Max(b,q.B);}}}
                sb.Append(i.Present).Append(' ').Append(i.Acc).Append(' ').Append(l).Append(' ').Append(t).Append(' ').Append(rr).Append(' ').Append(b).Append('\n');}
            Marshal.Release(r);((delegate* unmanaged<IntPtr,int>)S(d,14))(d);}
        File.WriteAllText(file,sb.ToString());
    }
    static int Main(string[] a)
    {
        string exe=a[0],hook=a[1],outd=a[2];Directory.CreateDirectory(outd);string prof=Path.Combine(outd,"profile"),lib=Path.Combine(outd,"library");Directory.CreateDirectory(prof);Directory.CreateDirectory(lib);
        for(int i=0;i<400;i++)File.WriteAllText(Path.Combine(lib,$"apunte-{i:D3}.txt"),string.Join(' ',Enumerable.Range(0,300).Select(k=>$"apunte galaxia {i*k} archivo")));
        bool compact=a[7]=="1",semantic=a.Length<=8||a[8]=="1";
        File.WriteAllText(Path.Combine(prof,"settings.json"),JsonSerializer.Serialize(new Dictionary<string,object>{["Roots"]=new[]{lib},["SemanticEnabled"]=semantic,["SemanticBackend"]="LlamaCpp",["AutoProvisionCuda"]=false,["UseWindowsKey"]=false,["StartWithWindows"]=false,["OnboardingCompleted"]=true,["NtfsSetupExplained"]=true,["NtfsRuntimeAuthorizationAttempted"]=true,["IdentityVersion"]=1,["HotkeyModifiers"]=7,["HotkeyKey"]=122,["LastSeenVersion"]="0.14.0",["Typeface"]="Google Sans",["IconPack"]="Material Symbols",["BrandColor"]="ShellViolet",["ThemeMode"]="Sistema",["UseBackdrop"]=true,["BackdropTint"]=85,["LiquidRefraction"]=Environment.GetEnvironmentVariable("NOGLASS")!="1",["FrostFromDesktop"]=true,["GlassRelief"]=78,["LiquidGlassIntensity"]=100,["CompactLauncher"]=compact,["SmoothScrolling"]=true,["UseAnimations"]=true,["WakeWordEnabled"]=false}));
        var gate=Stopwatch.StartNew();double c;int quiet=0;while(true){c=Cpu(500);quiet=c<30?quiet+1:0;if(quiet>=3)break;if(gate.Elapsed.TotalSeconds>int.Parse(Environment.GetEnvironmentVariable("GATE")??"45")){if(Environment.GetEnvironmentVariable("GATE")=="0")break;Console.WriteLine($"NOT QUIET cpu={c:F0}");return 3;}}
        var before=Process.GetProcessesByName("Scout").Select(x=>x.Id).ToHashSet();var w=new Thread(()=>Watch(Path.Combine(outd,"present.txt")));w.Start();Thread.Sleep(300);
        var si=new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)};si.ArgumentList.Add("--data-directory");si.ArgumentList.Add(prof);
        si.Environment["DOTNET_STARTUP_HOOKS"]=hook;si.Environment["SCOUT_BENCH_OUT"]=outd;si.Environment["SCOUT_BENCH_MODE"]=a[3];si.Environment["SCOUT_BENCH_CYCLES"]=a[4];if(a[5]!="-")si.Environment["SCOUT_BENCH_IDLE"]=a[5];si.Environment["SCOUT_BENCH_JIT"]=a[6];
        GetSystemTimes(out var i0,out var k0,out var u0);var p=Process.Start(si);var self=Stopwatch.StartNew();string f=Path.Combine(outd,"hook.jsonl");bool ok=false;
        double Own()=>Process.GetProcessesByName("Scout").Where(x=>!before.Contains(x.Id)).Sum(x=>{try{return x.TotalProcessorTime.TotalSeconds;}catch{return 0;}});
        new Thread(()=>{var sb=new StringBuilder();double po=Own();GetSystemTimes(out var i,out var k,out var u);long pt=Stopwatch.GetTimestamp();while(!stop){Thread.Sleep(400);double o=Own();GetSystemTimes(out var i2,out var k2,out var u2);long t=Stopwatch.GetTimestamp();double secs=(t-pt)/(double)Stopwatch.Frequency;double all=((k2-k)+(u2-u)-(i2-i))/1e7/secs,mine=Math.Max(0,(o-po)/secs);sb.AppendLine(FormattableString.Invariant($"{pt} {t} {all:F2} {mine:F2}"));po=o;i=i2;k=k2;u=u2;pt=t;}File.WriteAllText(Path.Combine(outd,"cpu.txt"),sb.ToString());}).Start();
        while(self.Elapsed.TotalSeconds<240&&!p.HasExited){Thread.Sleep(300);try{using var s=new FileStream(f,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);string t=new StreamReader(s).ReadToEnd();if(t.Contains("\"end\":true")||t.Contains("\"error\"")){ok=t.Contains("\"end\":true");break;}}catch(IOException){}}
        double own=p.HasExited?-1:p.TotalProcessorTime.TotalSeconds;GetSystemTimes(out var i1,out var k1,out var u1);double busy=((k1-k0)+(u1-u0)-(i1-i0))/1e7;stop=true;w.Join();Thread.Sleep(500);
        var x=new ProcessStartInfo(exe){UseShellExecute=false};x.ArgumentList.Add("--data-directory");x.ArgumentList.Add(prof);x.ArgumentList.Add("--exit");Process.Start(x).WaitForExit(10000);bool closed=p.WaitForExit(25000);
        Console.WriteLine($"ok={ok} gateCpu={c:F0}% runCpuCores={busy/self.Elapsed.TotalSeconds:F1} scoutCpuS={own:F1} secs={self.Elapsed.TotalSeconds:F0} closed={closed} pid={p.Id}");return ok?0:1;
    }
}
