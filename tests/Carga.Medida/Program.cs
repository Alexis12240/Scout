using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
// Solo para medir: cuánto tarda llama-server en leer el modelo con la caché de Windows vacía, solo y con una lectura por delante.
string server=args[0];
double Seconds(Action run){var clock=Stopwatch.StartNew();run();return clock.Elapsed.TotalSeconds;}
void Forget(string file){using var h=File.OpenHandle(file,FileMode.Open,FileAccess.Read,FileShare.Read,(FileOptions)0x20000000);} // Sin caché: Windows suelta lo que guardaba.
void Ahead(string file,int hands,int block,CancellationToken stop=default)
{
    using var h=File.OpenHandle(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);long length=RandomAccess.GetLength(h),next=0;
    var all=Enumerable.Range(0,hands).Select(_=>new Thread(()=>{var buffer=GC.AllocateUninitializedArray<byte>(block);for(;;){long at=Interlocked.Add(ref next,block)-block;if(at>=length||stop.IsCancellationRequested)return;RandomAccess.Read(h,buffer,at);}})).ToArray();
    foreach(var one in all)one.Start();foreach(var one in all)one.Join();
}
void Small(string file,int size){using var f=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,1);var b=new byte[size];while(f.Read(b)>0){}}
string Load(string text,string sound,Action? beside)
{
    var start=new ProcessStartInfo(server){RedirectStandardError=true,RedirectStandardOutput=true,UseShellExecute=false};
    foreach(string a in new[]{"--model",text,"--mmproj",sound,"--host","127.0.0.1","--port","8123","--device","none","--threads","4","--ctx-size","4096","--parallel","1","--offline","--no-ui","--no-mmproj-offload","--load-mode","none"})start.ArgumentList.Add(a);
    var clock=Stopwatch.StartNew();var stages=new List<string>();using var done=new ManualResetEventSlim();
    void Line(string? l){if(l is null)return;foreach(var (w,n) in new[]{("loading model","b"),("threadpool init","t"),("loaded multimodal","r")})if(l.Contains(w)){lock(stages)stages.Add($"{n}{clock.Elapsed.TotalSeconds:0.00}");if(n=="r")done.Set();}}
    using var p=Process.Start(start)!;p.OutputDataReceived+=(_,e)=>Line(e.Data);p.ErrorDataReceived+=(_,e)=>Line(e.Data);p.BeginErrorReadLine();p.BeginOutputReadLine();
    Thread? t=null;if(beside is not null){t=new(()=>beside());t.Start();}
    done.Wait(120000);p.Kill(true);p.WaitForExit();t?.Join();return string.Join(" ",stages);
}
foreach(string folder in args[1..])
{
    string text=Path.Combine(folder,"text.gguf"),sound=Path.Combine(folder,"sound.gguf");double mb=new FileInfo(sound).Length/1e6;
    Console.WriteLine($"== {folder} {mb:0} MB, {Environment.ProcessorCount} procesadores");
    string Rate(double s)=>$"{s:0.00}s {mb/s:0} MB/s";
    for(int round=1;round<=3;round++)
    {
        void Cold(){Forget(text);Forget(sound);Thread.Sleep(500);}
        Cold();Console.WriteLine($"{round} leer de 4095: {Rate(Seconds(()=>Small(sound,4095)))}");
        Console.WriteLine($"{round} leer de 4095 ya en memoria: {Rate(Seconds(()=>Small(sound,4095)))}");
        foreach(var (hands,block) in new[]{(1,4<<20),(4,4<<20),(8,4<<20),(8,1<<20)}){Cold();Console.WriteLine($"{round} leer {hands} x {block>>20} MB: {Rate(Seconds(()=>Ahead(sound,hands,block)))}");}
        Cold();Console.WriteLine($"{round} motor solo: {Load(text,sound,null)}");
        Cold();Console.WriteLine($"{round} motor con lectura por delante: {Load(text,sound,()=>Ahead(sound,4,4<<20))}");
        Console.WriteLine($"{round} motor ya en memoria: {Load(text,sound,null)}");
    }
}
