using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

/// <summary>Temporary: how the pages look in a small window, with nobody signed in.</summary>
static class PageLook
{
    internal static void Run()
    {
        try{Task.Run(Look).Wait(TimeSpan.FromMinutes(4));}
        catch(Exception error){Console.WriteLine("LOOK "+error.Message);}
    }

    static async Task Look()
    {
        string edge=new[]{Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.ProgramFiles}.Select(f=>Path.Combine(Environment.GetFolderPath(f),@"Microsoft\Edge\Application\msedge.exe")).First(File.Exists);
        string folder=Path.Combine(Path.GetTempPath(),"look-"+Guid.NewGuid().ToString("N"));
        using var process=Process.Start(new ProcessStartInfo(edge,$"--headless=new --disable-gpu --no-first-run --remote-debugging-port=9333 --user-data-dir=\"{folder}\" about:blank"){UseShellExecute=false})!;
        using var http=new HttpClient();
        for(int i=0;i<30;i++){try{await http.GetStringAsync("http://127.0.0.1:9333/json/version");break;}catch(HttpRequestException){await Task.Delay(500);}}
        (string Name,string Url,int Width,int Height)[] pages=
        [
            ("whatsapp","https://web.whatsapp.com/",370,440),("apple","https://music.apple.com/us/new",370,440),("spotify","https://open.spotify.com/",370,440),("youtube","https://music.youtube.com/",370,440),
            ("calendar","https://calendar.google.com/",370,440),("apple-wide","https://music.apple.com/us/new",900,700),("spotify-wide","https://open.spotify.com/",900,700),("youtube-wide","https://music.youtube.com/",900,700),
            ("spotify-embed","https://open.spotify.com/embed/album/4aawyAB9vmqN3uQ7FjRGTy",370,352),("apple-embed","https://embed.music.apple.com/us/album/1440857781",370,440)
        ];
        await Task.WhenAll(pages.Select(async page=>
        {
            try
            {
                using var asked=await http.PutAsync("http://127.0.0.1:9333/json/new?about:blank",null);
                string address=JsonDocument.Parse(await asked.Content.ReadAsStringAsync()).RootElement.GetProperty("webSocketDebuggerUrl").GetString()!;
                using var socket=new ClientWebSocket();await socket.ConnectAsync(new(address),default);
                int id=0;
                async Task<JsonElement> Call(string method,object with)
                {
                    int mine=++id;
                    await socket.SendAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{id=mine,method,@params=with})),WebSocketMessageType.Text,true,default);
                    while(true)
                    {
                        using var whole=new MemoryStream();var buffer=new byte[1<<16];WebSocketReceiveResult got;
                        do{got=await socket.ReceiveAsync(buffer,default);whole.Write(buffer,0,got.Count);}while(!got.EndOfMessage);
                        var said=JsonDocument.Parse(whole.ToArray()).RootElement;
                        if(said.TryGetProperty("id",out var which)&&which.GetInt32()==mine)return said;
                    }
                }
                await Call("Emulation.setDeviceMetricsOverride",new{width=page.Width,height=page.Height,deviceScaleFactor=2,mobile=false});
                await Call("Page.navigate",new{url=page.Url});
                await Task.Delay(20000);
                var fit=await Call("Runtime.evaluate",new{expression="innerWidth+' '+document.documentElement.scrollWidth+' '+document.title+' '+location.href",returnByValue=true});
                Console.WriteLine($"LOOK {page.Name}: {fit.GetProperty("result").GetProperty("result").GetProperty("value").GetString()}");
                var shot=await Call("Page.captureScreenshot",new{format="png"});
                File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory,"look-"+page.Name+".png"),shot.GetProperty("result").GetProperty("data").GetBytesFromBase64());
            }
            catch(Exception error){Console.WriteLine($"LOOK {page.Name}: {error.Message}");}
        }));
        process.Kill(entireProcessTree:true);
    }
}
