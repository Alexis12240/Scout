using Scout;
if(args.Length!=1)throw new ArgumentException("Pasa la ruta de Python (sin dependencias de ML).");
int count=0;
using(var worker=new SemanticWorker(args[0]){DevicePolicy="slow-query"})
{
    await worker.Info(CancellationToken.None);var pid=worker.ProcessId;
    using var cancelledQuery=new CancellationTokenSource(100);bool cancelled=false;
    try{await worker.Embed(new[]{"cancel this query"},"query",cancelledQuery.Token);}catch(OperationCanceledException){cancelled=true;}
    var next=await worker.Embed(new[]{"next query"},"query",CancellationToken.None);
    if(!cancelled||worker.ProcessId!=pid||next.Length!=1||next[0][0]!=1)throw new Exception("Cancelled reference query did not drain and preserve protocol.");
    Console.WriteLine("PASS cancelled reference query drains matching reply and preserves process/protocol");
}
foreach(var fault in new[]{"id","json","eof","error","cancel"})
{
 using var worker=new SemanticWorker(args[0]){DevicePolicy=fault};
 using var token=new CancellationTokenSource(fault=="cancel"?TimeSpan.FromMilliseconds(300):TimeSpan.FromSeconds(10));
 bool rejected=false;
 try{await worker.Info(token.Token);}catch(Exception){rejected=true;}
 if(!rejected||worker.ProcessId is not null)throw new Exception("Worker no se limpió tras "+fault);
 Console.WriteLine("PASS fallo y limpieza: "+fault);count++;
 worker.DevicePolicy="CPU";
 var result=await worker.Info(CancellationToken.None);
 if(!result.Ok||worker.ProcessId is null||result.Profile!="fixture")throw new Exception("No se recuperó tras "+fault);
 Console.WriteLine("PASS reinicio correcto tras "+fault);count++;
}
Console.WriteLine($"{count} comprobaciones de protocolo y recuperación aprobadas.");
bool? battery=false;var now=DateTimeOffset.UtcNow;
using(var worker=new SemanticWorker(args[0]){DevicePolicy="Auto",ReadOnBattery=()=>battery,Clock=()=>now})
{
 var first=await worker.Info(CancellationToken.None);var gpuPid=worker.ProcessId;
 if(first.Device!="cuda")throw new Exception("Auto AC no seleccionó GPU de fixture.");
 battery=true;now=now.AddSeconds(5);await worker.Info(CancellationToken.None);
 if(worker.ProcessId!=gpuPid)throw new Exception("Cambio transitorio reinició el worker.");
 now=now.AddSeconds(26);var cpu=await worker.Info(CancellationToken.None);var cpuPid=worker.ProcessId;
 if(cpu.Device!="cpu"||cpuPid==gpuPid||cpu.Profile!=first.Profile)throw new Exception("Transición batería no conservó perfil entre solicitudes.");
 battery=null;now=now.AddSeconds(40);await worker.Info(CancellationToken.None);
 if(worker.ProcessId!=cpuPid)throw new Exception("Alimentación desconocida alteró el dispositivo.");
 battery=false;await worker.Info(CancellationToken.None);now=now.AddSeconds(11);var restored=await worker.Info(CancellationToken.None);
 if(restored.Device!="cuda"||worker.ProcessId==cpuPid||restored.Profile!=first.Profile)throw new Exception("No recuperó GPU al reconectar AC.");
 Console.WriteLine("PASS Auto: batería/AC estables reinician entre solicitudes, perfil igual; eventos transitorios/desconocidos no reinician.");
}
using(var worker=new SemanticWorker(args[0]){DevicePolicy="CPU",ReadOnBattery=()=>battery,Clock=()=>now})
{
 await worker.Info(CancellationToken.None);var pid=worker.ProcessId;battery=true;now=now.AddMinutes(2);await worker.Info(CancellationToken.None);
 if(worker.ProcessId!=pid)throw new Exception("Selección manual cambió con alimentación.");
 Console.WriteLine("PASS CPU manual conserva el proceso aunque cambie alimentación.");
}

for(int race=0;race<10;race++)
{
    var retiring=new SemanticWorker(args[0]){DevicePolicy="CPU"};
    var pending=retiring.Info(CancellationToken.None);retiring.Dispose();
    try{await pending.WaitAsync(TimeSpan.FromSeconds(10));}catch{}
    if(retiring.ProcessId is not null)throw new Exception("Disposed Python worker admitted a late process");
}
Console.WriteLine("PASS disposal fences pending Python process creation without an orphan");
