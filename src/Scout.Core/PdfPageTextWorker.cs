using System.Text.Json;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.PageSegmenter;
using UglyToad.PdfPig.DocumentLayoutAnalysis.ReadingOrderDetector;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;
namespace Scout.Core;
public static class PdfPageTextWorker
{
    public sealed record Request(string Path,long Stamp,long Bytes,int FirstPage,int Count);
    public static int? TryRun(string[] args)
    {
        if(args.FirstOrDefault()!="--pdf-text-worker")return null;
        try
        {
            if(args.Length!=3||new FileInfo(args[1]).Length>32768)return 2;
            var request=JsonSerializer.Deserialize<Request>(File.ReadAllText(args[1]))??throw new InvalidDataException();
            if(!Path.IsPathFullyQualified(request.Path)||request.FirstPage<1||request.Count is <1 or >100||request.Bytes is <=0 or >2147483648)throw new InvalidDataException("Solicitud de texto PDF inválida.");
            bool Current(){var f=new FileInfo(request.Path);return f.Exists&&f.Length==request.Bytes&&f.LastWriteTimeUtc.Ticks==request.Stamp;}
            if(!Current())throw new IOException("El PDF cambió antes de extraer texto.");
            using var pdf=PdfDocument.Open(SharedFile.ReadAllBytes(request.Path));var pages=new List<PdfTextPage>();int characters=0;
            for(int number=request.FirstPage;number<=pdf.NumberOfPages&&pages.Count<request.Count;number++)
            {
                var page=pdf.GetPage(number);var words=page.GetWords(NearestNeighbourWordExtractor.Instance).ToArray();string text;
                try{text=string.Join("\n",UnsupervisedReadingOrderDetector.Instance.Get(DocstrumBoundingBoxes.Instance.GetBlocks(words)).Select(b=>b.Text));}
                catch(Exception ex) when(ex is ArgumentException or InvalidOperationException){text=string.Join(" ",words.Select(w=>w.Text));}
                if(text.Length>4_000_000)throw new IOException("La página PDF supera el presupuesto de texto por unidad; cobertura aún incompleta.");
                if(pages.Count>0&&characters+text.Length>1_000_000)break;
                bool needsOcr=words.Length==0||page.GetImages().Any(image=>image.Bounds.Width*image.Bounds.Height>=page.Width*page.Height*.15);
                pages.Add(new(number,text,needsOcr));characters+=text.Length;
            }
            if(!Current())throw new IOException("El PDF cambió durante la extracción.");
            using var output=new FileStream(args[2],FileMode.CreateNew,FileAccess.Write,FileShare.None);JsonSerializer.Serialize(output,new PdfTextBatch(pdf.NumberOfPages,pages));return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex.Message);return 3;}
    }
}
