using Scout;
using System.Text.Json;
internal static partial class Program
{
 static async Task Multimodal(string server,string model,string projector,string folder,string device,string projectorDevice="none")
 {
  using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(12));var token=deadline.Token;
  var runtime=await LlamaPinnedRuntime.CreateAsync(server,model,token);
  float[] baseline;
  var options=runtime.CreateOptions(device) with{StartupTimeout=TimeSpan.FromMinutes(3),RequestTimeout=TimeSpan.FromMinutes(3)};
  await using(var text=new LlamaEmbeddingBackend(options))baseline=(await text.EmbedAsync(new[]{"payment declined error"},EmbeddingInputKind.SearchQuery,token)).Vectors[0];
  object logGate=new();string log=Path.Combine(folder,"..","native-server-"+device+"-"+projectorDevice+".log");File.WriteAllText(log,"");
  await using var media=new LlamaEmbeddingBackend(options with{Projector=new(projector,LlamaBackendOptions.PinnedProjectorSha256),ProjectorDevice=projectorDevice},info=>new LlamaEmbeddingBackend.OwnedLlamaProcess(info,line=>{lock(logGate){File.AppendAllText(log,line+Environment.NewLine);}},memoryBytes:LlamaEmbeddingBackend.NativeMemoryBudget(device!="none"),cpuPercent:50),()=>new System.Net.Http.HttpClientHandler{UseProxy=false,AllowAutoRedirect=false});
  float Dot(float[] a,float[] b)=>(float)a.Zip(b,(x,y)=>(double)x*y).Sum();
  var same=(await media.EmbedAsync(new[]{"payment declined error"},EmbeddingInputKind.SearchQuery,token)).Vectors[0];
  Check(Dot(baseline,same)>.9999,"El proyector conserva el vector de consulta textual (>0.9999)");
  var image=await media.EmbedMediaAsync(await File.ReadAllBytesAsync(Path.Combine(folder,"photo.jpg"),token),NativeMediaKind.Image,token);
  var screen=await media.EmbedMediaAsync(await File.ReadAllBytesAsync(Path.Combine(folder,"screen.png"),token),NativeMediaKind.Image,token);
  var audio=await media.EmbedMediaAsync(await File.ReadAllBytesAsync(Path.Combine(folder,"speech.wav"),token),NativeMediaKind.Audio,token);
  foreach(var result in new[]{image,screen,audio})Check(result.Vectors[0].Length==256&&Math.Abs(Dot(result.Vectors[0],result.Vectors[0])-1)<1e-5,"Medio real produce vector finito normalizado de 256 dimensiones");
  Check(Dot(image.Vectors[0],screen.Vectors[0])<.99,"Dos imágenes distintas producen embeddings distintos");
  using var reference=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(folder,"vectors.json"),token));
  float[] Reference(string name){var v=reference.RootElement.GetProperty("vectors").GetProperty(name).EnumerateArray().Take(256).Select(x=>x.GetSingle()).ToArray();var norm=Math.Sqrt(v.Sum(x=>(double)x*x));return v.Select(x=>(float)(x/norm)).ToArray();}
  float queryAgreement=Dot(same,Reference("query")),audioAgreement=Dot(audio.Vectors[0],Reference("speech"));
  Check(queryAgreement>.999,"Consulta coincide con referencia independiente de DigUp (>0.999)");
  Check(audioAgreement>.999,"Audio coincide con referencia independiente de DigUp (>0.999)");
  var warmImage=new List<double>();var warmAudio=new List<double>();
  for(int n=0;n<2;n++)
  {
   var warm=await media.EmbedMediaAsync(await File.ReadAllBytesAsync(Path.Combine(folder,"photo.jpg"),token),NativeMediaKind.Image,token);warmImage.Add(warm.Metrics.Request.TotalMilliseconds);
   var speech=await media.EmbedMediaAsync(await File.ReadAllBytesAsync(Path.Combine(folder,"speech.wav"),token),NativeMediaKind.Audio,token);warmAudio.Add(speech.Metrics.Request.TotalMilliseconds);
   Check(Dot(warm.Vectors[0],image.Vectors[0])>.9999&&Dot(speech.Vectors[0],audio.Vectors[0])>.9999,"Repetición caliente conserva los vectores multimedia (>0.9999)");
  }
  await File.WriteAllTextAsync(Path.Combine(folder,"..","native-vectors-"+device+"-"+projectorDevice+".json"),JsonSerializer.Serialize(new{image=image.Vectors[0],screen=screen.Vectors[0],audio=audio.Vectors[0],query=same}),token);
  await File.WriteAllTextAsync(Path.Combine(folder,"..","native-warm-"+device+"-"+projectorDevice+".json"),JsonSerializer.Serialize(new{device,projectorDevice,image_ms=warmImage,audio_ms=warmAudio}),token);
  var report=new{status="PASS",device,projector_device=projectorDevice,commit_budget_bytes=media.CommitBudgetBytes,checks,query_projector_cosine=Dot(baseline,same),query_reference_cosine=queryAgreement,audio_reference_cosine=audioAgreement,image_pair_cosine=Dot(image.Vectors[0],screen.Vectors[0]),image_ms=image.Metrics.Request.TotalMilliseconds,audio_ms=audio.Metrics.Request.TotalMilliseconds,text_profile=media.Profile.Id,media_profile=media.MediaProfileId};
  await File.WriteAllTextAsync(Path.Combine(folder,"..","native-media-smoke-"+device+"-"+projectorDevice+".json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}),token);
  Console.WriteLine(JsonSerializer.Serialize(report));
 }
}
