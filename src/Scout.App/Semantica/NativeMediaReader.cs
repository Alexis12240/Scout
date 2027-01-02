using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

internal sealed record NativeMediaPiece(byte[] Bytes,NativeMediaKind Kind,string Channel,int? Page=null,double? Start=null,double? End=null);
internal sealed class NativeMediaReader
{
    readonly MediaOptions options;
    readonly string executable;
    readonly MediaArtifact ffmpeg,ffprobe;
    readonly NativePdfTools? pdfTools;
    readonly PersistentMediaWorkerClient? visualWorker;
    internal int TotalPages{get;private set;}
    internal int CompletedPages{get;private set;}
    internal double CompletedSeconds{get;private set;}
    internal double Duration{get;private set;}
    internal bool HasVideo{get;private set;}
    internal string Coverage{get;private set;}="partial";
    internal string Detail{get;private set;}="";
    internal NativeMediaReader(MediaOptions options,string executable,MediaArtifact ffmpeg,MediaArtifact ffprobe,NativePdfTools? pdfTools=null,PersistentMediaWorkerClient? visualWorker=null)
    {this.options=options;this.executable=executable;this.ffmpeg=ffmpeg;this.ffprobe=ffprobe;this.pdfTools=pdfTools;this.visualWorker=visualWorker;}
    /// <summary>In the preview, a page that breaks the worker does not make the next document wait.</summary>
    internal static PersistentMediaWorkerClient CreateVisualWorker(string executable,bool interactive=false)=>
        new(executable,["--media-visual-worker","--server"],Path.GetTempPath(),768L*1024*1024,interactive?50:20,TimeSpan.FromSeconds(90),TimeSpan.FromSeconds(20),interactive?TimeSpan.Zero:null);
    internal static string Contract(MediaOptions o,MediaArtifact ffmpeg,MediaArtifact ffprobe)=>
        "decode-v1:"+Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{o.MaxPages,o.MaxPixels,o.MaxSeconds,ffmpeg.Sha256,Probe=ffprobe.Sha256,ImageSide=1280,AudioWindow=30,AudioHop=25,FrameStep=5,FrameLimit=120}))).ToLowerInvariant();
    internal async IAsyncEnumerable<NativeMediaPiece> Read(IndexedDocument doc,[System.Runtime.CompilerServices.EnumeratorCancellation]CancellationToken token,int firstPage=0,int? knownTotal=null,double firstSeconds=0,bool continueTimeline=false)
    {
        if(!options.IsValid)throw new InvalidDataException("Opciones multimedia inválidas.");
        if(doc.Bytes==0)
        {
            var source=new FileInfo(doc.Path);
            if(!source.Exists||source.Length!=0||source.LastWriteTimeUtc.Ticks!=doc.Stamp)throw new IOException("El archivo vacío cambió; se comprobará otra vez.");
            Coverage="empty";Detail="archivo vacío (0 bytes); sin contenido que decodificar";yield break;
        }
        if(doc.Bytes>2L*1024*1024*1024)throw new IOException("Límite de entrada multimedia: 2 GiB.");
        string? temporary=null;
        string EnsureTemporary(){if(temporary is null){temporary=Path.Combine(Path.GetTempPath(),"Scout-native-media-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temporary);}return temporary;}
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromMinutes(10));var ct=deadline.Token;
        try
        {
            if(MediaFormats.IsImage(doc.Path)||Path.GetExtension(doc.Path).Equals(".pdf",StringComparison.OrdinalIgnoreCase))
            {
                int total=knownTotal??(firstPage+1);bool normalized=false,nativePdf=false,pdfVerified=false,pageCountKnown=knownTotal.HasValue;bool pdf=Path.GetExtension(doc.Path).Equals(".pdf",StringComparison.OrdinalIgnoreCase);nativePdf=pdf&&pdfTools is not null;
                for(int page=firstPage;page<Math.Min(total,firstPage+options.MaxPages);page++)
                {
                    MediaVisualWorker.Reply? reply=null;byte[]? data=null;
                    // Phone HEIC/HEIF photos decode in FFmpeg, not through the Windows HEVC
                    // hardware path that crashed the image worker in the AMD driver.
                    if(!pdf&&HeifImage.IsHeif(doc.Path))
                    {
                        string png=Path.Combine(EnsureTemporary(),"heif.png");
                        var size=await HeifImage.ToPngAsync(ffmpeg,doc.Path,png,1280,ct);
                        var source=new FileInfo(doc.Path);
                        if(!source.Exists||source.Length!=doc.Bytes||source.LastWriteTimeUtc.Ticks!=doc.Stamp)throw new IOException("La foto cambió durante la lectura; se comprobará otra vez.");
                        if((long)size.Width*size.Height>options.MaxPixels)throw new InvalidDataException("Dimensiones de render inválidas.");
                        data=await Bounded(png,ct);File.Delete(png);reply=new(1,size.Width,size.Height,false);
                    }
                    else if(!nativePdf&&visualWorker is not null)
                    {
                        try
                        {
                            var requestBytes=JsonSerializer.SerializeToUtf8Bytes(new MediaVisualWorker.Request(doc.Path,doc.Bytes,doc.Stamp,page,options.MaxPixels));
                            (reply,data)=await RunUnderDecoderGateAsync(async()=>{
                                byte[] frame=await visualWorker.RequestAsync(requestBytes,ct).ConfigureAwait(false);
                                var(status,primary,secondary)=MediaWorkerFraming.DecodeReplyEnvelope(frame);
                                if(status!=0)
                                {
                                    string diagnostic=primary.Length==0?"":System.Text.Encoding.UTF8.GetString(primary).Trim();
                                    throw new IOException($"media-exit:{status}: El lector multimedia terminó con error {status}"+(string.IsNullOrWhiteSpace(diagnostic)?"":" · "+diagnostic));
                                }
                                if(primary.Length is <2 or >4096)throw new InvalidDataException("Respuesta de render excesiva.");
                                var parsed=JsonSerializer.Deserialize<MediaVisualWorker.Reply>(primary)??throw new InvalidDataException("Render inválido.");
                                if(secondary.Length is <12 or >16*1024*1024)throw new IOException("Derivado ausente o excesivo.");
                                return(parsed,secondary);
                            },ct).ConfigureAwait(false);
                        }
                        catch(Exception ex) when(pdf&&pdfTools is not null&&(ex is IOException or TimeoutException))
                        {nativePdf=true;}
                    }
                    else if(!nativePdf)
                    {
                        string work=Path.Combine(EnsureTemporary(),page.ToString(CultureInfo.InvariantCulture));Directory.CreateDirectory(work);
                        string request=Path.Combine(work,"request.json"),response=Path.Combine(work,"response.json");
                        await File.WriteAllTextAsync(request,JsonSerializer.Serialize(new MediaVisualWorker.Request(doc.Path,doc.Bytes,doc.Stamp,page,options.MaxPixels)),ct);
                        try
                        {
                            await Run(executable,new[]{"--media-visual-worker",request,response},work,ct);
                            if(new FileInfo(response).Length>4096)throw new InvalidDataException("Respuesta de render excesiva.");
                            reply=JsonSerializer.Deserialize<MediaVisualWorker.Reply>(await File.ReadAllTextAsync(response,ct))??throw new InvalidDataException("Render inválido.");
                            string image=Path.Combine(work,"image.png");data=await Bounded(image,ct);File.Delete(image);
                        }
                        catch(Exception ex) when(pdf&&pdfTools is not null&&(ex is IOException or TimeoutException))
                        {nativePdf=true;}
                    }
                    if(nativePdf)
                    {
                        string work=Path.Combine(EnsureTemporary(),page.ToString(CultureInfo.InvariantCulture));Directory.CreateDirectory(work);
                        if(!pdfVerified){await VerifyPdfTools(ct);pdfVerified=true;}
                        reply=await RenderPdfPage(doc.Path,page,work,pageCountKnown?total:null,ct);
                        string image=Path.Combine(work,"image.png");data=await Bounded(image,ct);File.Delete(image);
                    }
                    if(reply is null||data is null)throw new InvalidDataException("Falta la página visual.");pageCountKnown=true;
                    normalized|=reply.Normalized;total=reply.Total;TotalPages=total;CompletedPages=page+1;if(total<1||reply.Width<1||reply.Height<1||(long)reply.Width*reply.Height>options.MaxPixels)throw new InvalidDataException("Dimensiones de render inválidas.");
                    yield return new(data,NativeMediaKind.Image,pdf?"pdf_visual":"image_visual",pdf?page+1:null);
                    if(!pdf){Coverage=total==1?"complete":"partial";Detail=total==1?"imagen completa":"solo primer frame/página de imagen";yield break;}
                }
                Coverage=CompletedPages>=total&&!normalized?"complete":"partial";Detail=$"{CompletedPages}/{total} páginas visuales"+(nativePdf?" · lector PDF alternativo verificado":"")+(normalized?" · normalización temporal compatible; anotaciones e interactividad no verificadas":"");
                yield break;
            }
            string mediaTemp=EnsureTemporary();
            if(!await ffmpeg.VerifyAsync(ct)||!await ffprobe.VerifyAsync(ct))throw new InvalidDataException("FFmpeg/ffprobe no coinciden con sus artefactos fijados.");
            string[] prefix={"-v","error","-protocol_whitelist","file","-format_whitelist","wav,mp3,mov,matroska,webm,flac,ogg,aac,asf"};
            string metadata=await Run(ffprobe.Path,prefix.Concat(new[]{"-show_entries","format=duration:stream=codec_type","-of","json",doc.Path}).ToArray(),mediaTemp,ct,true);
            using var info=JsonDocument.Parse(metadata);double duration=double.Parse(info.RootElement.GetProperty("format").GetProperty("duration").GetString()!,CultureInfo.InvariantCulture);
            if(!double.IsFinite(duration)||duration<=0)throw new InvalidDataException("Duración multimedia inválida.");
            var streams=info.RootElement.GetProperty("streams").EnumerateArray().Select(x=>x.GetProperty("codec_type").GetString()).ToArray();
            double limit=Math.Min(duration,continueTimeline?firstSeconds+Math.Min(options.MaxSeconds,60):options.MaxSeconds);int audio=0,frames=0,silence=0;Duration=duration;HasVideo=streams.Contains("video");
            if(firstSeconds<0||firstSeconds>=duration)throw new InvalidDataException("Checkpoint temporal fuera del medio.");
            if(streams.Contains("audio"))
            {
                const double AudioChunkSpanSeconds = 120;
                const double AudioHopSeconds = 25;
                const double AudioWindowSeconds = 30;
                double chunkStart = firstSeconds;
                while(chunkStart < limit)
                {
                    ct.ThrowIfCancellationRequested();
                    double chunkEnd = Math.Min(limit, chunkStart + AudioChunkSpanSeconds);
                    string wave = Path.Combine(mediaTemp, "window.wav");
                    await Run(ffmpeg.Path,prefix.Concat(new[]{"-nostdin","-threads","2","-ss",Number(chunkStart),"-i",doc.Path,"-map","0:a:0","-vn","-t",Number(chunkEnd - chunkStart),"-ac","1","-ar","16000","-c:a","pcm_s16le","-fs","12000000","-y",wave}).ToArray(),mediaTemp,ct);
                    var fullWave = await Bounded(wave, ct);
                    File.Delete(wave);
                    foreach(var slice in SliceWaveWindows(fullWave, chunkStart, limit, AudioHopSeconds, AudioWindowSeconds))
                    {
                        if(IsSilentWave(slice.Bytes)){silence++;continue;}
                        if(continueTimeline)
                        {
                            var crop=NativeAudioWindow.Trim(slice.Bytes);if(crop.Bytes.Length==0){silence++;continue;}
                            audio++;yield return new(crop.Bytes,NativeMediaKind.Audio,"audio_native",Start:slice.Start+crop.Start,End:Math.Min(slice.Start+crop.End,limit));
                        }
                        else{audio++;yield return new(slice.Bytes,NativeMediaKind.Audio,"audio_native",Start:slice.Start,End:slice.End);}
                    }
                    double coveredSteps = Math.Floor((chunkEnd - chunkStart - 1e-6) / AudioHopSeconds) + 1;
                    chunkStart += Math.Max(1, coveredSteps) * AudioHopSeconds;
                }
            }
            if(streams.Contains("video"))
            {
                byte[]? previous=null;ulong? previousDHash=null;double step=continueTimeline?5:Math.Max(5,limit/120);
                int maxBatchFrames = (int)Math.Min(120 - frames, Math.Floor(Math.Max(0, limit - firstSeconds - 1e-6) / step) + 1);
                bool batchProduced = false;
                if(maxBatchFrames >= 2)
                {
                    string pattern = Path.Combine(mediaTemp, "frame-%04d.png");
                    string vf = string.Create(CultureInfo.InvariantCulture, $"fps=1/{step:0.###}:start_time=0:round=down,scale=640:640:force_original_aspect_ratio=decrease");
                    await Run(ffmpeg.Path,prefix.Concat(new[]{"-nostdin","-threads","2","-ss",Number(firstSeconds),"-t",Number(limit - firstSeconds),"-i",doc.Path,"-map","0:v:0","-vf",vf,"-frames:v",maxBatchFrames.ToString(CultureInfo.InvariantCulture),"-an","-y",pattern}).ToArray(),mediaTemp,ct);
                    for(int i=0;i<maxBatchFrames&&frames<120;i++)
                    {
                        string frame = Path.Combine(mediaTemp, $"frame-{i+1:D4}.png");
                        if(!File.Exists(frame))break;
                        batchProduced = true;
                        double start = firstSeconds + i * step;
                        var bytes=await Bounded(frame,ct);File.Delete(frame);
                        if(start >= limit)continue;
                        var hash=SHA256.HashData(bytes);
                        if(previous is not null&&hash.SequenceEqual(previous))continue;
                        bool hasDHash=TryComputePngDHash(bytes,out ulong dhash);
                        if(hasDHash&&previousDHash is ulong prevHash&&VideoFrameFingerprint.IsNearDuplicate(prevHash,dhash))continue;
                        previous=hash;if(hasDHash)previousDHash=dhash;
                        frames++;yield return new(bytes,NativeMediaKind.Image,"video_frame",Start:start,End:start);
                    }
                }
                if(!batchProduced)
                {
                    for(double start=firstSeconds;start<limit&&frames<120;start+=step)
                    {
                        string frame=Path.Combine(mediaTemp,"frame.png");
                        await Run(ffmpeg.Path,prefix.Concat(new[]{"-nostdin","-threads","2","-ss",Number(start),"-i",doc.Path,"-map","0:v:0","-frames:v","1","-an","-vf","scale=640:640:force_original_aspect_ratio=decrease","-fs","4000000","-y",frame}).ToArray(),mediaTemp,ct);
                        var bytes=await Bounded(frame,ct);File.Delete(frame);var hash=SHA256.HashData(bytes);
                        if(previous is not null&&hash.SequenceEqual(previous))continue;
                        bool hasDHash=TryComputePngDHash(bytes,out ulong dhash);
                        if(hasDHash&&previousDHash is ulong prevHash&&VideoFrameFingerprint.IsNearDuplicate(prevHash,dhash))continue;
                        previous=hash;if(hasDHash)previousDHash=dhash;
                        frames++;yield return new(bytes,NativeMediaKind.Image,"video_frame",Start:start,End:start);
                    }
                }
            }
            CompletedSeconds=limit;
            Coverage=streams.Contains("video")||limit<duration||streams.Count(s=>s=="audio")>1?"partial":"complete";
            Detail=$"{firstSeconds:F1}–{limit:F1}/{duration:F1} s examinados · audio pista 0: {audio} ventanas, {silence} silenciosas omitidas · {frames} frames muestreados; cada frame acredita su instante";
            if(!streams.Contains("audio")&&!streams.Contains("video")){Coverage="empty";Detail="sin pista de audio/video";}
        }
        finally
        {
            // The path is a unique directory created above; only derivatives live here.
            if(temporary is not null)try{Directory.Delete(temporary,true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    static bool TryComputePngDHash(byte[] pngBytes, out ulong hash)
    {
        hash = 0;
#if WINDOWS
        try
        {
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var writer = new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(pngBytes);
                writer.StoreAsync().AsTask().GetAwaiter().GetResult();
                writer.DetachStream();
            }
            stream.Seek(0);
            var decoder = Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream).AsTask().GetAwaiter().GetResult();
            int width = (int)decoder.PixelWidth;
            int height = (int)decoder.PixelHeight;
            if (width <= 0 || height <= 0) return false;
            var pixelData = decoder.GetPixelDataAsync(
                Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                new Windows.Graphics.Imaging.BitmapTransform(),
                Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation,
                Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage).AsTask().GetAwaiter().GetResult();
            byte[] pixels = pixelData.DetachPixelData();
            hash = VideoFrameFingerprint.ComputeDHashFromPixels(pixels, width, height, width * 4, 4, bgra: true);
            return true;
        }
        catch
        {
            return false;
        }
#else
        return false;
#endif
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string,(long Bytes,long Stamp,string Sha256)> verifiedPdfFiles=new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The reader of PDFs is read whole the first time. After that, only what has another size or another date.</summary>
    static async Task<bool> PdfFileMatches(string path,string sha256,CancellationToken token)
    {
        var file=new FileInfo(path);if(!file.Exists)return false;
        var now=(file.Length,file.LastWriteTimeUtc.Ticks,sha256);
        if(verifiedPdfFiles.TryGetValue(path,out var known)&&known==now)return true;
        await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,true);
        if(!Convert.ToHexString(await SHA256.HashDataAsync(stream,token).ConfigureAwait(false)).Equals(sha256,StringComparison.OrdinalIgnoreCase)){verifiedPdfFiles.TryRemove(path,out _);return false;}
        verifiedPdfFiles[path]=now;return true;
    }
    internal async Task VerifyPdfTools(CancellationToken token)
    {
        var tools=pdfTools??throw new IOException("Falta el lector PDF alternativo.");
        if(tools.Rasterizer is null||tools.Info is null||tools.Libraries is null)throw new IOException("Manifiesto del lector PDF incompleto.");
        string folder=Path.GetDirectoryName(tools.Rasterizer.Path)??"";
        if(tools.Libraries.Count is <1 or >256||!string.Equals(folder,Path.GetDirectoryName(tools.Info.Path),StringComparison.OrdinalIgnoreCase)||
            !tools.Rasterizer.IsConfigured||!tools.Info.IsConfigured||
            !await PdfFileMatches(tools.Rasterizer.Path,tools.Rasterizer.Sha256,token).ConfigureAwait(false)||!await PdfFileMatches(tools.Info.Path,tools.Info.Sha256,token).ConfigureAwait(false))throw new IOException("Lector PDF alternativo no coincide con sus artefactos verificados.");
        var actual=Directory.EnumerateFiles(folder,"*.dll").Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(!actual.SetEquals(tools.Libraries.Keys))throw new IOException("Las bibliotecas del lector PDF cambiaron.");
        foreach(var library in tools.Libraries)
        {
            if(Path.GetFileName(library.Key)!=library.Key||library.Value.Length!=64||!library.Value.All(Uri.IsHexDigit))throw new IOException("Manifiesto PDF inválido.");
            if(!await PdfFileMatches(Path.Combine(folder,library.Key),library.Value,token).ConfigureAwait(false))throw new IOException("Biblioteca PDF no coincide con su hash: "+library.Key);
        }
    }
    internal async Task<List<double>> ReadWindowsPdfGeometryAsync(string path,CancellationToken token)
    {
        string work=Path.Combine(Path.GetTempPath(),"Scout-pdf-geom-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var file=new FileInfo(path);
            string request=Path.Combine(work,"request.json"),response=Path.Combine(work,"response.json");
            await File.WriteAllTextAsync(request,JsonSerializer.Serialize(new MediaVisualWorker.Request(path,file.Length,file.LastWriteTimeUtc.Ticks,0,1024,null,GeometryOnly:true)),token);
            await Run(executable,new[]{"--media-visual-worker",request,response},work,token,interactive:true);
            var reply=JsonSerializer.Deserialize<MediaVisualWorker.Reply>(await File.ReadAllTextAsync(response,token))??throw new InvalidDataException("Missing PDF worker reply.");
            if(reply.Aspects is null||reply.Aspects.Length<1)throw new InvalidDataException("Invalid PDF geometry reply.");
            return [..reply.Aspects];
        }
        finally
        {
            foreach(string name in new[]{"request.json","response.json"})try{File.Delete(Path.Combine(work,name));}catch(IOException){}catch(UnauthorizedAccessException){}
            try{Directory.Delete(work);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    /// <summary>The worker that draws pages for the preview when the reader of PDFs is missing. One for everything that is seen,
    /// instead of one per page: it leaves by itself after twenty seconds without being asked for anything.</summary>
    static readonly Lazy<PersistentMediaWorkerClient> previewWorker=new(()=>CreateVisualWorker(Environment.ProcessPath!,interactive:true));
    internal async Task<(MediaVisualWorker.Reply Reply,byte[] Data)> DrawWindowsPdfPage(string path,int page,int width,CancellationToken token)
    {
        var file=new FileInfo(path);
        byte[] request=JsonSerializer.SerializeToUtf8Bytes(new MediaVisualWorker.Request(path,file.Length,file.LastWriteTimeUtc.Ticks,page,options.MaxPixels,Math.Clamp(width,112,4800),Raw:true));
        byte[] frame=await RunUnderDecoderGateAsync(()=>previewWorker.Value.RequestAsync(request,token),token,interactive:true).ConfigureAwait(false);
        var(status,primary,data)=MediaWorkerFraming.DecodeReplyEnvelope(frame);
        if(status!=0)throw new InvalidDataException(primary.Length==0?"Invalid PDF worker reply.":System.Text.Encoding.UTF8.GetString(primary).Trim());
        var reply=JsonSerializer.Deserialize<MediaVisualWorker.Reply>(primary)??throw new InvalidDataException("Missing PDF worker reply.");
        if(reply.Width<1||reply.Height<1||(long)reply.Width*reply.Height>options.MaxPixels||reply.Total<=page)throw new InvalidDataException("Invalid PDF worker dimensions.");
        return(reply,data);
    }
    /// <summary>Draws a page for the preview in <c>image.ppm</c>, with its pixels as they are.</summary>
    internal async Task<string> DrawPdfPage(string path,int page,string work,int width,double aspect,CancellationToken token)
    {
        int side=Math.Min(Math.Clamp(width,112,4800),(int)Math.Sqrt(options.MaxPixels/Math.Max(.1,aspect)));string number=(page+1).ToString(CultureInfo.InvariantCulture);
        await Run(pdfTools!.Rasterizer.Path,new[]{"-f",number,"-l",number,"-scale-to-x",side.ToString(CultureInfo.InvariantCulture),"-scale-to-y","-1","-singlefile",path,Path.Combine(work,"image")},work,token,interactive:true).ConfigureAwait(false);
        return Path.Combine(work,"image.ppm");
    }
    internal int MaxPixels=>options.MaxPixels;
    internal async Task<MediaVisualWorker.Reply> RenderPdfPage(string path,int page,string work,int? knownPages,CancellationToken token,int maxSide=1280)
    {
        var tools=pdfTools!;int total;
        if(knownPages is int count)total=count;
        else
        {
            string metadata=await Run(tools.Info.Path,new[]{"-enc","UTF-8",path},work,token,true);
            var matches=System.Text.RegularExpressions.Regex.Matches(metadata,@"(?m)^Pages:\s+(\d+)\s*$");
            if(matches.Count==0||!int.TryParse(matches[^1].Groups[1].Value,out total)||total<1)throw new IOException("No se pudo verificar el número de páginas PDF.");
        }
        if(page>=total)throw new IOException("Página PDF fuera del documento.");
        string target=Path.Combine(work,"image"),number=(page+1).ToString(CultureInfo.InvariantCulture);
        int side=Math.Min(Math.Clamp(maxSide,112,1600),(int)Math.Sqrt(options.MaxPixels));
        await Run(tools.Rasterizer.Path,new[]{"-f",number,"-l",number,"-scale-to",side.ToString(CultureInfo.InvariantCulture),"-singlefile","-png",path,target},work,token);
        byte[] bytes=await Bounded(target+".png",token);
        if(bytes.Length<24||bytes[0]!=137||bytes[1]!=80||bytes[2]!=78||bytes[3]!=71)throw new IOException("El lector PDF no produjo PNG válido.");
        int width=checked((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16,4))),height=checked((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20,4)));
        return new(total,width,height);
    }
    static string Number(double n)=>n.ToString("0.###",CultureInfo.InvariantCulture);
    static async Task<byte[]> Bounded(string path,CancellationToken token)
    {var f=new FileInfo(path);if(!f.Exists||f.Length<12||f.Length>16*1024*1024)throw new IOException("Derivado ausente o excesivo.");return await File.ReadAllBytesAsync(path,token);}
    internal static IEnumerable<(byte[] Bytes, double Start, double End)> SliceWaveWindows(byte[] wave, double chunkStart, double limit, double hopSeconds = 25, double windowSeconds = 30)
    {
        if (wave.Length < 12 || System.Text.Encoding.ASCII.GetString(wave, 0, 4) != "RIFF" || System.Text.Encoding.ASCII.GetString(wave, 8, 4) != "WAVE")
            throw new InvalidDataException("WAV inválido.");
        int dataOffset = -1;
        int dataLength = 0;
        for (int n = 12; n + 8 <= wave.Length;)
        {
            uint size = BitConverter.ToUInt32(wave, n + 4);
            if (size > wave.Length - n - 8) throw new InvalidDataException("WAV truncado.");
            if (System.Text.Encoding.ASCII.GetString(wave, n, 4) == "data")
            {
                dataOffset = n + 8;
                dataLength = (int)size;
                break;
            }
            n = checked(n + 8 + (int)size + ((int)size & 1));
        }
        if (dataOffset < 0) throw new InvalidDataException("WAV sin datos.");
        if (dataLength == 0) yield break;
        const int BytesPerSecond = 16000 * 2;
        int hopBytes = Math.Max(2, ((int)Math.Round(hopSeconds * BytesPerSecond)) & ~1);
        int winBytes = Math.Max(2, ((int)Math.Round(windowSeconds * BytesPerSecond)) & ~1);
        for (int offset = 0; offset < dataLength; offset += hopBytes)
        {
            int sliceLen = Math.Min(winBytes, dataLength - offset) & ~1;
            if (sliceLen <= 0) break;
            double winStart = chunkStart + (double)offset / BytesPerSecond;
            if (winStart >= limit) break;
            double winEnd = Math.Min(limit, winStart + (double)sliceLen / BytesPerSecond);
            var slice = new byte[44 + sliceLen];
            WritePcm16MonoWaveHeader(slice, sliceLen, 16000);
            Buffer.BlockCopy(wave, dataOffset + offset, slice, 44, sliceLen);
            yield return (slice, winStart, winEnd);
            if (offset + winBytes >= dataLength) break;
        }
    }
    static void WritePcm16MonoWaveHeader(byte[] buffer, int dataBytes, int sampleRate)
    {
        buffer[0] = (byte)'R'; buffer[1] = (byte)'I'; buffer[2] = (byte)'F'; buffer[3] = (byte)'F';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4, 4), (uint)(36 + dataBytes));
        buffer[8] = (byte)'W'; buffer[9] = (byte)'A'; buffer[10] = (byte)'V'; buffer[11] = (byte)'E';
        buffer[12] = (byte)'f'; buffer[13] = (byte)'m'; buffer[14] = (byte)'t'; buffer[15] = (byte)' ';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16, 4), 16);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(20, 2), 1); // PCM
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(22, 2), 1); // mono
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(24, 4), (uint)sampleRate);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(28, 4), (uint)(sampleRate * 2));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(32, 2), 2); // block align
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(34, 2), 16); // bits/sample
        buffer[36] = (byte)'d'; buffer[37] = (byte)'a'; buffer[38] = (byte)'t'; buffer[39] = (byte)'a';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(40, 4), (uint)dataBytes);
    }
    internal static bool IsSilentWave(byte[] bytes)
    {
        if(bytes.Length<12||System.Text.Encoding.ASCII.GetString(bytes,0,4)!="RIFF"||System.Text.Encoding.ASCII.GetString(bytes,8,4)!="WAVE")throw new InvalidDataException("WAV inválido.");
        for(int n=12;n+8<=bytes.Length;)
        {
            uint size=BitConverter.ToUInt32(bytes,n+4);if(size>bytes.Length-n-8)throw new InvalidDataException("WAV truncado.");
            if(System.Text.Encoding.ASCII.GetString(bytes,n,4)=="data")
            {double sum=0;int count=(int)size/2;for(int p=n+8;p+1<n+8+size;p+=2){double value=BitConverter.ToInt16(bytes,p)/32768d;sum+=value*value;}return count==0||Math.Sqrt(sum/count)<.003;}
            n=checked(n+8+(int)size+((int)size&1));
        }
        throw new InvalidDataException("WAV sin datos.");
    }
    static readonly SemaphoreSlim DecoderGate=new(1);
    // A visible page must never queue behind a background reader (up to 90 s).
    // At most one interactive decoder and one background decoder may coexist.
    static readonly SemaphoreSlim PreviewDecoderGate=new(1);
    static long decoderTicks;
    internal static double DecoderMilliseconds=>Interlocked.Read(ref decoderTicks)*1000d/Stopwatch.Frequency;
    internal static Task<string> Run(string executable,IReadOnlyList<string> args,string work,CancellationToken token,bool capture=false,bool interactive=false)=>
        RunUnderDecoderGateAsync(()=>RunDecoder(executable,args,work,token,capture,interactive),token,interactive);
    internal static async Task<T> RunUnderDecoderGateAsync<T>(Func<Task<T>> action,CancellationToken token,bool interactive=false)
    {
        var gate=interactive?PreviewDecoderGate:DecoderGate;
        await gate.WaitAsync(token).ConfigureAwait(false);
        long started=Stopwatch.GetTimestamp();
        try{return await action().ConfigureAwait(false);}finally{Interlocked.Add(ref decoderTicks,Stopwatch.GetTimestamp()-started);gate.Release();}
    }
    static async Task<string> RunDecoder(string executable,IReadOnlyList<string> args,string work,CancellationToken token,bool capture,bool interactive)
    {
        // Owned Scout worker: the decoder runs in its per-job scratch folder,
        // never in the installation directory, and is bounded by a job object.
        var info=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=work,RedirectStandardOutput=true,RedirectStandardError=true};foreach(string a in args)info.ArgumentList.Add(a);
        using var job=new ProcessResourceJob(768L*1024*1024,interactive?50:20);using var process=Process.Start(info)??throw new IOException("No inició el lector multimedia.");
        try
        {
            job.Assign(process);var error=ReadDiagnostic(process.StandardError,token);
            Task<string>? output=capture?ReadSmall(process.StandardOutput,token):null;Task? drain=capture?null:process.StandardOutput.BaseStream.CopyToAsync(Stream.Null,token);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(90));await process.WaitForExitAsync(timeout.Token);
            string diagnostic=await error;if(drain is not null)await drain;string result=output is null?"":await output;
            if(process.ExitCode!=0)throw new IOException($"media-exit:{process.ExitCode}: El lector multimedia terminó con error {process.ExitCode}"+(string.IsNullOrWhiteSpace(diagnostic)?"":" · "+diagnostic.Trim()));return result;
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested){throw new TimeoutException("El lector multimedia superó 90 segundos.");}
        finally
        {
            // Cleanup must not replace the original timeout, cancellation or I/O failure.
            try{if(!process.HasExited)process.Kill(true);await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));}
            catch(Exception error) when(error is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException){}
        }
    }
    static async Task<string> ReadDiagnostic(StreamReader reader,CancellationToken token)
    {
        char[] buffer=new char[1024];var result=new System.Text.StringBuilder();int read;
        while((read=await reader.ReadAsync(buffer.AsMemory(),token))>0)
            if(result.Length<2048)result.Append(buffer,0,Math.Min(read,2048-result.Length));
        return result.ToString().Replace('\r',' ').Replace('\n',' ');
    }
    static async Task<string> ReadSmall(StreamReader reader,CancellationToken token)
    {char[] buffer=new char[65537];int count=0;while(count<buffer.Length){int read=await reader.ReadAsync(buffer.AsMemory(count),token);if(read==0)return new string(buffer,0,count);count+=read;}throw new InvalidDataException("Metadatos multimedia excesivos.");}
}
