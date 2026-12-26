using System;
using System.IO;
using System.Threading;
using System.Windows.Media.Imaging;
namespace Scout;

internal sealed record PreviewImage(BitmapSource Bitmap,int SourceWidth,int SourceHeight);
internal static class BoundedPreviewImage
{
    internal static PreviewImage Load(string path,int maxSide,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(stream.Length>40L*1024*1024)throw new IOException(Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.PreviewImageTooHeavy,Scout.Core.ScoutLocalization.CurrentLanguage));
        var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation|BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.None);
        var frame=decoder.Frames[0];int width=frame.PixelWidth,height=frame.PixelHeight;
        if(width<1||height<1)throw new IOException(Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.PreviewImageBroken,Scout.Core.ScoutLocalization.CurrentLanguage));
        double scale=Math.Min(1,(double)maxSide/Math.Max(width,height));
        int targetWidth=Math.Max(1,(int)Math.Floor(width*scale)),targetHeight=Math.Max(1,(int)Math.Floor(height*scale));
        stream.Position=0;token.ThrowIfCancellationRequested();
        var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;
        image.StreamSource=stream;
        image.DecodePixelWidth=targetWidth;image.DecodePixelHeight=targetHeight;image.EndInit();image.Freeze();
        token.ThrowIfCancellationRequested();
        if(image.PixelWidth>maxSide||image.PixelHeight>maxSide)throw new IOException(Scout.Core.ScoutLocalization.Text(Scout.Core.UiStrings.PreviewImageBroken,Scout.Core.ScoutLocalization.CurrentLanguage));
        return new(image,width,height);
    }
}
