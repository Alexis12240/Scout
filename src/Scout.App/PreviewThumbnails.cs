using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace Scout;

public partial class MainWindow
{
    internal static Task<BitmapSource> DecodePngBytesAsync(byte[] png, int decodeWidth, CancellationToken token) =>
        Task.Run(() =>
        {
            using var input = new MemoryStream(png);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = decodeWidth;
            image.StreamSource = input;
            image.EndInit();
            image.Freeze();
            return (BitmapSource)image;
        }, token);
}
