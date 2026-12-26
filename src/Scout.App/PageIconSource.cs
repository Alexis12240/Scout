using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Scout.Core;
namespace Scout;

/// <summary>Asks a web page for the icon it names, without opening it. Only that page's own site is asked, never a service
/// that gathers icons, and nothing that tells who asks is sent: no cookies, no session, no page it came from.</summary>
internal sealed class PageIconSource(HttpMessageHandler? handler=null)
{
    const int MostHops=6,MostBytes=6<<20,MostIcon=1<<20;
    /// <summary>What the shortcut needs on a screen at 200 %. From here on the page's own icon is better than the one it gives
    /// phones, which has a square background.</summary>
    internal const int Enough=44;
    /// <summary>Pages look for a known browser before they answer.</summary>
    const string Browser="Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36 Edg/143.0.0.0";
    readonly HttpClient client=new(handler??new SocketsHttpHandler{AllowAutoRedirect=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.All}){Timeout=TimeSpan.FromSeconds(15),MaxResponseContentBufferSize=MostBytes};

    internal readonly record struct Named(Uri Address,int Size,bool Phone);

    /// <summary>The best icon as PNG, or nothing when the page does not give one that can be read.</summary>
    internal async Task<byte[]?> Find(WebWidgetDescriptor page)
    {
        var home=new Uri(page.Url);
        var named=new List<Named>();
        // Signed out, some pages lead to another one that signs in; its icon is not this page's.
        if(await Get(home,home) is {} answer&&PageIcons.Owner(answer.From.AbsoluteUri)?.Id==page.Id)
        {
            string text=System.Text.Encoding.UTF8.GetString(answer.Body);
            var (icons,manifest)=await Task.Run(()=>Read(text,answer.From));
            named.AddRange(icons);
            if(manifest is not null&&await Get(manifest,home) is {} list)named.AddRange(ReadManifest(list.Body,list.From));
        }
        named.Add(new(new(home,"/favicon.ico"),0,false));
        BitmapSource? best=null;
        foreach(var one in Order(named).Take(8))
        {
            if(await Get(one.Address,home) is not {} file||file.Body.Length>MostIcon||await Task.Run(()=>Largest(file.Body)) is not {} icon)continue;
            if(best is null||icon.PixelWidth>best.PixelWidth)best=icon;
            if(best.PixelWidth>=Enough)break;
        }
        return best is null?null:Png(best);
    }

    /// <summary>The page's own icons first, the largest before; then those for phones, and last those without a size.</summary>
    internal static IEnumerable<Named> Order(IEnumerable<Named> named)
        =>named.DistinctBy(one=>one.Address).OrderBy(one=>one.Size>=Enough&&!one.Phone?0:one.Phone?1:2).ThenByDescending(one=>one.Size);

    internal static (List<Named> Icons,Uri? Manifest) Read(string html,Uri at)
    {
        var icons=new List<Named>();Uri? manifest=null;
        foreach(Match link in Regex.Matches(html,@"<link\b(?:[^>""']|""[^""]*""|'[^']*')*>",RegexOptions.IgnoreCase,TimeSpan.FromSeconds(2)))
        {
            var parts=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(Match part in Regex.Matches(link.Value,@"([a-z-]+)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s""'>]+))",RegexOptions.IgnoreCase))
                parts.TryAdd(part.Groups[1].Value,WebUtility.HtmlDecode(part.Groups[2].Value+part.Groups[3].Value+part.Groups[4].Value));
            if(!parts.TryGetValue("rel",out var rel)||!parts.TryGetValue("href",out var href)||!Uri.TryCreate(at,href,out var address))continue;
            var kinds=rel.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            bool Is(string kind)=>kinds.Contains(kind,StringComparer.OrdinalIgnoreCase);
            if(Is("manifest"))manifest??=address;
            else if((Is("icon")||Is("apple-touch-icon")||Is("apple-touch-icon-precomposed"))&&Drawable(address,parts.GetValueOrDefault("type")))
                icons.Add(new(address,SizeOf(parts.GetValueOrDefault("sizes")),!Is("icon")));
        }
        return (icons,manifest);
    }

