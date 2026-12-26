using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
static class RealIconLook
{
    internal static void Run()
    {
        using var client=new HttpClient(new SocketsHttpHandler{UseCookies=false,AutomaticDecompression=System.Net.DecompressionMethods.All}){Timeout=TimeSpan.FromSeconds(20)};
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent","Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36 Edg/143.0.0.0");
        byte[]? Get(string address){try{return Task.Run(()=>client.GetByteArrayAsync(address)).GetAwaiter().GetResult();}catch(Exception error){Console.WriteLine("LOOK "+address+" "+error.Message);return null;}}
        string Text(string address)=>System.Text.Encoding.UTF8.GetString(Get(address)??[]);
        var pictures=new List<string>();
        void Links(string page)
        {
            foreach(Match link in Regex.Matches(Text(page),@"<link\b[^>]*>|<meta\b[^>]*og:image[^>]*>",RegexOptions.IgnoreCase))
            {
                string line=Regex.Replace(link.Value,@"\s+"," ");
                if(!Regex.IsMatch(line,"icon|manifest|og:image",RegexOptions.IgnoreCase)||line.Contains("stylesheet"))continue;
                Console.WriteLine("LOOK "+page+" "+line[..Math.Min(260,line.Length)]);
                if(Regex.Match(line,@"(?:href|content)=""([^""]+)""") is {Success:true} at&&!line.Contains("manifest"))pictures.Add(new Uri(new Uri(page),at.Groups[1].Value).AbsoluteUri);
            }
        }
        Links("https://music.apple.com/us/new");
        string manifest=Text("https://music.apple.com/manifest.json");Console.WriteLine("LOOK manifest "+Regex.Replace(manifest,@"\s+"," "));
        foreach(Match src in Regex.Matches(manifest,@"""src""\s*:\s*""([^""]+)"""))pictures.Add(new Uri(new Uri("https://music.apple.com/"),src.Groups[1].Value).AbsoluteUri);
        pictures.Add("https://music.apple.com/favicon.ico");
        foreach(string id in new[]{"1108187390"})
        {
            string found=Text("https://itunes.apple.com/lookup?id="+id+"&country=us");
            Console.WriteLine("LOOK store "+Regex.Match(found,@"""trackName"":""[^""]*""").Value+" "+Regex.Match(found,@"""currentVersionReleaseDate"":""[^""]*""").Value);
            if(Regex.Match(found,@"""artworkUrl512""\s*:\s*""([^""]+)""") is {Success:true} art)pictures.Add(art.Groups[1].Value);
        }
        Links("https://www.apple.com/apple-music/");
        var drawing=new DrawingVisual();int n=0;
        using(var context=drawing.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(Color.FromRgb(70,70,70)),null,new Rect(0,0,960,480));
            foreach(string address in pictures.Distinct().Take(18))
            {
                try
                {
                    if(Get(address) is {} file)
                    {
                        var icon=BitmapDecoder.Create(new MemoryStream(file),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames.OrderByDescending(f=>f.PixelWidth).First();
                        Console.WriteLine($"LOOK #{n} {address} {icon.PixelWidth}x{icon.PixelHeight}");
                        context.DrawImage(icon,new Rect(n%6*160+16,n/6*160+16,128,128.0*icon.PixelHeight/icon.PixelWidth));
                    }
                }
                catch(Exception error){Console.WriteLine($"LOOK #{n} {address} {error.GetType().Name}");}
                n++;
            }
        }
        var sheet=new RenderTargetBitmap(960,480,96,96,PixelFormats.Pbgra32);sheet.Render(drawing);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(sheet));using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"real-icons.png"));encoder.Save(stream);
    }
}
