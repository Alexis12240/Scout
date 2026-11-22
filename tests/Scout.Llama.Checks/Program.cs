using System.Diagnostics;
using System.IO.Compression;
using System.Net;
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
   var factory=new Fixture(options);
   await using(var backend=factory.Backend())
   {
    var query=await backend.EmbedAsync(new[]{"buscar firmware","otra consulta"},EmbeddingInputKind.SearchQuery,CancellationToken.None);
    Check(query.Vectors.Length==2&&query.Vectors[0].Length==256&&Math.Abs(query.Vectors[0].Sum(x=>(double)x*x)-1)<1e-6,"Reordena índices y normaliza first256 en L2");
    Check(query.Vectors[0][0]>query.Vectors[0][1]&&query.Vectors[1][1]>query.Vectors[1][0],"La posición de cada vector corresponde al índice, no al orden HTTP");
    Check(factory.SentInputs[0]=="task: search result | query: buscar firmware","Mantiene prefijo de consulta exacto");
    await backend.EmbedAsync(new[]{EmbeddingText.Document("Título","Contenido")},EmbeddingInputKind.Document,CancellationToken.None);
    Check(factory.LastInput![0]=="title: Título | text: Contenido","Documento conserva título y entrada preparada sin prefijo duplicado");
    await backend.EmbedAsync(new[]{"código"},EmbeddingInputKind.CodeQuery,CancellationToken.None);
    Check(factory.LastInput![0]=="task: code retrieval | query: código","Mantiene prefijo de consulta de código");
    Check(factory.Processes.Count==1&&factory.HealthCalls==1&&factory.Authenticated&&factory.LoopbackOnly,"Reutiliza exclusivamente su proceso supervisado y HTTP loopback autenticado");
    var info=factory.StartInfo!;string[] args=info.ArgumentList.ToArray();
    Check(!info.UseShellExecute&&info.CreateNoWindow&&args[Array.IndexOf(args,"--device")+1]=="Vulkan1"&&args.Contains("--no-webui")&&args[Array.IndexOf(args,"--pooling")+1]=="mean"&&!args.Contains(info.Environment["LLAMA_API_KEY"]!),"Argumentos fijados, sin shell/UI/clave en línea de comandos");
    Check(query.ProfileId==backend.Profile.Id&&!query.ProfileId.Contains("text-f32")&&query.Metrics.PromptTokens==46,"Cada tanda lleva perfil experimental independiente y métricas");
    Check(factory.TokenizeCalls==4&&factory.MaxInputPerHttp==1,"Preflight de tokens y una entrada por HTTP evitan overflow del microlote");
    await backend.EmbedAsync(new[]{"a landscape"},EmbeddingInputKind.MultimodalQuery,CancellationToken.None);
    Check(factory.LastInput![0]=="a landscape","Cross-modal similarity keeps raw query text without document-search instruction");
    var parallel=await Task.WhenAll(Enumerable.Range(0,3).Select(_=>backend.EmbedAsync(new[]{"x"},EmbeddingInputKind.Document,CancellationToken.None)));
    Check(factory.MaxActive==1,"Serializa solicitudes del mismo proceso");
   }
   Check(factory.Processes.Single().Disposed==1,"Dispose libera una vez el proceso del adaptador");
   await using(var cpu=new Fixture(options with{Device="none"}).Backend())
   await using(var amd=new Fixture(options with{Device="Vulkan0"}).Backend())
   await using(var cuda=new Fixture(options with{Device="CUDA0"}).Backend())
   {
    Check(cpu.Profile.Id==amd.Profile.Id&&amd.Profile.Id==cuda.Profile.Id,"Dispositivo explícito no altera identidad del mismo GGUF/perfil");
    var args=cpu.BuildStartInfo(12345).ArgumentList.ToArray();Check(args[Array.IndexOf(args,"-ngl")+1]=="0","CPU explícita no solicita capas GPU");
   }
   await using(var first=new Fixture(options).Backend())
   await using(var changed=new Fixture(options with{Model=Artifact("another.fixture","another GGUF")}).Backend())
   await using(var context=new Fixture(options with{ContextTokens=8192}).Backend())
    Check(first.Profile.Id!=changed.Profile.Id&&first.Profile.Id!=context.Profile.Id,"Cambiar artefacto o política de contexto separa perfiles");
   await Expect<ArgumentException>(()=>Task.FromResult(new Fixture(options with{Device="http://remote/"}).Backend()),"Rechaza dispositivo no explícito");
   var wrongHash=new Fixture(options with{Model=options.Model with{Sha256=new string('0',64)}});
   await using(var backend=wrongHash.Backend())await Expect<InvalidDataException>(()=>backend.StartAsync(CancellationToken.None),"Rechaza SHA de modelo incorrecto antes de arrancar");
   Check(wrongHash.Processes.Count==0,"No ejecuta artefactos sin verificar");
   var wrongRuntime=new Fixture(options with{Server=options.Server with{Sha256=new string('0',64)}});
   await using(var backend=wrongRuntime.Backend())await Expect<InvalidDataException>(()=>backend.StartAsync(CancellationToken.None),"Rechaza SHA del ejecutable incorrecto");
   var wrongDependency=new Fixture(options with{RuntimeDependencies=new[]{options.RuntimeDependencies[0] with{Sha256=new string('0',64)}}});
   await using(var backend=wrongDependency.Backend())await Expect<InvalidDataException>(()=>backend.StartAsync(CancellationToken.None),"Rechaza SHA de dependencia nativa incorrecto");
   var projectorFixture=new Fixture(options with{Projector=Artifact("projector.fixture","pinned projector bytes")});
   await using(var media=projectorFixture.Backend())
   await using(var textOnly=new Fixture(options).Backend())
   {
    await media.StartAsync(CancellationToken.None);var info=projectorFixture.StartInfo!;var args=info.ArgumentList.ToArray();
    Check(info.Environment["LLAMA_MEDIA_MARKER"]=="<__media__>"&&args.Contains("--mmproj"),"Fija explícitamente el marcador multimedia y carga el proyector verificado");
    Check(args.Contains("--no-mmproj-offload")&&args[Array.IndexOf(args,"--image-max-tokens")+1]=="280","Proyector CPU explícito y presupuesto de imagen acotado");
    Check(media.Profile.Id==textOnly.Profile.Id&&media.MediaProfileId!=media.Profile.Id,"Conserva perfil textual y separa contrato de medios");
   }
   var invalidProjector=new Fixture(options with{Projector=options.Model with{Sha256=new string('0',64)}});
   await using(var media=invalidProjector.Backend())await Expect<InvalidDataException>(()=>media.StartAsync(CancellationToken.None),"Rechaza proyector alterado antes de ejecutar");
   Check(invalidProjector.Processes.Count==0,"No lanza servidor con proyector sin verificar");
   foreach(string invalid in new[]{"duplicate","missing","dimension","zero","tail-infinite","wrong-model","overbudget","bad-tokenizer"})
   {
    var fixture=new Fixture(options){Mode=invalid};await using var backend=fixture.Backend();
    await Expect<InvalidDataException>(()=>backend.EmbedAsync(new[]{"a","b"},EmbeddingInputKind.Document,CancellationToken.None),"Rechaza respuesta "+invalid);
    Check(fixture.Processes.Single().Disposed==1,"Respuesta inválida cierra proceso: "+invalid);
    if(invalid is "overbudget" or "bad-tokenizer")Check(fixture.SentInputs.Count==0,"Entrada inválida se rechaza antes de inferencia: "+invalid);
   }
   var cancellation=new Fixture(options){Mode="wait"};
   await using(var backend=cancellation.Backend())
   {
    using var cancel=new CancellationTokenSource(100);
    await Expect<OperationCanceledException>(()=>backend.EmbedAsync(new[]{"a"},EmbeddingInputKind.SearchQuery,cancel.Token),"Cancelación interrumpe HTTP de consulta");
    Check(cancellation.Processes.Single().Disposed==0,"Cancelación del usuario conserva el motor verificado");
    cancellation.Mode="valid";await backend.EmbedAsync(new[]{"a"},EmbeddingInputKind.Document,CancellationToken.None);
    Check(cancellation.Processes.Count==1,"Tras cancelación reutiliza la misma sesión sin recargar modelo");
   }
   var timeout=new Fixture(options with{RequestTimeout=TimeSpan.FromMilliseconds(50)}){Mode="wait"};
   await using(var backend=timeout.Backend())await Expect<TimeoutException>(()=>backend.EmbedAsync(new[]{"a"},EmbeddingInputKind.Document,CancellationToken.None),"Timeout HTTP acotado se distingue de cancelación");
   Check(timeout.Processes.Single().Disposed==1,"Timeout HTTP libera proceso");
   var starting=new Fixture(options with{StartupTimeout=TimeSpan.FromMilliseconds(50)}){Mode="loading"};
   await using(var backend=starting.Backend())await Expect<TimeoutException>(()=>backend.StartAsync(CancellationToken.None),"Timeout de arranque libera servidor que no alcanza health");
   Check(starting.Processes.Single().Disposed==1,"Fallo de health libera proceso");
   var exit=new Fixture(options){Mode="exit"};
   await using(var backend=exit.Backend())await Expect<InvalidOperationException>(()=>backend.EmbedAsync(new[]{"a"},EmbeddingInputKind.Document,CancellationToken.None),"No acepta respuesta después de salida del proceso supervisado");
   var disposing=new Fixture(options){Mode="wait"};var pending=disposing.Backend();var request=pending.EmbedAsync(new[]{"x"},EmbeddingInputKind.Document,CancellationToken.None);await disposing.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));await pending.DisposeAsync();
   await Expect<OperationCanceledException>(()=>request,"Dispose cancela solicitud activa y espera su limpieza");
   await pending.DisposeAsync();Check(disposing.Processes.Single().Disposed==1,"Dispose repetido no reentra ni deja hijos simulados");
   await Expect<ObjectDisposedException>(()=>pending.StartAsync(CancellationToken.None),"Instancia cerrada no reinicia servidor");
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
    timing=new{fixture="8 documentos sintéticos de 3000 caracteres, 3 pasadas calientes y 5 consultas; no es prueba de calidad ni de indexación completa",batch_seconds=seconds,chunks_per_second=seconds.Select(value=>8/value).ToArray(),prompt_tokens=tokenCounts,query_milliseconds=latencies,query_p50_ms=sorted[2],query_p95_ms=sorted[4],percentile="nearest-rank",includes="preflight tokenize + HTTP + inferencia + validación"};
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
 sealed class FakeProcess : ILlamaServerProcess
 {
  internal bool Exited;internal int Disposed;public bool HasExited=>Exited;public int? Id=>Exited?null:12345;
  public ValueTask DisposeAsync(){Disposed++;Exited=true;return ValueTask.CompletedTask;}
 }
 sealed class Fixture
 {
  readonly LlamaBackendOptions options;internal string Mode="valid";internal ProcessStartInfo? StartInfo;internal readonly List<FakeProcess> Processes=[];internal readonly List<string> SentInputs=[];internal int HealthCalls,MaxActive,active,TokenizeCalls,MaxInputPerHttp;internal bool Authenticated=true,LoopbackOnly=true;internal string[]? LastInput;internal readonly TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
  internal Fixture(LlamaBackendOptions options){this.options=options;}
  internal LlamaEmbeddingBackend Backend()=>new(options,info=>{StartInfo=info;var process=new FakeProcess();Processes.Add(process);return process;},()=>new Handler(this));
  sealed class Handler : HttpMessageHandler
  {
   readonly Fixture fixture;internal Handler(Fixture fixture){this.fixture=fixture;}
   protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
   {
    fixture.LoopbackOnly&=request.RequestUri!.Host=="127.0.0.1"&&request.RequestUri.Scheme=="http";
    fixture.Authenticated&=request.Headers.Authorization?.Parameter==fixture.StartInfo!.Environment["LLAMA_API_KEY"];
    if(request.RequestUri.AbsolutePath=="/health"){fixture.HealthCalls++;return new(fixture.Mode=="loading"?HttpStatusCode.ServiceUnavailable:HttpStatusCode.OK){Content=new StringContent("{\"status\":\"ok\"}")};}
    if(request.RequestUri.AbsolutePath=="/tokenize"){fixture.TokenizeCalls++;string tokenJson=fixture.Mode=="bad-tokenizer"?"{\"tokens\":[\"bad\"]}":JsonSerializer.Serialize(new{tokens=Enumerable.Range(0,fixture.Mode=="overbudget"?4090:23).ToArray()});return new(HttpStatusCode.OK){Content=new StringContent(tokenJson)};}
    fixture.active++;fixture.MaxActive=Math.Max(fixture.active,fixture.MaxActive);fixture.Entered.TrySetResult();
    try
    {
     if(fixture.Mode=="wait")await Task.Delay(Timeout.Infinite,token);
     await Task.Delay(10,token);using var input=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
     fixture.LastInput=input.RootElement.GetProperty("input").EnumerateArray().Select(t=>t.GetString()!).ToArray();
     fixture.SentInputs.AddRange(fixture.LastInput);fixture.MaxInputPerHttp=Math.Max(fixture.MaxInputPerHttp,fixture.LastInput.Length);
     string model=input.RootElement.GetProperty("model").GetString()!;int count=fixture.LastInput.Length;
     if(fixture.Mode=="exit")fixture.Processes.Last().Exited=true;
     var rows=Enumerable.Range(0,count).Reverse().Select(i=>new{index=fixture.Mode=="duplicate"?0:i,embedding=Vector(i)}).ToArray();
     if(fixture.Mode=="missing")rows=rows.Take(0).ToArray();
     if(fixture.Mode=="duplicate")rows=rows.Concat(rows).ToArray();
     string json=JsonSerializer.Serialize(new{model=fixture.Mode=="wrong-model"?"another-profile":model,data=rows,usage=new{prompt_tokens=23}});
     if(fixture.Mode=="tail-infinite")json=json.Replace(",12345]",",1e999]",StringComparison.Ordinal);
     return new(HttpStatusCode.OK){Content=new StringContent(json,Encoding.UTF8,"application/json")};
    }
    finally{fixture.active--;}
    float[] Vector(int index)
    {
     var vector=Enumerable.Repeat(1f,fixture.Mode=="dimension"?255:fixture.options.NativeDimension).ToArray();
     if(fixture.Mode=="zero")Array.Fill(vector,0f,0,256);else{int marker=fixture.LastInput![0].Contains("otra consulta",StringComparison.Ordinal)?1:index;vector[marker]=marker+2;}
     if(fixture.Mode=="tail-infinite")vector[^1]=12345;return vector;
    }
   }
  }
 }
}
