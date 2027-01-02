using System.IO;
using System.Net.Http;
using System.Text;
using Scout.Core;

internal static partial class Program
{
    /// <summary>Opening Scout only to look at two PDFs, without searching anything, and hiding it: a minute later they are out
    /// of its memory. With the real reader of PDFs and in real time.</summary>
    static async Task RunSeenDocumentsChecks(Scout.MainWindow window,string root)
    {
        var reader=new RuntimeProvisioner(Path.Combine(root,"runtimes"));
        using(var client=new HttpClient{Timeout=TimeSpan.FromMinutes(2)})
            for(int attempt=0;attempt<3&&!reader.IsPdfiumInstalled();attempt++)
                try{await reader.EnsurePdfiumAsync(client);}catch(Exception error) when(error is HttpRequestException or IOException or TaskCanceledException){await Task.Delay(3000);}
        Environment.SetEnvironmentVariable("SCOUT_PDFIUM_DIR",reader.PdfiumDirectory);Scout.PdfiumNative.ResetProbe();
        Check(Scout.PdfiumNative.IsAvailable,"seen documents: the reader of PDFs is there");

        async Task Hidden(){if(window.IsVisible)Call(window,"LeaveScout");for(var end=DateTime.UtcNow.AddSeconds(20);window.IsVisible&&DateTime.UtcNow<end;)await Task.Delay(50);window.Hide();}
        async Task<bool> Until(Func<bool> done,int seconds)
        {
            for(var end=DateTime.UtcNow.AddSeconds(seconds);DateTime.UtcNow<end;await Task.Delay(1000)){Call(window,"ReleaseIdleModel");if(done())return true;}
            return done();
        }
        // What the last search left has already gone, and nobody searches again.
        await Hidden();Set(window,"semanticLastUse",DateTime.UtcNow-TimeSpan.FromMinutes(6));Set(window,"backgroundSearchLastUse",DateTime.MinValue);
        Check(await Until(()=>Equals(Get(window,"idleCachesClearedFor"),Get(window,"semanticLastUse")),20),"seen documents: the caches of the last search are already empty");

        Call(window,"ShowScout");await Task.Delay(300);
        string first=LargePdf(Path.Combine(root,"visto-uno.pdf")),second=LargePdf(Path.Combine(root,"visto-dos.pdf"));
        Check(await Task.Run(()=>Scout.PdfiumNative.TryGetPageAspects(first,out var one)&&one.Count==1&&Scout.PdfiumNative.TryGetPageAspects(second,out var two)&&two.Count==1),"seen documents: both PDFs are read");
        GC.Collect();var open=Scout.WindowMemory.Read();
        await Hidden();
        double Left()=>(open.Data-Scout.WindowMemory.Read().Data)/1048576.0;
        bool early=await Until(()=>Left()>35,20);
        Check(!early,"seen documents: right after hiding they are still there, in case Scout comes back");
        bool gone=await Until(()=>Left()>35,75);
        Check(gone,$"seen documents: a minute after hiding they are out of the memory, {Left():F0} of 48 MB");
        Check(await Task.Run(()=>Scout.PdfiumNative.TryGetPageAspects(first,out var again)&&again.Count==1),"seen documents: and they open again");
    }

    /// <summary>One page and 24 MB that are not drawn, as in a scanned document.</summary>
    static string LargePdf(string path)
    {
        using var file=File.Create(path);var places=new List<long>();
        void Write(string text)=>file.Write(Encoding.ASCII.GetBytes(text));
        void Open(){places.Add(file.Position);Write($"{places.Count} 0 obj\n");}
        Write("%PDF-1.4\n");
        Open();Write("<</Type/Catalog/Pages 2 0 R>>\nendobj\n");
        Open();Write("<</Type/Pages/Kids[3 0 R]/Count 1>>\nendobj\n");
        Open();Write("<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 300]>>\nendobj\n");
        var filling=new byte[24<<20];Array.Fill(filling,(byte)'a');
        Open();Write($"<</Length {filling.Length}>>\nstream\n");file.Write(filling);Write("\nendstream\nendobj\n");
        long table=file.Position;
        Write($"xref\n0 {places.Count+1}\n0000000000 65535 f \n");foreach(long place in places)Write($"{place:D10} 00000 n \n");
        Write($"trailer\n<</Size {places.Count+1}/Root 1 0 R>>\nstartxref\n{table}\n%%EOF\n");
        return path;
    }
}
