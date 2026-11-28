using Scout;
using Scout.Core;
using System.Diagnostics;
await CrossDocumentBatchingChecks.Run();
if(args.Length<1){Console.WriteLine("Pasa la ruta del Python con el módulo opcional instalado.");return;}
using var worker=new SemanticWorker(args[0]);using var token=new CancellationTokenSource(TimeSpan.FromMinutes(20));
int progressEvents=0;worker.Progress=phase=>{progressEvents++;Console.WriteLine("Etapa: "+phase);};
var info=await worker.Info(token.Token);Console.WriteLine($"Backend: {info.Model}@{info.Revision}; {info.Dimension} dimensiones");
var docs=new[]{"title: safety.c | text: El sistema IGNIS corta la alimentación eléctrica del reactor cuando detecta una temperatura demasiado alta.","title: suelo.md | text: SIMA mide humedad del suelo para decidir cuándo regar los cultivos.","title: recibo.txt | text: La factura describe el importe de una compra de libros y sus impuestos."};
var timer=Stopwatch.StartNew();var vectors=await worker.Embed(docs,"document",token.Token);Console.WriteLine($"Documentos codificados en {timer.Elapsed.TotalSeconds:F2} s");
timer.Restart();var query=(await worker.Embed(new[]{"Dónde se interrumpe la energía por sobrecalentamiento"},"query",token.Token))[0];
Console.WriteLine($"Consulta codificada en {timer.Elapsed.TotalMilliseconds:F0} ms");
for(int i=0;i<vectors.Length;i++)Console.WriteLine($"Similitud documento {i}: {SemanticMath.Dot(query,vectors[i]):F5}");
if(SemanticMath.Dot(query,vectors[0])<=SemanticMath.Dot(query,vectors[1]))throw new Exception("La recuperación semántica no distinguió los dos documentos de prueba.");
if(vectors.Any(v=>v.Length!=256||v.Any(x=>!float.IsFinite(x))))throw new Exception("Vectores inválidos.");
var temp=Path.Combine(Path.GetTempPath(),"ScoutEG2-"+Guid.NewGuid());Directory.CreateDirectory(temp);
try{
 var store=new SemanticStore(Path.Combine(temp,"semantic.sqlite"));
 for(int i=0;i<docs.Length;i++)store.Put(new(Path.Combine(temp,$"doc{i}.txt"),$"doc{i}.txt",temp,1,docs[i].Length),info.Profile!,new[]{docs[i]},new[]{vectors[i]},256);
 var result=store.Search(query,info.Profile!,256,null,token.Token);
 if(result[0].Hit.Title!="doc0.txt")throw new Exception("El índice no recuperó el documento esperado.");
 if(progressEvents==0)throw new Exception("No se recibieron eventos de progreso del modelo.");
 Console.WriteLine("PASS eventos de progreso sin corromper el protocolo JSON.");
 Console.WriteLine("PASS integración real C# → Python → EmbeddingGemma 2 → SQLite → búsqueda.");
}finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(temp,true);}
