using Scout;
using Scout.Core;
using System.Text.Json;
using System.Security.Cryptography;

internal static class Program
{
 static int count;
 static void Check(bool value,string message){if(!value)throw new Exception(message);count++;Console.WriteLine("PASS "+message);}
 static async Task<int> Main(string[] args)
 {
  int? worker=MediaVisualWorker.TryRun(args);if(worker.HasValue)return worker.Value;
  if(args.Length==1&&args[0]=="--offline")
  {
   // Regression (#22): SliceWaveWindows produces valid 44-byte RIFF PCM WAV windows over a contiguous block.
   int dataBytes = 65 * 16000 * 2;
   var wav = new byte[44 + dataBytes];
   wav[0]=(byte)'R';wav[1]=(byte)'I';wav[2]=(byte)'F';wav[3]=(byte)'F';
   System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(4,4),(uint)(36+dataBytes));
   wav[8]=(byte)'W';wav[9]=(byte)'A';wav[10]=(byte)'V';wav[11]=(byte)'E';
   wav[12]=(byte)'f';wav[13]=(byte)'m';wav[14]=(byte)'t';wav[15]=(byte)' ';
   System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(16,4),16);
   System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(20,2),1);
   System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(22,2),1);
   System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(24,4),16000);
   System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(28,4),32000);
   System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(32,2),2);
   System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(wav.AsSpan(34,2),16);
   wav[36]=(byte)'d';wav[37]=(byte)'a';wav[38]=(byte)'t';wav[39]=(byte)'a';
   System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(40,4),(uint)dataBytes);
   for(int i=44;i<wav.Length;i+=2)System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(i,2),1000);
   var windows = NativeMediaReader.SliceWaveWindows(wav, chunkStart: 0, limit: 65, hopSeconds: 25, windowSeconds: 30).ToList();
   Check(windows.Count==3 && Math.Abs(windows[0].Start-0)<0.01 && Math.Abs(windows[1].Start-25)<0.01 && Math.Abs(windows[2].Start-50)<0.01
    && windows.All(w=>!NativeMediaReader.IsSilentWave(w.Bytes)),
    $"NativeMediaReader.SliceWaveWindows emits valid overlapping non-silent WAV slices (count={windows.Count})");
   return 0;
  }
  if(args.Length>=2&&args[0]=="--pdf-compatibility")
  {
   var file=new FileInfo(args[1]);byte[] before=SHA256.HashData(await File.ReadAllBytesAsync(file.FullName));
   NativePdfTools? pdf=null;if(args.Length>2){using var manifest=JsonDocument.Parse(File.ReadAllText(args[2]));pdf=manifest.RootElement.GetProperty("Pdf").Deserialize<NativePdfTools>();}
   int expected=pdf is null?2:20;
   var reader=new NativeMediaReader(new MediaOptions{MaxPages=expected,MaxPixels=20_000_000},Environment.ProcessPath!,new MediaArtifact(),new MediaArtifact(),pdf);
   var pieces=new List<NativeMediaPiece>();await foreach(var piece in reader.Read(new(file.FullName,file.Name,file.DirectoryName!,file.LastWriteTimeUtc.Ticks,file.Length),CancellationToken.None))pieces.Add(piece);
   Check(pieces.Count==expected&&pieces.Select(p=>p.Page).SequenceEqual(Enumerable.Range(1,expected).Select(n=>(int?)n)),"PDF AES-256 real conserva todas las páginas previstas y sus coordenadas");
   Check(pieces.All(p=>p.Bytes.Length>12),"PDF previamente rechazado produce derivados visuales reales");
   Check(reader.Coverage=="partial"&&(reader.Detail.Contains("normalización temporal")||reader.Detail.Contains("lector PDF alternativo")),"Normalización compatible declara su cobertura y procedencia");
   byte[] after=SHA256.HashData(await File.ReadAllBytesAsync(file.FullName));Check(before.SequenceEqual(after),"Original cifrado permanece idéntico byte por byte");
   if(pdf is not null)
   {
    async Task RejectTools(NativePdfTools invalid,string message)
    {
     bool rejected=false;try{var invalidReader=new NativeMediaReader(new MediaOptions{MaxPages=1},Environment.ProcessPath!,new(),new(),invalid);await foreach(var piece in invalidReader.Read(new(file.FullName,file.Name,file.DirectoryName!,file.LastWriteTimeUtc.Ticks,file.Length),CancellationToken.None)){} }catch(IOException){rejected=true;}Check(rejected,message);
    }
    var badHash=new Dictionary<string,string>(pdf.Libraries);badHash[badHash.Keys.First()]=new string('0',64);await RejectTools(pdf with{Libraries=badHash},"Biblioteca PDF con hash distinto se rechaza antes de renderizar");
    var missing=new Dictionary<string,string>(pdf.Libraries);missing.Remove(missing.Keys.First());await RejectTools(pdf with{Libraries=missing},"Conjunto de DLL distinto del manifiesto también se rechaza");
   }
   Console.WriteLine(JsonSerializer.Serialize(new{status="PASS",checks=count,reader.Coverage,reader.Detail}));return 0;
  }
  if(args.Length!=2)throw new ArgumentException("<fixturesAbs> <media-tools.jsonAbs>");
  string folder=Path.GetFullPath(args[0]);using var tools=JsonDocument.Parse(File.ReadAllText(args[1]));
  var ffmpeg=tools.RootElement.GetProperty("Ffmpeg").Deserialize<MediaArtifact>()!;var ffprobe=tools.RootElement.GetProperty("Ffprobe").Deserialize<MediaArtifact>()!;
  using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(4));var token=timeout.Token;
  var options=new MediaOptions{MaxPages=1,MaxSeconds=6,MaxPixels=20_000_000};
  var configuredPdf=tools.RootElement.TryGetProperty("Pdf",out var pdfConfig)?pdfConfig.Deserialize<NativePdfTools>():null;
  var reports=new List<object>();
  foreach(var (name,channel) in new[]{("photo.jpg","image_visual"),("mixed.pdf","pdf_visual"),("speech.wav","audio_native"),("silent.wav",""),("clip.mp4","video_frame")})
  {
   var info=new FileInfo(Path.Combine(folder,name));var doc=new IndexedDocument(info.FullName,name,folder,info.LastWriteTimeUtc.Ticks,info.Length);
   var reader=new NativeMediaReader(options,Environment.ProcessPath!,ffmpeg,ffprobe,configuredPdf);var pieces=new List<NativeMediaPiece>();
   await foreach(var piece in reader.Read(doc,token))pieces.Add(piece);
   Check(channel==""?pieces.Count==0:pieces.Any(p=>p.Channel==channel),name+" obtiene el canal real esperado");
   Check(name=="mixed.pdf"?reader.Coverage=="partial":name=="clip.mp4"?reader.Coverage=="partial":reader.Coverage=="complete",name+" declara cobertura real");
   Check(pieces.All(p=>p.Bytes.Length is >=12 and <=16*1024*1024),name+" respeta presupuesto de derivados");
   if(name=="clip.mp4")Check(pieces.Any(p=>p.Kind==NativeMediaKind.Audio)&&pieces.Where(p=>p.Start is not null).All(p=>p.Start>=0&&p.End<=6),"Video conserva audio y coordenadas temporales acotadas");
   if(name=="mixed.pdf")Check(pieces.Single().Page==1,"PDF conserva página visual");
   reports.Add(new{name,pieces=pieces.Count,reader.Coverage,reader.Detail});
  }
  string emptyPath=Path.Combine(folder,"empty.png");await File.WriteAllBytesAsync(emptyPath,Array.Empty<byte>());var emptyInfo=new FileInfo(emptyPath);
  var emptyReader=new NativeMediaReader(options,Path.Combine(folder,"nonexistent-decoder.exe"),ffmpeg,ffprobe,configuredPdf);var emptyPieces=new List<NativeMediaPiece>();
  await foreach(var piece in emptyReader.Read(new(emptyPath,"empty.png",folder,emptyInfo.LastWriteTimeUtc.Ticks,0),token))emptyPieces.Add(piece);
  Check(emptyPieces.Count==0&&emptyReader.Coverage=="empty","Archivo de cero bytes no inicia ni necesita un decodificador");
  await File.WriteAllBytesAsync(emptyPath,new byte[]{1});bool staleEmpty=false;
  try{await foreach(var piece in emptyReader.Read(new(emptyPath,"empty.png",folder,emptyInfo.LastWriteTimeUtc.Ticks,0),token)){} }catch(IOException){staleEmpty=true;}
  Check(staleEmpty,"Lector no clasifica como vacío un snapshot que ya recibió contenido");
  string dbPath=Path.Combine(folder,"multimodal-check.sqlite");if(File.Exists(dbPath))File.Delete(dbPath);var store=new MultimodalStore(dbPath);
  float[] a=new float[256];a[0]=1;float[] b=new float[256];b[1]=1;
  var first=new MediaDocumentState("C:/fixture/a.png","a","C:/fixture",1,20,"media-profile","complete","imagen completa");
  store.Cache("identical-bytes","media-profile",a);
  Check(new MultimodalStore(dbPath).Cached("identical-bytes","media-profile")!.SequenceEqual(a),"Caché de unidad sobrevive reapertura sin inferencia");
  Check(store.Cached("identical-bytes","another-profile") is null,"Caché impide reutilizar otro contrato");
  store.Publish(first,new[]{new MediaVectorUnit("a","image_visual",null,null,null,a)},()=>true);
  Check(store.Search(a,"media-profile",null,_=>true,token).Single().Hit.Title=="a","Publicación multimedia se recupera por vector");
  Check(store.Search(a,"another-profile",null,_=>true,token).Count==0,"Búsqueda aísla perfiles incompatibles");
  Check(store.Search(a,"media-profile",null,_=>false,token).Count==0,"Acceso revocado excluye todos los derivados");
  Check(store.Search(a,"media-profile","C:/other",_=>true,token).Count==0,"Filtro de raíz se aplica al índice adicional");
  int calls=0;bool rejected=false;try{store.Publish(first with{Title="uncommitted"},new[]{new MediaVectorUnit("b","image_visual",null,null,null,b)},()=>++calls==1);}catch(IOException){rejected=true;}
  Check(rejected&&store.Search(a,"media-profile",null,_=>true,token).Single().Hit.Title=="a","Cambio antes del commit revierte documento y unidades juntos");
  Check(store.IsCurrent(new(first.Path,first.Title,first.Root,1,20),"media-profile")&&!store.IsCurrent(new(first.Path,first.Title,first.Root,2,20),"media-profile"),"Revisión distinta vuelve a planificarse");
  Check(store.CurrentPaths(new[]{new IndexedDocument(first.Path,first.Title,first.Root,1,20),new IndexedDocument("C:/fixture/missing.png","missing",first.Root,1,20)},"media-profile").SetEquals(new[]{first.Path}),"Firma multimedia en lote distingue vigente y pendiente sin abrir una conexión por archivo");
  Check(store.CurrentPaths(new[]{new IndexedDocument(first.Path,first.Title,first.Root,2,20)},"media-profile").Count==0,"Firma en lote rechaza revisión cambiada");
  var report=new{status="PASS",checks=count,readers=reports,scope="Lectores reales Windows/FFmpeg y persistencia; la inferencia tiene su prueba separada"};
  await File.WriteAllTextAsync(Path.Combine(folder,"..","reader-store-checks.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
  Console.WriteLine(JsonSerializer.Serialize(report));return 0;
 }
}
