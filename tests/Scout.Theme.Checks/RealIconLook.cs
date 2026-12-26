using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scout.Core;
static class RealIconLook
{
    internal static void Run()
    {
        var drawing=new DrawingVisual();
        using(var context=drawing.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(20,20,20)),null,new Rect(0,0,6*80,80));
            int n=0;
            foreach(var page in WebWidgetCatalog.Presets)
            {
                try
                {
                    var png=Task.Run(()=>new Scout.PageIconSource().Find(page)).GetAwaiter().GetResult();
                    var icon=png is null?null:BitmapDecoder.Create(new MemoryStream(png),BitmapCreateOptions.None,BitmapCacheOption.OnLoad).Frames[0];
                    Console.WriteLine($"LOOK {page.Id} found {icon?.PixelWidth}");
                    context.DrawEllipse(new SolidColorBrush(Color.FromRgb(50,50,50)),null,new Point(n*80+40,40),22,22);
                    if(icon is not null)context.DrawImage(icon,new Rect(n*80+29,29,22,22));
                    Task.Run(()=>Say(page)).GetAwaiter().GetResult();
                }
                catch(Exception error){Console.WriteLine("LOOK "+page.Id+" "+error.GetType().Name+" "+error.Message);}
                n++;
            }
        }
        var sheet=new RenderTargetBitmap(6*80*4,320,384,384,PixelFormats.Pbgra32);sheet.Render(drawing);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(sheet));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"real-icons.png"));encoder.Save(stream);
    }
    static async Task Say(WebWidgetDescriptor page)
    {
        using var client=new HttpClient(new SocketsHttpHandler{AllowAutoRedirect=false,UseCookies=false,AutomaticDecompression=System.Net.DecompressionMethods.All}){Timeout=TimeSpan.FromSeconds(15)};
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent","Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36 Edg/143.0.0.0");
        foreach(var start in new[]{new Uri(page.Url),new Uri(new Uri(page.Url),"/favicon.ico")})
        {
            var at=start;
            for(int hop=0;hop<7;hop++)
            {
                using var answer=await client.GetAsync(at);var body=await answer.Content.ReadAsByteArrayAsync();
                Console.WriteLine($"LOOK   {(int)answer.StatusCode} {at.GetLeftPart(UriPartial.Path)} {answer.Content.Headers.ContentType} {body.Length}");
                if(answer.Headers.Location is {} next){at=new(at,next);continue;}
                if(start.AbsolutePath!="/favicon.ico")foreach(Match link in Regex.Matches(System.Text.Encoding.UTF8.GetString(body),@"<link\b[^>]*>",RegexOptions.IgnoreCase))
                    if(Regex.IsMatch(link.Value,"icon|manifest",RegexOptions.IgnoreCase))Console.WriteLine("LOOK     "+link.Value[..Math.Min(300,link.Value.Length)]);
                break;
            }
        }
    }
}
