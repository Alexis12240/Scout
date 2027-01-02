using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scout.Core;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

internal static partial class Program
{
    const string PdfReaderUrl="https://github.com/oschwartz10612/poppler-windows/releases/download/v26.09.0-0/Release-26.09.0-0.zip";
    const string PdfReaderSha="7a6f256a0ddf7536182246a5733331bf4677cbcc34f4663774947ad34556c8d0";

    /// <summary>How long a PDF takes to be seen, from asking for it to having its first page drawn, with the real view and the two
    /// real readers: the one that comes with Scout and the one that is left when that one is missing.</summary>
    static async Task RunPdfSpeedChecks(Scout.MainWindow owner,IndexStore store,string library,string root)
    {
        string tools=await PdfReader(Path.Combine(root,"lector"));
        var pdfium=new RuntimeProvisioner(Path.Combine(root,"runtimes"));
        using(var client=new HttpClient{Timeout=TimeSpan.FromMinutes(2)})
            for(int attempt=0;attempt<3&&!pdfium.IsPdfiumInstalled();attempt++)
                try{await pdfium.EnsurePdfiumAsync(client);}catch(Exception error) when(error is HttpRequestException or IOException or TaskCanceledException){await Task.Delay(3000);}
        Environment.SetEnvironmentVariable("SCOUT_PDFIUM_DIR",pdfium.PdfiumDirectory);Scout.PdfiumNative.ResetProbe();
        Check(Scout.PdfiumNative.IsAvailable,"PDF speed: the sizes of the pages are read with the real reader");

        string folder=Path.Combine(library,"pdf-rapidos");Directory.CreateDirectory(folder);
        string text=Path.Combine(folder,"texto.pdf"),scanned=Path.Combine(folder,"escaneado.pdf");
        TextPdf(text,120);ScannedPdf(scanned,6);
        await store.UpdatePathsAsync([text,scanned],[library]);

        var times=new Dictionary<string,List<double>>();
        foreach(bool bundled in new[]{true,false})
        {
            var settings=new ScoutSettings{Roots=[folder],SemanticEnabled=false,SemanticBackend="LlamaCpp",SemanticNativeModelPath=bundled?Path.Combine(tools,"modelo.gguf"):Path.Combine(root,"sin-lector","modelo.gguf")};
            for(int round=0;round<4;round++)
                foreach(string file in new[]{text,scanned})
                {
                    // A new view for each document, as Scout does.
                    var preview=new Scout.PreviewView(settings);
                    var host=new Window{Width=1000,Height=800,Content=preview,ShowInTaskbar=false,ShowActivated=false,Opacity=0};host.Show();await Task.Delay(300);
                    try
                    {
                        string kind=(bundled?"reader of Scout":"without it")+", "+Path.GetFileNameWithoutExtension(file);
                        var hit=new Hit(Path.GetFileName(file),file,"","","Archivo");
                        var clock=Stopwatch.StartNew();var loading=(Task)Call(preview,"Load",hit,store,"")!;
                        double seen=0;
                        while(seen==0&&!loading.IsFaulted&&clock.Elapsed<TimeSpan.FromSeconds(40))
                        {
                            await Task.Delay(5);
                            var items=(System.Collections.IList)Get(preview,"pdfItems")!;
                            if(items.Count>0&&items[0]!.GetType().GetProperty("Image")!.GetValue(items[0]) is BitmapSource)seen=clock.Elapsed.TotalMilliseconds;
                        }
                        if(seen==0)
                        {
                            var left=(System.Collections.IList)Get(preview,"pdfItems")!;
                            Console.WriteLine($"PDF not seen: {loading.Status}, {loading.Exception?.GetBaseException()}, {left.Count} pages, {(left.Count>0?left[0]!.GetType().GetProperty("Error")!.GetValue(left[0]):"")}, {((System.Windows.Controls.TextBlock)preview.FindName("Note")).Text}");
                        }
                        Check(seen>0,$"PDF speed: {kind}: the first page is seen");
                        await loading.WaitAsync(TimeSpan.FromSeconds(40));
                        Console.WriteLine($"MEASURE pdf {kind}, round {round}: seen {seen:F0} ms, all {clock.Elapsed.TotalMilliseconds:F0} ms");
                        if(round>0){if(!times.TryGetValue(kind,out var list))times[kind]=list=[];list.Add(seen);}
                        if(bundled&&round==3&&file==scanned)await PdfPageIsTheSame(preview,tools,scanned);
                    }
                    finally{preview.Dispose();host.Close();}
                }
            if(!bundled)
            {
                var worker=((Lazy<Scout.PersistentMediaWorkerClient>)typeof(Scout.NativeMediaReader).GetField("previewWorker",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!).Value;
                Check(worker.SpawnCount<8,$"PDF speed: without the reader, the same process draws the pages of several documents, {worker.SpawnCount}");
                for(var end=DateTime.UtcNow.AddSeconds(40);worker.IsRunning&&DateTime.UtcNow<end;)await Task.Delay(500);
                Check(!worker.IsRunning,"PDF speed: and it leaves when nothing else is looked at");
            }
        }
        foreach(var (kind,list) in times)Console.WriteLine($"MEASURE pdf median {kind}: {list.Order().ElementAt(list.Count/2):F0} ms");
    }

    /// <summary>The page is taken without packing it, and it has to be the very same picture.</summary>
    static async Task PdfPageIsTheSame(Scout.PreviewView preview,string tools,string file)
    {
        static byte[] Pixels(BitmapSource picture){var same=new FormatConvertedBitmap(picture,PixelFormats.Bgr32,null,0);var all=new byte[same.PixelWidth*4*same.PixelHeight];same.CopyPixels(all,same.PixelWidth*4,0);return all;}
        // The first page is the scanned one, the last document that was opened.
        var shown=await (Task<BitmapSource>)Call(preview,"PdfBitmap",0,900u)!;
        string bin=Path.GetDirectoryName(Directory.GetFiles(tools,"pdftoppm.exe",SearchOption.AllDirectories).Single())!,packed=Path.Combine(tools,"igual");
        using(var process=Process.Start(new ProcessStartInfo(Path.Combine(bin,"pdftoppm.exe"),["-f","1","-l","1","-scale-to-x","900","-scale-to-y","-1","-singlefile","-png",file,packed]){CreateNoWindow=true})!)await process.WaitForExitAsync();
        var before=BitmapFrame.Create(new Uri(packed+".png"),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
        Check(shown.PixelWidth==before.PixelWidth&&shown.PixelHeight==before.PixelHeight&&Pixels(shown).AsSpan().SequenceEqual(Pixels(before)),"PDF speed: the page is the same picture, pixel by pixel");
        var large=await (Task<BitmapSource>)Call(preview,"PdfBitmap",0,3400u)!;
        Check(large.PixelWidth==3400,"PDF speed: a scanned page is drawn also when it is made very large");

        var reader=await (Task<Scout.NativeMediaReader?>)Get(preview,"pdfReader")!;
        var clock=Stopwatch.StartNew();await reader!.VerifyPdfTools(default);Console.WriteLine($"MEASURE pdf reader known: {clock.Elapsed.TotalMilliseconds:F0} ms");
        string library=Directory.GetFiles(bin,"*.dll").OrderBy(p=>new FileInfo(p).Length).First();byte[] original=File.ReadAllBytes(library);
        var changed=(byte[])original.Clone();changed[^1]^=1;File.WriteAllBytes(library,changed);
        bool refused=false;try{await reader.VerifyPdfTools(default);}catch(IOException){refused=true;}
        Check(refused,"PDF speed: a reader that changed is not used, even if it was good before");
        File.WriteAllBytes(library,original);await reader.VerifyPdfTools(default);
    }

    /// <summary>The same package that Scout installs, with its manifest next to a model that is not there.</summary>
    static async Task<string> PdfReader(string folder)
    {
        string zip=Path.Combine(folder,"lector.zip");Directory.CreateDirectory(folder);
        using(var client=new HttpClient{Timeout=TimeSpan.FromMinutes(3)})
            for(int attempt=0;attempt<3&&!File.Exists(zip);attempt++)
                try{byte[] data=await client.GetByteArrayAsync(PdfReaderUrl);if(Convert.ToHexString(SHA256.HashData(data)).Equals(PdfReaderSha,StringComparison.OrdinalIgnoreCase))File.WriteAllBytes(zip,data);}
                catch(Exception error) when(error is HttpRequestException or TaskCanceledException){await Task.Delay(3000);}
        Check(File.Exists(zip),"PDF speed: the reader of PDFs is downloaded");
        ZipFile.ExtractToDirectory(zip,folder,true);
        string bin=Path.GetDirectoryName(Directory.GetFiles(folder,"pdftoppm.exe",SearchOption.AllDirectories).Single())!;
        static string Digest(string path){using var file=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();}
        object Artifact(string name)=>new{Path=Path.Combine(bin,name),Sha256=Digest(Path.Combine(bin,name)),Build="26.09.0-0",License="GPL-2.0-or-later"};
        var missing=new{Path=Path.Combine(folder,"no.exe"),Sha256=new string('0',64),Build="none",License="none"};
        File.WriteAllText(Path.Combine(folder,"media-tools.json"),JsonSerializer.Serialize(new{Ffmpeg=missing,Ffprobe=missing,
            Pdf=new{Rasterizer=Artifact("pdftoppm.exe"),Info=Artifact("pdfinfo.exe"),Libraries=Directory.GetFiles(bin,"*.dll").ToDictionary(p=>Path.GetFileName(p),Digest)}}));
        Console.WriteLine($"MEASURE pdf reader: {Directory.GetFiles(bin,"*.dll").Length} libraries, {Directory.GetFiles(bin).Sum(p=>new FileInfo(p).Length)/1048576.0:F0} MB");
        return folder;
    }

    static void TextPdf(string path,int pages)
    {
        var writer=new PdfDocumentBuilder();var font=writer.AddStandard14Font(Standard14Font.Helvetica);
        for(int number=1;number<=pages;number++)
        {
            var page=writer.AddPage(PageSize.A4);
            for(int line=0;line<44;line++)page.AddText($"Pagina {number}, renglon {line}: la bomba de agua se revisa cada seis meses y se anota.",11,new PdfPoint(60,780-line*16),font);
        }
        File.WriteAllBytes(path,writer.Build());
    }

    /// <summary>Pages that are a photo of paper, with its grain, as a scanner leaves them.</summary>
    static void ScannedPdf(string path,int pages)
    {
        const int wide=1654,tall=2339;var random=new Random(7);var pixels=new byte[wide*tall*3];
        for(int y=0;y<tall;y++)for(int x=0;x<wide;x++)
        {
            bool ink=y%46<14&&x>160&&x<wide-160&&(x/9+y/46*7)%5<3;int at=(y*wide+x)*3,light=(ink?52:226)+random.Next(-14,15);
            pixels[at]=(byte)light;pixels[at+1]=(byte)(light+2);pixels[at+2]=(byte)(light+5);
        }
        var encoder=new JpegBitmapEncoder{QualityLevel=82};encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(wide,tall,200,200,PixelFormats.Bgr24,null,pixels,wide*3)));
        using var picture=new MemoryStream();encoder.Save(picture);byte[] jpeg=picture.ToArray();
        using var file=File.Create(path);var places=new List<long>();
        void Write(string text)=>file.Write(Encoding.ASCII.GetBytes(text));
        void Open(){places.Add(file.Position);Write($"{places.Count} 0 obj\n");}
        Write("%PDF-1.4\n");
        Open();Write("<</Type/Catalog/Pages 2 0 R>>\nendobj\n");
        Open();Write($"<</Type/Pages/Kids[{string.Join(" ",Enumerable.Range(0,pages).Select(i=>$"{5+i} 0 R"))}]/Count {pages}>>\nendobj\n");
        Open();Write($"<</Type/XObject/Subtype/Image/Width {wide}/Height {tall}/ColorSpace/DeviceRGB/BitsPerComponent 8/Filter/DCTDecode/Length {jpeg.Length}>>\nstream\n");file.Write(jpeg);Write("\nendstream\nendobj\n");
        string draw="q 595 0 0 842 0 0 cm /Im0 Do Q";
        Open();Write($"<</Length {draw.Length}>>\nstream\n{draw}\nendstream\nendobj\n");
        for(int i=0;i<pages;i++){Open();Write("<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Resources<</XObject<</Im0 3 0 R>>>>/Contents 4 0 R>>\nendobj\n");}
        long table=file.Position;
        Write($"xref\n0 {places.Count+1}\n0000000000 65535 f \n");foreach(long place in places)Write($"{place:D10} 00000 n \n");
        Write($"trailer\n<</Size {places.Count+1}/Root 1 0 R>>\nstartxref\n{table}\n%%EOF\n");
    }
}
