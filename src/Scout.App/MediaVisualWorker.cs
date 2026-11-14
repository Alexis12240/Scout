using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
namespace Scout;

// Runs only in a disposable child; Windows codecs never decode media in the UI process.
internal static class MediaVisualWorker
{
    internal sealed record Request(string Path,long Bytes,long Stamp,int Page,int MaxPixels,int? PreviewWidth=null);
    internal sealed record Reply(int Total,int Width,int Height,bool Normalized=false);
    internal static int? TryRun(string[] args)
    {
        if(args.Length==0||args[0]!="--media-visual-worker")return null;
        if(args.Length!=3)return 2;
        // Startup runs on the WPF dispatcher. Decode outside its synchronization
        // context so asynchronous WinRT/file continuations cannot deadlock startup.
        try{return Task.Run(()=>Run(args[1],args[2])).GetAwaiter().GetResult();}
        catch(Exception ex){string message=(uint)ex.HResult==0x8007052B?"El PDF requiere una contraseña válida.":string.IsNullOrWhiteSpace(ex.Message)?"Windows no pudo decodificar este archivo.":ex.Message;Console.Error.WriteLine($"visual-decode:{ex.GetType().Name}:0x{ex.HResult:X8}: {message[..Math.Min(512,message.Length)]}");return 3;}
    }
    static async Task<int> Run(string requestPath,string responsePath)
    {
        var input=new FileInfo(requestPath);if(input.Length>32768)return 4;
        var request=JsonSerializer.Deserialize<Request>(await File.ReadAllTextAsync(requestPath))??throw new InvalidDataException();
        if(!Path.IsPathFullyQualified(request.Path)||request.Page<0||request.MaxPixels is <1024 or >40_000_000||request.PreviewWidth is <112 or >4800)return 4;
        bool Current(){var f=new FileInfo(request.Path);return f.Exists&&f.Length==request.Bytes&&f.LastWriteTimeUtc.Ticks==request.Stamp;}
        if(!Current())return 5;
        var file=await StorageFile.GetFileFromPathAsync(request.Path);int total;SoftwareBitmap bitmap;bool normalizedPage=false;
        if(Path.GetExtension(request.Path).Equals(".pdf",StringComparison.OrdinalIgnoreCase))
        {
            using var stream=await file.OpenAsync(FileAccessMode.Read);using var compatible=new InMemoryRandomAccessStream();PdfDocument pdf;
            try{pdf=await PdfDocument.LoadFromStreamAsync(stream);total=checked((int)pdf.PageCount);}
            catch(System.Runtime.InteropServices.COMException ex) when((uint)ex.HResult==0x80048040)
            {
                // Windows rejects some readable AES-256 PDFs. Rebuild only the requested
                // page in a disposable stream using the existing PDF parser. Password-
                // protected documents still require their password; originals stay intact.
                using var source=UglyToad.PdfPig.PdfDocument.Open(request.Path);total=source.NumberOfPages;
                if(request.Page>=total)return 4;
                var builder=new UglyToad.PdfPig.Writer.PdfDocumentBuilder();builder.AddPage(source,request.Page+1);byte[] bytes=builder.Build();
                if(bytes.Length>16*1024*1024)throw new InvalidDataException("Página PDF compatible excesiva.");
                using(var writer=new DataWriter(compatible.GetOutputStreamAt(0))){writer.WriteBytes(bytes);await writer.StoreAsync();writer.DetachStream();}
                compatible.Seek(0);pdf=await PdfDocument.LoadFromStreamAsync(compatible);normalizedPage=true;
            }
            if(request.Page>=total)return 4;using var page=pdf.GetPage(normalizedPage?0u:(uint)request.Page);using var rendered=new InMemoryRandomAccessStream();
            double scale=Math.Min(request.PreviewWidth is int width?width/Math.Max(1,page.Size.Width):1280/Math.Max(page.Size.Width,page.Size.Height),Math.Sqrt(request.MaxPixels/(page.Size.Width*page.Size.Height)));
            if(!double.IsFinite(scale)||scale<=0)return 4;
            await page.RenderToStreamAsync(rendered,new PdfPageRenderOptions{DestinationWidth=(uint)Math.Max(1,page.Size.Width*scale),DestinationHeight=(uint)Math.Max(1,page.Size.Height*scale)});
            rendered.Seek(0);var decoder=await BitmapDecoder.CreateAsync(rendered);bitmap=await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Ignore);
        }
        else
        {
            using var stream=await file.OpenAsync(FileAccessMode.Read);var decoder=await BitmapDecoder.CreateAsync(stream);total=checked((int)decoder.FrameCount);
            // MaxPixels bounds the decoded derivative, not the dimensions of the source.
            // The disposable process and its hard job limit also bound codecs which
            // cannot decode at reduced resolution. Never allocate the full bitmap here.
            double scale=Math.Min(1,Math.Min(1280d/Math.Max(decoder.PixelWidth,decoder.PixelHeight),Math.Sqrt((double)request.MaxPixels/((double)decoder.PixelWidth*decoder.PixelHeight))));
            bitmap=await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Ignore,new BitmapTransform{ScaledWidth=(uint)Math.Max(1,decoder.PixelWidth*scale),ScaledHeight=(uint)Math.Max(1,decoder.PixelHeight*scale)},ExifOrientationMode.RespectExifOrientation,ColorManagementMode.DoNotColorManage);
        }
        if((long)bitmap.PixelWidth*bitmap.PixelHeight>request.MaxPixels){bitmap.Dispose();throw new InvalidDataException("El códec no respetó el límite de píxeles del derivado.");}
        using(bitmap)
        using(var encoded=new InMemoryRandomAccessStream())
        {
            var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,encoded);encoder.SetSoftwareBitmap(bitmap);await encoder.FlushAsync();
            if(encoded.Size>16*1024*1024||!Current())return 7;encoded.Seek(0);
            using var reader=new DataReader(encoded.GetInputStreamAt(0));await reader.LoadAsync((uint)encoded.Size);var bytes=new byte[encoded.Size];reader.ReadBytes(bytes);
            using(var output=new FileStream(Path.Combine(Path.GetDirectoryName(responsePath)!,"image.png"),FileMode.CreateNew,FileAccess.Write,FileShare.None))await output.WriteAsync(bytes);
            using var response=new FileStream(responsePath,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            await JsonSerializer.SerializeAsync(response,new Reply(total,bitmap.PixelWidth,bitmap.PixelHeight,normalizedPage));
        }
        return 0;
    }
}
