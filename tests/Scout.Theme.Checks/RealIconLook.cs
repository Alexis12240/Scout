using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scout.Core;
static class RealIconLook
{
    internal static void Run()
    {
        var drawing=new DrawingVisual();int n=0;
        using(var context=drawing.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(20,20,20)),null,new Rect(0,0,480,80));
            foreach(var page in WebWidgetCatalog.Presets)
            {
                var png=Task.Run(()=>new Scout.PageIconSource().Find(page)).GetAwaiter().GetResult();
                var icon=png is null?null:BitmapDecoder.Create(new MemoryStream(png),BitmapCreateOptions.None,BitmapCacheOption.OnLoad).Frames[0];
                Console.WriteLine($"LOOK {page.Id} found {icon?.PixelWidth}");
                context.DrawEllipse(new SolidColorBrush(Color.FromRgb(50,50,50)),null,new Point(n*80+40,40),22,22);
                if(icon is not null)context.DrawImage(icon,new Rect(n*80+29,29,22,22));
                n++;
            }
        }
        RenderOptions.SetBitmapScalingMode(drawing,BitmapScalingMode.HighQuality);
        var sheet=new RenderTargetBitmap(1920,320,384,384,PixelFormats.Pbgra32);sheet.Render(drawing);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(sheet));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"real-icons.png"));encoder.Save(stream);
    }
}
