using Scout;
if(args.Length!=1)throw new ArgumentException("Pasa la ruta de Python (sin dependencias de ML).");
int count=0;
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
