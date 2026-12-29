using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Scout;

internal static partial class Program
{
 static int checks;
 static void Check(bool condition,string text){if(!condition)throw new Exception(text);checks++;Console.WriteLine("PASS "+text);}
 static async Task Main(string[] cliArgs)
 {
  if(cliArgs.Length is 6 or 7&&cliArgs[0]=="--multimodal"){try{await Multimodal(cliArgs[1],cliArgs[2],cliArgs[3],cliArgs[4],cliArgs[5],cliArgs.Length==7?cliArgs[6]:"none");}catch(Exception ex){Console.Error.WriteLine(ex);Environment.ExitCode=1;}return;}
  if(cliArgs.Length>0&&cliArgs[0]=="--budget-child"){BudgetChild(cliArgs[1]);return;}
  if(cliArgs.Length==6&&cliArgs[0]=="--quantization-queries")
  {
   try
   {
    using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(4));var runtime=await LlamaPinnedRuntime.CreateAsync(cliArgs[1],cliArgs[2],deadline.Token);await using var backend=runtime.CreateBackend(cliArgs[5]);
    var queries=JsonSerializer.Deserialize<string[]>(await File.ReadAllTextAsync(cliArgs[3]))??throw new InvalidDataException();var vectors=new List<float[]>();
    foreach(string query in queries)vectors.Add((await backend.EmbedAsync(new[]{query},EmbeddingInputKind.SearchQuery,deadline.Token)).Vectors[0]);
    await File.WriteAllTextAsync(cliArgs[4],JsonSerializer.Serialize(new{profile=backend.Profile.Id,queries,vectors}));Console.WriteLine($"{vectors.Count} consultas reales para evaluación INT8; sin embeddings de documentos.");
   }
   catch(Exception ex){Console.Error.WriteLine(ex);Environment.ExitCode=1;}
   return;
  }
  if(cliArgs.Length==1&&cliArgs[0]=="--budget"){await BudgetChecks();return;}
  if(cliArgs.Length==4&&cliArgs[0]=="--batch-verify"){await BatchVerify(cliArgs[1],cliArgs[2],cliArgs[3]);return;}
  if(cliArgs.Length==4&&(cliArgs[0]=="--smoke"||cliArgs[0]=="--benchmark")){await Smoke(cliArgs[1],cliArgs[2],cliArgs[3],cliArgs[0]=="--benchmark");return;}
  if(cliArgs.Length!=0)throw new ArgumentException("Uso: sin argumentos (fixtures) o --smoke <serverAbs> <ggufAbs> <none|VulkanN|CUDAN>.");
  string directory=Path.Combine(Path.GetTempPath(),"scout-llama-checks-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
  try
  {
   LlamaArtifact Artifact(string name,string body){string path=Path.Combine(directory,name);File.WriteAllText(path,body);return new(path,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));}
   var options=new LlamaBackendOptions(Artifact("server.fixture","not executable"),Artifact("model.fixture","not GGUF"),"Vulkan1"){RuntimeDependencies=new[]{Artifact("runtime.fixture","dependency")}};

   Check(EmbeddingText.Prepare("buscar firmware",EmbeddingInputKind.SearchQuery)=="task: search result | query: buscar firmware","Mantiene prefijo de consulta exacto");
   Check(EmbeddingText.Prepare(EmbeddingText.Document("Título","Contenido"),EmbeddingInputKind.Document)=="title: Título | text: Contenido","Documento conserva título y entrada preparada sin prefijo duplicado");
   Check(EmbeddingText.Prepare("código",EmbeddingInputKind.CodeQuery)=="task: code retrieval | query: código","Mantiene prefijo de consulta de código");
   Check(EmbeddingText.Prepare("a landscape",EmbeddingInputKind.MultimodalQuery)=="a landscape","Cross-modal similarity keeps raw query text without document-search instruction");

   await using(var cpu=new NativeWorkerBackend(options with{Device="none"}))
   await using(var amd=new NativeWorkerBackend(options with{Device="Vulkan0"}))
   await using(var cuda=new NativeWorkerBackend(options with{Device="CUDA0"}))
   {
    Check(cpu.Profile.Id==amd.Profile.Id&&amd.Profile.Id==cuda.Profile.Id,"Dispositivo explícito no altera identidad del mismo GGUF/perfil");
    Check(LlamaRuntimeContracts.HasCudaBackend(options with{Device="CUDA0"})&&!LlamaRuntimeContracts.HasCudaBackend(options),"HasCudaBackend identifica runtime CUDA explícitamente");
    Check(cpu.CommitBudgetBytes==2L*1024*1024*1024&&cuda.CommitBudgetBytes==4L*1024*1024*1024,"CommitBudgetBytes asigna 2 GiB en CPU/Vulkan y 4 GiB en CUDA");
   }
   await using(var first=new NativeWorkerBackend(options))
   await using(var changed=new NativeWorkerBackend(options with{Model=Artifact("another.fixture","another GGUF")}))
   await using(var context=new NativeWorkerBackend(options with{ContextTokens=8192}))
    Check(first.Profile.Id!=changed.Profile.Id&&first.Profile.Id!=context.Profile.Id,"Cambiar artefacto o política de contexto separa perfiles");
   await Expect<ArgumentException>(()=>Task.FromResult(new NativeWorkerBackend(options with{Device="http://remote/"})),"Rechaza dispositivo no explícito");
   await Expect<ArgumentException>(()=>Task.FromResult(new NativeWorkerBackend(options with{ProjectorDevice="http://remote/"})),"Rechaza dispositivo de proyector no explícito");
   await Expect<ArgumentOutOfRangeException>(()=>Task.FromResult(new NativeWorkerBackend(options with{NativeDimension=128})),"Rechaza dimensión nativa fuera de rango");
   await Expect<ArgumentOutOfRangeException>(()=>Task.FromResult(new NativeWorkerBackend(options with{Threads=0})),"Rechaza hilos fuera de rango");

   await LlamaRuntimeContracts.VerifyArtifact(options.Model,CancellationToken.None);
   await Expect<InvalidDataException>(()=>LlamaRuntimeContracts.VerifyArtifact(options.Model with{Sha256=new string('0',64)},CancellationToken.None),"Rechaza SHA de modelo incorrecto antes de arrancar");
   await Expect<InvalidDataException>(()=>LlamaRuntimeContracts.VerifyArtifact(options.Server with{Sha256=new string('0',64)},CancellationToken.None),"Rechaza SHA del ejecutable incorrecto");
   await Expect<InvalidDataException>(()=>LlamaRuntimeContracts.VerifyArtifact(options.RuntimeDependencies[0] with{Sha256=new string('0',64)},CancellationToken.None),"Rechaza SHA de dependencia nativa incorrecto");

   var once=Artifact("once.fixture","contenido original");var seen=(await LlamaRuntimeContracts.VerifyArtifacts([once],CancellationToken.None)).Single();
   var seenDate=File.GetLastWriteTimeUtc(once.Path);
   using(new FileStream(once.Path,FileMode.Open,FileAccess.Read,FileShare.None))
    Check((await LlamaRuntimeContracts.VerifyArtifacts([once],CancellationToken.None)).Single()==seen,"Un archivo ya comprobado y sin cambios no se vuelve a leer");
   File.WriteAllText(once.Path,"contenido alterado");File.SetLastWriteTimeUtc(once.Path,seenDate.AddSeconds(1));
   await Expect<InvalidDataException>(()=>LlamaRuntimeContracts.VerifyArtifacts([once],CancellationToken.None),"Un archivo del mismo tamaño que cambió después de comprobarse se vuelve a leer y se rechaza");
   await Expect<InvalidDataException>(()=>LlamaRuntimeContracts.VerifyArtifacts([once],CancellationToken.None,[seen]),"El proceso del motor no acepta la comprobación de Scout si el archivo ya es otro");
   await Expect<InvalidDataException>(()=>LlamaRuntimeContracts.VerifyArtifacts([options.Model with{Sha256=new string('0',64)}],CancellationToken.None),"Una comprobación anterior no vale para otra huella");

   var projectorOptions=options with{Projector=Artifact("projector.fixture","pinned projector bytes")};
   await using(var media=new NativeWorkerBackend(projectorOptions))
   await using(var textOnly=new NativeWorkerBackend(options))
   {
    Check(media.HasProjector&&!textOnly.HasProjector,"HasProjector refleja el proyector multimodal configurado");
    string mediaId=LlamaRuntimeContracts.MediaProfileId(media.Profile.Id,projectorOptions.Projector!.Sha256);
    Check(media.Profile.Id==textOnly.Profile.Id&&mediaId!=media.Profile.Id,"Conserva perfil textual y separa contrato de medios");
    Check(LlamaRuntimeContracts.NativeMemoryBudget(multimodalGpu:true,cudaBackend:false)==3L*1024*1024*1024,"Multimodal GPU asigna 3 GiB sin CUDA");
    Check(LlamaRuntimeContracts.NativeMemoryBudget(multimodalGpu:true,cudaBackend:true)==5L*1024*1024*1024,"Multimodal CUDA asigna 5 GiB");
   }
   await Expect<InvalidDataException>(()=>LlamaRuntimeContracts.VerifyArtifact(options.Model with{Sha256=new string('0',64)},CancellationToken.None),"Rechaza proyector alterado antes de ejecutar");

   const string listed="Available devices:\n  Vulkan0: AMD Radeon(TM) Graphics (8143 MiB, 7735 MiB free)\n  Vulkan1: NVIDIA GeForce RTX 3060 Laptop GPU (5994 MiB, 5226 MiB free)\n";
   var devices=LlamaPinnedRuntime.ParseDevices(listed);
   Check(devices.Count==2&&devices[0].Id=="Vulkan0"&&devices[0].Name=="AMD Radeon(TM) Graphics"&&devices[1].Name=="NVIDIA GeForce RTX 3060 Laptop GPU","Parser conserva IDs/nombres reales sin atribuir memoria compartida o clase de GPU");
   int enumerations=0;var runtime=new LlamaPinnedRuntime(options,(info,token)=>{enumerations++;Check(info.ArgumentList.Count==1&&info.ArgumentList[0]=="--list-devices"&&!info.UseShellExecute&&info.CreateNoWindow,"Enumeración explícita no carga modelo ni abre UI");return Task.FromResult(listed);});
   await runtime.EnumerateDevicesAsync(CancellationToken.None);await runtime.EnumerateDevicesAsync(CancellationToken.None);Check(enumerations==1,"Enumeración cacheada evita despertar GPU en cada petición");
   Check(runtime.CreateOptions("Vulkan0").Device=="Vulkan0"&&runtime.CreateOptions("none").Device=="none","Fábrica conserva elección explícita sin inventar Auto");
   await Expect<ArgumentException>(()=>LlamaPinnedRuntime.CreateAsync("relative","relative",CancellationToken.None),"Fábrica rechaza rutas implícitas");
   Check(!LlamaPinnedRuntime.TryFindKnownEvaluation(directory,out _,out _,4),"Búsqueda conocida no recorre más de tres ancestros");
   await RunBinaryProtocolChecks(options);
   Console.WriteLine($"{checks} comprobaciones llama.cpp aprobadas; no se ejecutó servidor, modelo o GPU real.");
  }
  finally{foreach(string file in Directory.EnumerateFiles(directory))File.Delete(file);Directory.Delete(directory);}
 }
 static async Task Smoke(string server,string model,string device,bool benchmark=false)
 {
  using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(6));
  var runtime=await LlamaPinnedRuntime.CreateAsync(server,model,deadline.Token);
  var backend=runtime.CreateBackend(device);int? processId=null;bool cleaned=false;object? evidence=null;Exception? failure=null;
  ConsoleCancelEventHandler cancel=(_,e)=>{e.Cancel=true;deadline.Cancel();};Console.CancelKeyPress+=cancel;
  try
  {
   await backend.StartAsync(deadline.Token);processId=backend.ProcessId;
   var document=await backend.EmbedAsync(new[]{EmbeddingText.Document("Prueba aislada","Un documento breve sobre sensores y firmware de un microcontrolador.")},EmbeddingInputKind.Document,deadline.Token);
   var query=await backend.EmbedAsync(new[]{"código para los sensores del microcontrolador"},EmbeddingInputKind.SearchQuery,deadline.Token);
   double Norm(float[] vector)=>Math.Sqrt(vector.Sum(x=>(double)x*x));
   if(document.ProfileId!=query.ProfileId||document.Vectors[0].Length!=256||query.Vectors[0].Length!=256||Math.Abs(Norm(document.Vectors[0])-1)>1e-5||Math.Abs(Norm(query.Vectors[0])-1)>1e-5)throw new InvalidDataException("Smoke no produjo vectores compatibles y normalizados.");
   object? timing=null;
   if(benchmark)
   {
    string text=string.Concat(Enumerable.Repeat("Control de sensores, firmware y reconexión de una red de microcontroladores. ",45))[..3000];
    string[] inputs=Enumerable.Range(0,8).Select(i=>EmbeddingText.Document("Documento sintético "+i,text)).ToArray();
    var seconds=new List<double>();var tokenCounts=new List<long?>();
    for(int pass=0;pass<3;pass++)
    {
     var watch=Stopwatch.StartNew();var batch=await backend.EmbedAsync(inputs,EmbeddingInputKind.Document,deadline.Token);seconds.Add(watch.Elapsed.TotalSeconds);tokenCounts.Add(batch.Metrics.PromptTokens);
     if(batch.ProfileId!=backend.Profile.Id||batch.Vectors.Length!=inputs.Length||batch.Vectors.Any(v=>v.Length!=256||Math.Abs(Norm(v)-1)>1e-5))throw new InvalidDataException("Benchmark devolvió vectores inválidos.");
    }
    var latencies=new List<double>();
    for(int pass=0;pass<5;pass++){var watch=Stopwatch.StartNew();await backend.EmbedAsync(new[]{"Buscar firmware que reconecta los sensores"},EmbeddingInputKind.SearchQuery,deadline.Token);latencies.Add(watch.Elapsed.TotalMilliseconds);}
    var sorted=latencies.OrderBy(x=>x).ToArray();
    timing=new{fixture="8 documentos sintéticos de 3000 caracteres, 3 pasadas calientes y 5 consultas; no es prueba de calidad ni de indexación completa",batch_seconds=seconds,chunks_per_second=seconds.Select(value=>8/value).ToArray(),prompt_tokens=tokenCounts,query_milliseconds=latencies,query_p50_ms=sorted[2],query_p95_ms=sorted[4],percentile="nearest-rank",includes="IPC binario + inferencia + validación"};
   }
   evidence=new{document_dimension=document.Vectors[0].Length,query_dimension=query.Vectors[0].Length,document_norm=Norm(document.Vectors[0]),query_norm=Norm(query.Vectors[0]),profile=backend.Profile,dependency_count=runtime.CreateOptions(device).RuntimeDependencies.Count,timing};
  }
  catch(Exception ex){failure=ex;}
  finally
  {
   Console.CancelKeyPress-=cancel;await backend.DisposeAsync();
   if(processId is int pid){try{using var process=Process.GetProcessById(pid);cleaned=process.HasExited;}catch(ArgumentException){cleaned=true;}}else cleaned=true;
  }
  Console.WriteLine(JsonSerializer.Serialize(new{kind=benchmark?"llama-synthetic-adapter-benchmark":"llama-real-protocol-smoke",benchmark,device_requested=device,server_pid=processId,process_exited=cleaned,success=failure is null&&cleaned,evidence,error=failure?.Message},new JsonSerializerOptions{WriteIndented=true}));
  if(failure is not null)throw new InvalidOperationException("Prueba real falló tras limpiar su proceso.",failure);
  if(!cleaned)throw new InvalidOperationException("El proceso de prueba permanece activo después de Dispose.");
 }
 static async Task Expect<T>(Func<Task> action,string text) where T:Exception
 {try{await action();}catch(T){Check(true,text);return;}throw new Exception("No rechazó: "+text);}
}
