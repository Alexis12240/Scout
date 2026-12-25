using System.Collections.Generic;using System.Collections.Concurrent;using System.Diagnostics;using System.Diagnostics.Tracing;using System.IO;using System.Reflection;using System.Runtime;using System.Runtime.InteropServices;using System.Text;using System.Windows;using System.Windows.Interop;using System.Windows.Media;using System.Windows.Threading;using System.Windows.Controls;
internal class StartupHook
{
    static readonly long T0=Stopwatch.GetTimestamp();
    public static void Initialize()
    {
        if(Environment.GetEnvironmentVariable("SCOUT_BENCH_OUT") is not {Length:>0} dir)return;
        // Workers of Scout are the same executable: only the interface process is measured.
        if(!Environment.GetCommandLineArgs().Contains("--data-directory")||Environment.GetCommandLineArgs().Any(a=>a.Contains("worker",StringComparison.OrdinalIgnoreCase)))return;
        Bench.Begin(dir,T0);
    }
}
static class Bench
{
    const BindingFlags All=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    static string dir;static StreamWriter log;static Dispatcher ui;static Window win;static Type mw;
    static readonly long[] ticks=new long[200000];static readonly long[] vs=new long[200000];static int n;static bool on;
    static readonly double F=1000.0/Stopwatch.Frequency;
    static JitSpy spy;
    static string Mode=>Environment.GetEnvironmentVariable("SCOUT_BENCH_MODE")??"settled";
    [DllImport("user32.dll")]static extern bool GetCursorPos(out P p);[DllImport("user32.dll",EntryPoint="SetCursorPos")]static extern bool SetCur(int x,int y);static bool SetCursorPos(int x,int y)=>!Human.Here&&SetCur(x,y);
    [DllImport("user32.dll")]static extern IntPtr WindowFromPoint(P p);[DllImport("user32.dll")]static extern IntPtr GetAncestor(IntPtr h,uint f);
    [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr h,out R r);
    [DllImport("user32.dll",SetLastError=true)]static extern uint SendInput(uint c,ref I i,int size);
    [StructLayout(LayoutKind.Sequential)]struct LI{public uint Size,Time;}[DllImport("user32.dll")]static extern bool GetLastInputInfo(ref LI i);
    [DllImport("user32.dll")]static extern short GetAsyncKeyState(int k);[DllImport("user32.dll")]static extern int GetSystemMetrics(int i);[DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
    [DllImport("winmm.dll")]static extern uint timeBeginPeriod(uint p);
    [StructLayout(LayoutKind.Sequential)]struct P{public int X,Y;}[StructLayout(LayoutKind.Sequential)]struct R{public int L,T,Rr,B;}
    [StructLayout(LayoutKind.Explicit,Size=40)]struct I{[FieldOffset(0)]public uint type;[FieldOffset(8)]public int dx;[FieldOffset(12)]public int dy;[FieldOffset(16)]public uint data;[FieldOffset(20)]public uint flags;[FieldOffset(24)]public uint time;[FieldOffset(32)]public IntPtr extra;}
    static void Mouse(uint flags){if(Human.Here&&flags!=4)return;var i=new I{type=0,flags=flags};if(SendInput(1,ref i,Marshal.SizeOf<I>())!=1)Log($"{{\"error\":\"SendInput {Marshal.GetLastWin32Error()}\"}}");}
    static object Get(string f)=>mw.GetField(f,All)?.GetValue(win);
    static void Call(string m,params object[] a)=>mw.GetMethods(All).First(x=>x.Name==m&&x.GetParameters().Length==a.Length).Invoke(win,a);
    static void Log(string s){lock(log){log.WriteLine(s);log.Flush();}}
    public static void Begin(string d,long t0)
    {
        dir=d;Directory.CreateDirectory(d);log=new StreamWriter(Path.Combine(d,"hook.jsonl"));Human.Watch(d,()=>{Mouse(4);Log("{\"skip\":\"PC EN USO\"}");Log("{\"end\":true}");});
        if(Environment.GetEnvironmentVariable("SCOUT_BENCH_JIT")=="1")spy=new JitSpy();
        AppDomain.CurrentDomain.AssemblyLoad+=(_,e)=>Log($"{{\"load\":\"{e.LoadedAssembly.GetName().Name}\",\"t\":{Stopwatch.GetTimestamp()}}}");
        long start=t0-(long)((DateTime.Now-Process.GetCurrentProcess().StartTime).TotalSeconds*Stopwatch.Frequency)+(Stopwatch.GetTimestamp()-t0)*0;
        new Thread(()=>Run(start)){IsBackground=true,Priority=ThreadPriority.Highest}.Start();
    }
    static void OnFrame(object s,EventArgs e)
    {
        if(!on||n>=ticks.Length)return;
        long v=((RenderingEventArgs)e).RenderingTime.Ticks;
        if(n>0&&vs[n-1]==v)return;
        ticks[n]=Stopwatch.GetTimestamp();vs[n]=v;n++;
    }
    static T Ui<T>(Func<T> f,DispatcherPriority p=DispatcherPriority.Send)=>ui.Invoke(f,p);
    struct Snap{public long T,Alloc;public int Jit;public double JitMs,Gc;public int G0,G1,G2;}
    static Snap Take()=>new(){T=Stopwatch.GetTimestamp(),Alloc=GC.GetTotalAllocatedBytes(),Jit=(int)JitInfo.GetCompiledMethodCount(),JitMs=JitInfo.GetCompilationTime().TotalMilliseconds,Gc=GC.GetTotalPauseDuration().TotalMilliseconds,G0=GC.CollectionCount(0),G1=GC.CollectionCount(1),G2=GC.CollectionCount(2)};
    static void Write(string name,int cycle,Snap a,Snap b,long callDone)
    {
        var sb=new StringBuilder();var r=default(R);IntPtr h=Ui(()=>win is null?IntPtr.Zero:new WindowInteropHelper(win).Handle);GetWindowRect(h,out r);
        sb.Append($"{{\"action\":\"{name}\",\"cycle\":{cycle},\"t0\":{a.T},\"t1\":{b.T},\"call\":{callDone},\"freq\":{Stopwatch.Frequency},\"jit\":{b.Jit-a.Jit},\"jitMs\":{(b.JitMs-a.JitMs).ToString("F2",System.Globalization.CultureInfo.InvariantCulture)},\"gcMs\":{(b.Gc-a.Gc).ToString("F2",System.Globalization.CultureInfo.InvariantCulture)},\"g\":[{b.G0-a.G0},{b.G1-a.G1},{b.G2-a.G2}],\"allocKb\":{(b.Alloc-a.Alloc)/1024},\"rect\":[{r.L},{r.T},{r.Rr},{r.B}],\"frames\":[");
        for(int i=0;i<n;i++){if(i>0)sb.Append(',');sb.Append(ticks[i]);}
        sb.Append("]}");Log(sb.ToString());
    }
    static void Act(string name,int cycle,int ms,Action action)
    {
        n=0;long done=0;
        Ui(()=>{CompositionTarget.Rendering+=OnFrame;return 0;});
        // Two frames of run-up, so starting the render loop is not charged to the action.
        Thread.Sleep(30);
        var a=default(Snap);
        Ui(()=>{n=0;on=true;a=Take();action();done=Stopwatch.GetTimestamp();return 0;},DispatcherPriority.Input);
        Thread.Sleep(ms);var b=Take();
        Ui(()=>{on=false;CompositionTarget.Rendering-=OnFrame;return 0;});
        Write(name,cycle,a,b,done);
    }
    static readonly int DragMs=int.TryParse(Environment.GetEnvironmentVariable("SCOUT_BENCH_DRAGMS"),out var dm)?dm:1000;
    static readonly bool Exact=Environment.GetEnvironmentVariable("SCOUT_BENCH_COARSE")!="1";
    static bool Drag(string name,int cycle)
    {
        var li=new LI{Size=8};var wait=Stopwatch.StartNew();
        while(true){GetLastInputInfo(ref li);if(unchecked((uint)Environment.TickCount-li.Time)>4000||wait.Elapsed.TotalSeconds>25)break;Thread.Sleep(200);}
        P old;GetCursorPos(out old);
        var c=Ui(()=>{var g=(FrameworkElement)Get("WindowDragHandle");var p=g.PointToScreen(new Point(g.ActualWidth/2,g.ActualHeight/2));return new P{X=(int)p.X,Y=(int)p.Y};});
        IntPtr h=Ui(()=>new WindowInteropHelper(win).Handle);
        Thread.Sleep(120);P again;GetCursorPos(out again);
        if(again.X!=old.X||again.Y!=old.Y){Log($"{{\"skip\":\"{name}\",\"why\":\"user is moving the mouse\"}}");return false;}
        SetCursorPos(c.X,c.Y);Thread.Sleep(250);
        if(GetAncestor(WindowFromPoint(c),2)!=h){SetCursorPos(old.X,old.Y);Log($"{{\"skip\":\"{name}\",\"why\":\"covered\"}}");return false;}
        using var off=Environment.GetEnvironmentVariable("SCOUT_BENCH_OFFSET")=="1"?new Offset(h,Path.Combine(dir,name+cycle+".strip")):null;Ui(()=>{foreach(var k in new[]{"dragMoveMs","dragDrawMs","dragWideMs"})(mw.GetField(k,All)?.GetValue(null) as List<double>)?.Clear();mw.GetField("dragSteps",All)?.SetValue(null,0);return 0;});
        n=0;Ui(()=>{CompositionTarget.Rendering+=OnFrame;return 0;});Thread.Sleep(30);
        var cpu=Process.GetCurrentProcess().TotalProcessorTime;var a=Take();n=0;on=true;Mouse(2);
        int moves=0,positions=0,lastL=int.MinValue;double next=0;int probe=0;GetWindowRect(h,out var first);var w=Stopwatch.StartNew();
        ui.BeginInvoke(DispatcherPriority.Send,new Action(()=>{}));
        // One second there and back, 180 px sideways and 70 px down, at 500 positions per second.
        while(w.ElapsedMilliseconds<DragMs&&!Human.Here){double t=w.Elapsed.TotalSeconds;double k=Math.Sin(t*Math.PI*2)*(t<.1?t*10:1);SetCursorPos(c.X+(int)(180*k),c.Y+(int)(70*(1-Math.Cos(t*Math.PI*2))/2));moves++;if(w.ElapsedMilliseconds>600)off?.Expose();GetWindowRect(h,out var here);if(here.L!=lastL){lastL=here.L;positions++;}if(probe<3&&w.ElapsedMilliseconds>(probe==0?60:probe==1?250:700)){int at=probe++;GetWindowRect(h,out var nowR);bool async_=(GetAsyncKeyState(1)&0x8000)!=0;bool swapped=GetSystemMetrics(23)!=0;IntPtr fg=GetForegroundWindow();
            ui.BeginInvoke(DispatcherPriority.Send,new Action(()=>Log($"{{\"probe\":{at},\"moved\":{(nowR.L!=first.L||nowR.T!=first.T?1:0)},\"asyncLeft\":{(async_?1:0)},\"swapped\":{(swapped?1:0)},\"wpfLeft\":\"{System.Windows.Input.Mouse.LeftButton}\",\"over\":\"{(System.Windows.Input.Mouse.DirectlyOver as FrameworkElement)?.GetType().Name}/{(System.Windows.Input.Mouse.DirectlyOver as FrameworkElement)?.Name}\",\"captured\":\"{System.Windows.Input.Mouse.Captured?.GetType().Name}\",\"active\":{(win.IsActive?1:0)},\"fg\":{(fg==h?1:0)},\"dragSource\":\"{Get("dragSource")?.GetType().Name}\"}}")));}if(Exact){next+=2;while(w.Elapsed.TotalMilliseconds<next)Thread.SpinWait(50);}else Thread.Sleep(2);}
        Log($"{{\"moves\":{moves},\"positions\":{positions},\"exact\":{(Exact?1:0)}}}");off?.Stop();SetCursorPos(c.X,c.Y);Mouse(4);on=false;var b=Take();var used=(Process.GetCurrentProcess().TotalProcessorTime-cpu).TotalMilliseconds;Thread.Sleep(600);var fp=mw.Assembly.GetType("Scout.Glass.FramePacer");Log($"{{\"cpuDrag\":{(int)used},\"name\":\"{name}\",\"users\":{fp?.GetField("users",All)?.GetValue(null)??-1}}}");
        Ui(()=>{CompositionTarget.Rendering-=OnFrame;return 0;});SetCursorPos(old.X,old.Y);
        // Recogidas despues de soltar: incluyen la vuelta de la ventana a su tamano.
        foreach(var k in new[]{"dragMoveMs","dragDrawMs","dragWideMs"})Log($"{{\"{k}\":["+string.Join(",",Ui(()=>((mw.GetField(k,All)?.GetValue(null) as List<double>)??new()).ToArray()).Select(v=>v.ToString("F2",System.Globalization.CultureInfo.InvariantCulture)))+"]}");
        if(mw.GetField("dragSteps",All) is {} st){positions=(int)st.GetValue(null);GetWindowRect(h,out var fin);Log($"{{\"modo\":\"{mw.GetField("dragUsed",All).GetValue(null)}\",\"motivo\":\"{mw.GetField("dragWhy",All).GetValue(null)}\",\"pasos\":{positions},\"tamanoIgual\":{(fin.Rr-fin.L==first.Rr-first.L&&fin.B-fin.T==first.B-first.T?1:0)},\"corrido\":[{fin.L-first.L},{fin.T-first.T}]}}");}
        if(positions<20){Log($"{{\"skip\":\"{name}\",\"why\":\"window did not move\"}}");return false;}
        Write(name,cycle,a,b,a.T);return true;
    }
    static void Run(long processStart)
    {
        try
        {
            timeBeginPeriod(1);
            while(Application.Current is null)Thread.Sleep(1);
            ui=Application.Current.Dispatcher;on=true;var a=Take();a.T=processStart;a.Jit=0;a.JitMs=0;a.Gc=0;a.G0=a.G1=a.G2=0;a.Alloc=0;
            long visible=0;
            ui.BeginInvoke(DispatcherPriority.Send,new Action(()=>{CompositionTarget.Rendering+=OnFrame;CompositionTarget.Rendering+=See;}));
            void See(object s,EventArgs e){if(Application.Current?.MainWindow is {IsVisible:true,ActualWidth:>50} w){win=w;mw=w.GetType();visible=Stopwatch.GetTimestamp();CompositionTarget.Rendering-=See;}}
            var limit=Stopwatch.StartNew();
            while(Volatile.Read(ref visible)==0&&limit.ElapsedMilliseconds<30000)Thread.Sleep(2);
            if(visible==0){Log("{\"error\":\"window never visible\"}");return;}
            if(Mode=="eager")Thread.Sleep(350);else Thread.Sleep(4000);
            var b=Take();Ui(()=>{on=false;CompositionTarget.Rendering-=OnFrame;return 0;});
            Write("launch",0,a,b,visible);
            if(Mode!="eager")Thread.Sleep(5000);
            var q=(TextBox)Ui(()=>Get("QueryBox"));
            int cycles=int.Parse(Environment.GetEnvironmentVariable("SCOUT_BENCH_CYCLES")??"4");
            if(Mode=="salto")
            {
                // Coger, mover 12 px, quedarse quieto, soltar. Cada cuadro que salio por pantalla queda en present.txt.px.
                Ui(()=>{q.Text="a";return 0;});Thread.Sleep(1500);IntPtr h=Ui(()=>new WindowInteropHelper(win).Handle);
                var c=Ui(()=>{var g=(FrameworkElement)Get("WindowDragHandle");var p=g.PointToScreen(new Point(g.ActualWidth/2,g.ActualHeight/2));return new P{X=(int)p.X,Y=(int)p.Y};});
                GetCursorPos(out var old);SetCursorPos(c.X,c.Y);Thread.Sleep(400);
                if(GetAncestor(WindowFromPoint(c),2)!=h){SetCursorPos(old.X,old.Y);Log("{\"skip\":\"salto\",\"why\":\"covered\"}");Log("{\"end\":true}");return;}
                using(var off=new Offset(h,Path.Combine(dir,"salto.strip")))
                {
                    off.Expose();Thread.Sleep(400);GetWindowRect(h,out var r0);
                    for(int k=0;k<4&&!Human.Here;k++)
                    {
                        long t0=Stopwatch.GetTimestamp();Mouse(2);Thread.Sleep(30);for(int d=1;d<=12;d++){SetCursorPos(c.X+d,c.Y);Thread.Sleep(8);}
                        Thread.Sleep(350);GetWindowRect(h,out var r1);long t1=Stopwatch.GetTimestamp();Mouse(4);Thread.Sleep(450);GetWindowRect(h,out var r2);
                        Log($"{{\"salto\":{k},\"coger\":{t0},\"soltar\":{t1},\"fin\":{Stopwatch.GetTimestamp()},\"freq\":{Stopwatch.Frequency},\"antes\":[{r0.L},{r0.T},{r0.Rr},{r0.B}],\"durante\":[{r1.L},{r1.T},{r1.Rr},{r1.B}],\"despues\":[{r2.L},{r2.T},{r2.Rr},{r2.B}],\"modo\":\"{mw.GetField("dragUsed",All)?.GetValue(null)}\",\"motivo\":\"{mw.GetField("dragWhy",All)?.GetValue(null)}\"}}");
                        c.X+=r2.L-r0.L;c.Y+=r2.T-r0.T;r0=r2;SetCursorPos(c.X,c.Y);Thread.Sleep(200);
                    }
                }
                SetCursorPos(old.X,old.Y);Log("{\"end\":true}");return;
            }
            if(Mode=="drag")
            {
                for(int c=0;c<cycles;c++)
                {
                    for(int k=0;k<3;k++){using var mc=new McSpy();bool ok=Drag("drag",c);mc.Save(Path.Combine(dir,$"mc{c}.txt"));if(ok)break;Thread.Sleep(1500);}Thread.Sleep(500);
                    Ui(()=>{q.Text="a";return 0;});Thread.Sleep(1200);for(int k=0;k<3;k++){using var m2=new McSpy();bool ok=Drag("drag-panel",c);m2.Save(Path.Combine(dir,$"mcp{c}.txt"));if(ok)break;Thread.Sleep(1500);}
                    Ui(()=>{q.Text="";return 0;});Thread.Sleep(1200);
                }
                Log("{\"end\":true}");return;
            }
            void Cycle(int c)
            {
                Act("panel-open",c,900,()=>q.Text="a");Thread.Sleep(500);
                Act("panel-close",c,800,()=>q.Text="");Thread.Sleep(300);
                Act("player-open",c,900,()=>Call("ToggleNowPlaying"));Thread.Sleep(300);
                Act("player-close",c,700,()=>Call("ToggleNowPlaying"));Thread.Sleep(300);
                Drag("drag",c);Thread.Sleep(300);
                Ui(()=>{win.Hide();return 0;});Thread.Sleep(500);
                Act("show",c,700,()=>Call("ShowScout"));Thread.Sleep(300);
            }
            for(int c=0;c<cycles;c++)Cycle(c);
            if(Environment.GetEnvironmentVariable("SCOUT_BENCH_IDLE") is {Length:>0} idle){Thread.Sleep(int.Parse(idle)*1000);Cycle(100);}
            spy?.Save(Path.Combine(dir,"jit.tsv"));
            Log("{\"end\":true}");
        }
        catch(Exception e){Log("{\"error\":"+System.Text.Json.JsonSerializer.Serialize(e.ToString())+"}");}
    }
    // Records one row of the screen per composed frame: inside the bar the glass must show the very column that is behind it.
    sealed class Offset:IDisposable
    {
        [DllImport("user32.dll")]static extern bool SetWindowDisplayAffinity(IntPtr h,uint a);[DllImport("user32.dll")]static extern bool GetWindowDisplayAffinity(IntPtr h,out uint a);
        [DllImport("dwmapi.dll")]static extern int DwmFlush();[DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int hh,uint f);
        [DllImport("user32.dll")]static extern IntPtr GetDC(IntPtr h);[DllImport("user32.dll")]static extern int ReleaseDC(IntPtr h,IntPtr d);
        [DllImport("gdi32.dll")]static extern IntPtr CreateCompatibleDC(IntPtr d);[DllImport("gdi32.dll")]static extern IntPtr SelectObject(IntPtr d,IntPtr o);[DllImport("gdi32.dll")]static extern bool DeleteObject(IntPtr o);[DllImport("gdi32.dll")]static extern bool DeleteDC(IntPtr o);
        [DllImport("gdi32.dll")]static extern bool BitBlt(IntPtr d,int x,int y,int w,int h,IntPtr s,int sx,int sy,uint op);[DllImport("gdi32.dll")]static extern IntPtr CreateDIBSection(IntPtr d,ref BI b,uint u,out IntPtr bits,IntPtr s,uint o);
        [StructLayout(LayoutKind.Sequential)]struct BI{public int Size,W,H;public short Planes,Bits;public int Comp,Img,Xp,Yp,Used,Imp;}
        int w,hh;readonly IntPtr h;readonly BinaryWriter f;readonly Thread th;Dispatcher bgUi;uint was;volatile bool stop,exposed;object glass;FieldInfo pending;
        public Offset(IntPtr hwnd,string file)
        {
            h=hwnd;f=new(File.Create(file));glass=Get("liquidBackdrop");pending=glass.GetType().GetField("scenePending",All);GetWindowDisplayAffinity(h,out was);
            var ready=new ManualResetEventSlim();IntPtr bgH=default;
            var t=new Thread(()=>{bgUi=Dispatcher.CurrentDispatcher;var c=new System.Windows.Controls.Canvas{Background=Brushes.White,Width=1920,Height=1080};var g=new Random(7);double x=0;
                while(x<1920){double w=14+g.Next(40);var q=new System.Windows.Shapes.Rectangle{Width=w,Height=1080,Fill=new SolidColorBrush(Color.FromRgb((byte)g.Next(256),(byte)g.Next(256),(byte)g.Next(256)))};System.Windows.Controls.Canvas.SetLeft(q,x);c.Children.Add(q);x+=w;}
                var hs=new HwndSource(new HwndSourceParameters("fondo de prueba",1920,1080){PositionX=0,PositionY=0,WindowStyle=unchecked((int)0x90000000),ExtendedWindowStyle=0x08000080}){RootVisual=c};bgH=hs.Handle;ready.Set();Dispatcher.Run();hs.Dispose();}){IsBackground=true};
            t.SetApartmentState(ApartmentState.STA);t.Start();ready.Wait();SetWindowPos(bgH,h,0,0,0,0,0x13);Thread.Sleep(900);
            Row();                       // the bare pattern would need the window gone: the window is still excluded, so this row IS the pattern
            Expose();for(int i=0;i<8;i++){DwmFlush();Row();}Hide();Thread.Sleep(300);
            th=new Thread(()=>{while(!stop){if(exposed){DwmFlush();Row();}else Thread.Sleep(2);}}){IsBackground=true,Priority=ThreadPriority.AboveNormal};th.Start();
        }
        // The scene stays as it was read, so the glass never sees Scout itself while the screen can.
        public void Expose(){if(exposed)return;pending.SetValue(glass,1);Thread.Sleep(40);SetWindowDisplayAffinity(h,0);DwmFlush();DwmFlush();File.WriteAllText(Path.Combine(dir,"exponer"),"");exposed=true;}
        void Hide(){exposed=false;File.Move(Path.Combine(dir,"exponer"),Path.Combine(dir,"expuesto"),true);SetWindowDisplayAffinity(h,was);DwmFlush();DwmFlush();pending.SetValue(glass,0);}
        void Row()
        {
            GetWindowRect(h,out var r);if(r.Rr-r.L>1500){r.L=(int)mw.GetField("dragX",All).GetValue(null);r.T=(int)mw.GetField("dragY",All).GetValue(null);r.Rr=r.L+w;r.B=r.T+hh;}else{w=r.Rr-r.L;hh=r.B-r.T;}GetWindowDisplayAffinity(h,out var a);var s=GetDC(IntPtr.Zero);var d=CreateCompatibleDC(s);var bi=new BI{Size=40,W=1920,H=-1,Planes=1,Bits=32};var b=CreateDIBSection(s,ref bi,0,out var bits,IntPtr.Zero,0);var o=SelectObject(d,b);
            BitBlt(d,0,0,1920,1,s,0,r.T+Math.Min(74,r.B-r.T)/2+4,0x00CC0020);var px=new byte[7680];Marshal.Copy(bits,px,0,7680);SelectObject(d,o);DeleteObject(b);DeleteDC(d);ReleaseDC(IntPtr.Zero,s);
            lock(f){f.Write(Stopwatch.GetTimestamp());f.Write(r.L);f.Write(r.Rr);f.Write((int)a);f.Write(px);}
        }
        public void Stop(){if(stop)return;stop=true;th.Join();if(exposed)Hide();}
        public void Dispose(){Stop();bgUi?.InvokeShutdown();lock(f)f.Dispose();}
    }
    // Watches how WPF paces its frames: interlock state, its vsync timer, and the last presentation it was told about.
    sealed class McSpy:IDisposable
    {
        readonly StringBuilder sb=new(),commits=new();volatile bool stop;readonly Thread th;EventHandler handler;Action detach;
        public McSpy()
        {
            var mcT=typeof(Visual).Assembly.GetType("System.Windows.Media.MediaContext");
            object mc=Ui(()=>mcT.GetProperty("CurrentMediaContext",All)?.GetValue(null)??mcT.GetMethod("From",All,new[]{typeof(Dispatcher)}).Invoke(null,new object[]{ui}));
            var fs=mcT.GetFields(All).Where(f=>System.Text.RegularExpressions.Regex.IsMatch(f.Name,"interlock|vsync|present|refresh|animationRate|tick|render",System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToArray();
            sb.Append("#fields ").Append(string.Join(' ',fs.Select(f=>f.Name+":"+f.FieldType.Name))).Append('\n');
            foreach(var f in fs)if(!f.IsLiteral)try{sb.Append("#val ").Append(f.Name).Append('=').Append(f.GetValue(f.IsStatic?null:mc)).Append('\n');}catch{}
            var ev=mcT.GetEvent("CommittingBatch",All);
            if(ev is not null)
            {
                object target=mc;IntPtr hwnd=Ui(()=>new WindowInteropHelper(win).Handle);var lastPres=mcT.GetField("_lastPresentationTime",All);
                handler=(_,_)=>{long at=Stopwatch.GetTimestamp();var tr=new StackTrace(1,false);var names=new List<string>();for(int i=0;i<tr.FrameCount&&names.Count<60;i++){var m=tr.GetFrame(i).GetMethod();if(m is null)continue;string x=m.DeclaringType?.Name+"."+m.Name;if(System.Text.RegularExpressions.Regex.IsMatch(x,"CompleteRender|RenderMessageHandlerCore|TimeExpired|NotifyPresented|MainWindow|SetWindowPos|HwndTarget|LiquidBackdrop|PostRender|UpdateWindow|OnRender|RaiseResized|Mascot|Bench"))names.Add(x);}
                    var bd=Get("liquidBackdrop");GetWindowRect(hwnd,out var wr);GetCursorPos(out var cu);int ax=(int)bd.GetType().GetField("aheadX",All).GetValue(bd),ay=(int)bd.GetType().GetField("aheadY",All).GetValue(bd);long seen=(long)bd.GetType().GetField("sceneSeen",All).GetValue(bd);
                    lock(commits)commits.Append(at).Append(' ').Append(wr.L+ax).Append(',').Append(wr.T+ay).Append(',').Append(wr.L).Append(',').Append(wr.T).Append(',').Append(cu.X).Append(',').Append(cu.Y).Append(',').Append(seen).Append(' ').Append(string.Join('<',names)).Append('\n');};
                Ui(()=>{ev.GetAddMethod(true).Invoke(target,new object[]{handler});return 0;});
                detach=()=>Ui(()=>{ev.GetRemoveMethod(true).Invoke(target,new object[]{handler});return 0;});
            }
            var st=mcT.GetField("_interlockState",All);var tm=mcT.GetField("_estimatedNextVSyncTimer",All);
            var pr=mcT.GetField("_lastPresentationResults",All);
            th=new Thread(()=>{string last="";while(!stop){
                var d=tm?.GetValue(mc) as DispatcherTimer;string s=$"{st?.GetValue(mc)} timer={(d?.IsEnabled==true?d.Interval.TotalMilliseconds.ToString("F2",System.Globalization.CultureInfo.InvariantCulture):"-")} pres={pr?.GetValue(mc)}";
                if(s!=last){sb.Append(Stopwatch.GetTimestamp()).Append(' ').Append(s).Append('\n');last=s;}
                Thread.SpinWait(400);}}){IsBackground=true,Priority=ThreadPriority.AboveNormal};th.Start();
        }
        public void Save(string f){stop=true;detach?.Invoke();File.WriteAllText(f.Replace("mc","cb"),commits.ToString());th.Join();File.WriteAllText(f,sb.ToString());}
        public void Dispose(){stop=true;}
    }
    sealed class JitSpy:EventListener
    {
        readonly ConcurrentQueue<string> rows=new();
        protected override void OnEventSourceCreated(EventSource s){if(s.Name=="Microsoft-Windows-DotNETRuntime")EnableEvents(s,EventLevel.Verbose,(EventKeywords)0x10);}
        protected override void OnEventWritten(EventWrittenEventArgs e){if(e.EventName is {} x&&x.StartsWith("MethodLoadVerbose"))rows.Enqueue($"{Stopwatch.GetTimestamp()}\t{e.OSThreadId}\t{e.Payload[5]}\t{e.Payload[6]}\t{e.Payload[7]}");}
        public void Save(string f)=>File.WriteAllLines(f,rows);
    }
}

static class Human
{
    // Si alguien toca el raton o el teclado de verdad, la prueba suelta todo y termina.
    public static volatile bool Here;static string file;
    static long Real(){try{return long.Parse(File.ReadAllText(file).Split(' ')[1]);}catch{return -1;}}
    public static void Watch(string dir,Action stop)
    {
        file=Path.GetFullPath(Path.Combine(dir,"..","..","humano.txt"));
        new Thread(()=>{long first;while((first=Real())<0)Thread.Sleep(50);while(true){Thread.Sleep(100);long r=Real();if(r>first){Here=true;stop();return;}}}){IsBackground=true}.Start();
    }
}