    internal static List<Named> ReadManifest(byte[] json,Uri at)
    {
        var icons=new List<Named>();
        try
        {
            using var file=JsonDocument.Parse(json);
            if(file.RootElement.ValueKind!=JsonValueKind.Object||!file.RootElement.TryGetProperty("icons",out var list)||list.ValueKind!=JsonValueKind.Array)return icons;
            foreach(var one in list.EnumerateArray())
            {
                string? Text(string name)=>one.ValueKind==JsonValueKind.Object&&one.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null;
                string purpose=Text("purpose")??"any";
                // One of a single color is for the system to paint.
                if(Text("src") is not {} src||!Uri.TryCreate(at,src,out var address)||!Drawable(address,Text("type"))||purpose.Trim()=="monochrome")continue;
                icons.Add(new(address,SizeOf(Text("sizes")),!purpose.Contains("any",StringComparison.OrdinalIgnoreCase)));
            }
        }
        catch(JsonException){}
        return icons;
    }

    /// <summary>Windows cannot draw an SVG by itself.</summary>
    static bool Drawable(Uri address,string? type)=>address.Scheme==Uri.UriSchemeHttps&&type?.Contains("svg",StringComparison.OrdinalIgnoreCase)!=true&&!address.AbsolutePath.EndsWith(".svg",StringComparison.OrdinalIgnoreCase);

    static int SizeOf(string? sizes)
        =>(sizes??"").Split(' ',StringSplitOptions.RemoveEmptyEntries).Select(size=>int.TryParse(size.Split('x','X')[0],out int side)?side:0).DefaultIfEmpty().Max();

    /// <summary>The same owner: «music.apple.com» and «apple.com», but not another domain.</summary>
    internal static bool SameSite(Uri address,Uri home)
    {
        string site=string.Join('.',home.Host.Split('.')[^2..]);
        return address.Scheme==Uri.UriSchemeHttps&&address.IsDefaultPort&&address.UserInfo.Length==0
            &&(address.Host.Equals(site,StringComparison.OrdinalIgnoreCase)||address.Host.EndsWith("."+site,StringComparison.OrdinalIgnoreCase));
    }

    async Task<(byte[] Body,Uri From)?> Get(Uri address,Uri home)
    {
        try
        {
            for(int hop=0;hop<MostHops&&SameSite(address,home);hop++)
            {
                using var ask=new HttpRequestMessage(HttpMethod.Get,address);
                ask.Headers.TryAddWithoutValidation("User-Agent",Browser);
                ask.Headers.TryAddWithoutValidation("Accept","text/html,application/xhtml+xml,image/png,image/*,*/*;q=0.8");
                ask.Headers.TryAddWithoutValidation("Accept-Language",UiText.Language+",en;q=0.5");
                using var answer=await client.SendAsync(ask);
                if((int)answer.StatusCode is >=300 and <400&&answer.Headers.Location is {} next){address=new(address,next);continue;}
                return answer.IsSuccessStatusCode?(await answer.Content.ReadAsByteArrayAsync(),address):null;
            }
        }
        catch(Exception error) when(error is HttpRequestException or OperationCanceledException or IOException or InvalidOperationException or UriFormatException){}
        return null;
    }

    /// <summary>An .ico carries several sizes.</summary>
    static BitmapSource? Largest(byte[] file)
    {
        try
        {
            using var stream=new MemoryStream(file);
            var frame=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames.OrderByDescending(frame=>frame.PixelWidth).ThenByDescending(frame=>frame.Format.BitsPerPixel).First();
            frame.Freeze();
            return frame.PixelWidth==frame.PixelHeight?frame:null;
        }
        catch(Exception error) when(error is NotSupportedException or IOException or ArgumentException or InvalidOperationException or COMException or OverflowException){return null;}
    }

    static byte[] Png(BitmapSource icon)
    {
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(icon));
        using var stream=new MemoryStream();encoder.Save(stream);
        return stream.ToArray();
    }
}
