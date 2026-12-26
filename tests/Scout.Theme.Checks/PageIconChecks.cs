using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scout.Core;

/// <summary>What a page is asked for its icon, with made-up answers.</summary>
static class PageIconChecks
{
    sealed class Site(Dictionary<string,Func<HttpResponseMessage>> answers):HttpMessageHandler
    {
        internal readonly List<string> Asked=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            string address=request.RequestUri!.AbsoluteUri;
            lock(Asked)Asked.Add(address);
            if(request.Headers.Contains("Cookie")||request.Headers.Referrer is not null)throw new Exception("Al pedir un icono se dijo quién lo pide.");
            return Task.FromResult(answers.TryGetValue(address,out var answer)?answer():new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    internal static void Run()
    {
        var page=WebWidgetCatalog.FindById("youtube-music")!;
        const string Home="https://music.youtube.com/";
        // The largest of its own icons, by a relative address; the one for phones, the drawing and the one of another site are left.
        Same(Ask(new(){[Home]=Html("""
            <link href='/small.png' rel='icon' sizes='16x16'><link rel="shortcut icon" sizes="48x48 96x96" href="img/large.png?a=1&amp;b=2">
            <link rel="apple-touch-icon" sizes="180x180" href="/phone.png"><link rel="icon" type="image/svg+xml" href="/draw.svg"><link rel="icon" sizes="512x512" href="https://icons.example/other.png">
            """),[Home+"img/large.png?a=1&b=2"]=Picture(96),[Home+"small.png"]=Picture(16),[Home+"phone.png"]=Picture(180)},out var asked),96,"el icono más grande de la página");
        if(asked.Any(address=>address.Contains("example")||address.Contains("svg")))throw new Exception("Se pidió un icono a otro sitio: "+string.Join(' ',asked));
        // Nothing but a small one of its own: the phones' is sharper.
        Same(Ask(new(){[Home]=Html("<link rel=icon href=/small.png sizes=16x16><link rel=apple-touch-icon href=/phone.png>"),[Home+"small.png"]=Picture(16),[Home+"phone.png"]=Picture(180)},out _),180,"el icono para teléfonos");
        // Named in the list the page keeps for being installed.
        Same(Ask(new(){[Home]=Html("<link rel=manifest href=/app.json>"),[Home+"app.json"]=Text("""{"icons":[{"src":"app/192.png","sizes":"192x192"},{"src":"/mono.png","sizes":"512x512","purpose":"monochrome"}]}"""),[Home+"app/192.png"]=Picture(192),[Home+"mono.png"]=Picture(512)},out _),192,"el icono de la lista de la página");
        // The page says one thing and that list another: the page wins, as with the new icon of Apple Music.
        Same(Ask(new(){[Home]=Html("<link rel=manifest href=/app.json><link rel=icon href=/small.png sizes=32x32><link rel=apple-touch-icon href=/phone.png sizes=180x180>"),[Home+"small.png"]=Picture(32),[Home+"phone.png"]=Picture(180),[Home+"app.json"]=Text("""{"icons":[{"src":"/old.png","sizes":"192x192"}]}"""),[Home+"old.png"]=Picture(192)},out _),180,"el icono que dice la página antes que el de la lista");
        // Signed out it leads to another page, whose icon is not this one's; the site's own is still there.
        var signIn=()=>{var answer=new HttpResponseMessage(HttpStatusCode.Found);answer.Headers.Location=new("https://accounts.youtube.com/in");return answer;};
        Same(Ask(new(){[Home]=signIn,["https://accounts.youtube.com/in"]=Html("<link rel=icon href=/in.png sizes=96x96>"),["https://accounts.youtube.com/in.png"]=Picture(96),[Home+"favicon.ico"]=Picture(32)},out _),32,"el icono del sitio y no el de entrar");
        // Many icons on another site do not take the turn of the one at the usual address.
        Same(Ask(new(){[Home]=Html(string.Concat(Enumerable.Range(1,12).Select(n=>$"<link rel=icon sizes={n*48}x{n*48} href=https://pictures.example/{n}.png>"))),[Home+"favicon.ico"]=Picture(64)},out asked),64,"el icono de siempre del sitio");
        if(asked.Any(address=>address.Contains("example")))throw new Exception("Se pidió un icono a otro sitio.");
        // Google Calendar without a session: its open list, and the pictures where Google keeps them.
        Same(Ask(new(){["https://calendar.google.com/calendar/manifest.json"]=Text("""{"icons":[{"src":"https:\/\/www.gstatic.com\/c.png","sizes":"192x192"}]}"""),["https://www.gstatic.com/c.png"]=Picture(192)},out _,"google-calendar"),192,"el icono de Google Calendar");
        // Something that is not an icon, and no answer at all: the drawing stays.
        if(Ask(new(){[Home]=Html("<link rel=icon href=/bad.png sizes=96x96>"),[Home+"bad.png"]=Text("no soy un icono")},out _) is not null||Ask([],out _) is not null)throw new Exception("Se aceptó algo que no es un icono.");
        // One that fills its square is cut at the corners, and one with its own shape is left alone.
        var full=Enumerable.Repeat((byte)255,48*48*4).ToArray();Scout.PageIconSource.RoundCorners(full,48);
        var shaped=Enumerable.Repeat((byte)255,48*48*4).ToArray();shaped[3]=0;var before=shaped.ToArray();Scout.PageIconSource.RoundCorners(shaped,48);
        if(full[3]!=0||full[(24*48+24)*4+3]!=255||full[24*4+3]!=255||!shaped.SequenceEqual(before))throw new Exception("Las esquinas del icono no quedan bien.");
        // Kept: a small one given on opening does not take the place of the large one, and what is sharp and new is not asked again.
        string folder=Path.Combine(AppContext.BaseDirectory,"icons-asked");if(Directory.Exists(folder))Directory.Delete(folder,true);
        var icons=new Scout.PageIcons(folder);
        if(!icons.Wants(page)||!icons.Keep(page,Draw(16))||!icons.Keep(page,Draw(96),asked:true)||icons.Keep(page,Draw(16))||icons.Wants(page))throw new Exception("No se guarda el icono más nítido.");
        File.SetLastWriteTimeUtc(Path.Combine(folder,page.Id+".png"),DateTime.UtcNow.AddDays(-31));
        if(!icons.Wants(page))throw new Exception("Un icono viejo no se vuelve a pedir.");
        if(!icons.Keep(page,Draw(16),asked:true)||icons.Wants(page))throw new Exception("Un icono chico se pide cada vez.");
        File.SetLastWriteTimeUtc(Path.Combine(folder,page.Id+".png"),DateTime.UtcNow.AddDays(-2));
        if(!icons.Wants(page))throw new Exception("Un icono chico no se vuelve a pedir al otro día.");
        Console.WriteLine("PASS Iconos de las páginas: el más nítido, solo de su propio sitio, y el dibujo cuando no hay.");
    }

    static byte[]? Ask(Dictionary<string,Func<HttpResponseMessage>> answers,out List<string> asked,string id="youtube-music")
    {
        var site=new Site(answers);asked=site.Asked;
        return Task.Run(()=>new Scout.PageIconSource(site).Find(WebWidgetCatalog.FindById(id)!)).GetAwaiter().GetResult();
    }

    static void Same(byte[]? png,int side,string what)
    {
        int found=png is null?0:BitmapDecoder.Create(new MemoryStream(png),BitmapCreateOptions.None,BitmapCacheOption.OnLoad).Frames[0].PixelWidth;
        if(found!=side)throw new Exception($"No se tomó {what}: {found} en vez de {side}.");
    }

    static Func<HttpResponseMessage> Html(string text)=>()=>new(HttpStatusCode.OK){Content=new StringContent("<!doctype html><head>"+text+"</head>",Encoding.UTF8,"text/html")};
    static Func<HttpResponseMessage> Text(string text)=>()=>new(HttpStatusCode.OK){Content=new StringContent(text)};
    static Func<HttpResponseMessage> Picture(int side){var png=Draw(side);return ()=>new(HttpStatusCode.OK){Content=new ByteArrayContent(png)};}

    static byte[] Draw(int side)
    {
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(side,side,96,96,PixelFormats.Gray8,null,new byte[side*side],side)));
        using var stream=new MemoryStream();encoder.Save(stream);
        return stream.ToArray();
    }
}
