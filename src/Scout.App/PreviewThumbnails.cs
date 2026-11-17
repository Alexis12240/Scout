using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Scout.Core;
namespace Scout;

/// <summary>Result-card thumbnails. A PDF's first page is rendered out of
/// process, like the expanded PDF preview: with the bundled, hash-verified
/// poppler when present, otherwise in the supervised Windows PDF worker. The
/// WinRT PDF codec no longer loads into the WPF process (it kept its native
/// document and Direct3D state alive after the card closed).</summary>
public partial class MainWindow
{
    NativeMediaReader? thumbnailPdfReader;bool thumbnailPdfReaderChecked;
    async Task<BitmapSource?> LoadThumbnail(string path,CancellationToken token)
    {
        if(!Path.GetExtension(path).Equals(".pdf",StringComparison.OrdinalIgnoreCase))return await PreviewThumbnail.Load(path,token);
        if(!thumbnailPdfReaderChecked)
        {
            thumbnailPdfReaderChecked=true;
            try
            {
                var engine=CurrentEngineOptions;
                var tools=await Task.Run(()=>FindMediaTools(engine),token);
                if(tools?.Pdf is not null)
                {
                    var reader=new NativeMediaReader(new MediaOptions(),Environment.ProcessPath!,tools.Ffmpeg,tools.Ffprobe,tools.Pdf);
                    await reader.VerifyPdfTools(token);thumbnailPdfReader=reader;
                }
            }
            catch(OperationCanceledException){thumbnailPdfReaderChecked=false;throw;}
            catch(Exception){thumbnailPdfReader=null;/* Fall back to the Windows PDF worker. */}
        }
        string work=Path.Combine(Path.GetTempPath(),"Scout-pdf-thumb-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(work);
        try
        {
            if(thumbnailPdfReader is {} poppler)await poppler.RenderPdfPage(path,0,work,null,token,360,preview:true);
            else await new NativeMediaReader(new MediaOptions(),Environment.ProcessPath!,new MediaArtifact(),new MediaArtifact()).RenderWindowsPdfPreview(path,0,work,360,token);
            byte[] png=await File.ReadAllBytesAsync(Path.Combine(work,"image.png"),token);
            return await Task.Run(()=>
            {
                using var input=new MemoryStream(png);var image=new BitmapImage();
                image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.DecodePixelWidth=360;image.StreamSource=input;image.EndInit();image.Freeze();
                return (BitmapSource)image;
            },token);
        }
        finally
        {
            foreach(string name in new[]{"request.json","response.json","image.png"})try{File.Delete(Path.Combine(work,name));}catch(IOException){}catch(UnauthorizedAccessException){}
            try{Directory.Delete(work);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}
