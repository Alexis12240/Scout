using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
namespace Scout.Core;
public record EvidenceBox(double X,double Y,double Width,double Height);
public record PdfEvidencePage(int Page,double Width,double Height,IReadOnlyList<EvidenceBox> Boxes,string Label);
public static class PdfEvidence
{
    static string Normalize(string text)=>string.Concat(Ranking.Normalize(text).Where(char.IsLetterOrDigit));
    public static PdfEvidencePage Locate(string path,string fragment,string query,CancellationToken token,int? targetPage=null)
    {
        using var pdf=PdfDocument.Open(path);
        var clean=Regex.Replace(fragment,@"\[Página \d+\]", " ");
        var needle=Normalize(clean).Trim();if(needle.Length>180)needle=needle[..180];
        PdfEvidencePage? lexical=null,prefix=null;int prefixPages=0;
        var stop=new[]{"una","uno","los","las","del","por","que","con","para","the","and","this"};
        var words=Regex.Matches(query,@"[\p{L}\p{N}]{3,}").Select(m=>Normalize(m.Value)).Where(w=>!stop.Contains(w)).Distinct().Take(12).ToArray();
        int bestScore=0;
        // Page evidence bypasses the broad lookup cap, including matches after page 500.
        var pages=targetPage is int requested&&requested>=1&&requested<=pdf.NumberOfPages?new[]{pdf.GetPage(requested)}:pdf.GetPages().Take(500);
        foreach(var page in pages)
        {
            token.ThrowIfCancellationRequested();
            var text=new StringBuilder();var positions=new List<int>();var letters=page.Letters;
            for(int i=0;i<letters.Count;i++)foreach(var ch in Normalize(letters[i].Value)){text.Append(ch);positions.Add(i);}
            string normalized=text.ToString();int at=needle.Length>=12?normalized.IndexOf(needle,StringComparison.Ordinal):-1;
            bool exact=at>=0;int length=needle.Length;
            if(at<0&&needle.Length>=32){at=normalized.IndexOf(needle[..32],StringComparison.Ordinal);length=32;}
            var ranges=new List<(int Start,int Length)>();
            if(at>=0)ranges.Add((at,Math.Min(length,normalized.Length-at)));
            else foreach(var word in words){int offset=0,hits=0;while((offset=normalized.IndexOf(word,offset,StringComparison.Ordinal))>=0&&hits++<50){ranges.Add((offset,word.Length));offset+=word.Length;}}
            if(ranges.Count==0)continue;
            var selected=ranges.SelectMany(r=>positions.Skip(r.Start).Take(r.Length)).Distinct().Select(i=>letters[i].GlyphRectangle).ToArray();
            var boxes=selected.GroupBy(r=>Math.Round(r.Bottom/3)*3).Select(line=>new EvidenceBox(line.Min(r=>r.Left),(double)page.Height-line.Max(r=>r.Top),line.Max(r=>r.Right)-line.Min(r=>r.Left),line.Max(r=>r.Top)-line.Min(r=>r.Bottom))).ToArray();
            var result=new PdfEvidencePage(page.Number,(double)page.Width,(double)page.Height,boxes,exact?"Fragmento del resultado localizado en el documento":at>=0?"Inicio del fragmento localizado en el documento":"Palabras de la consulta; no es una explicación de la similitud semántica");
            if(exact)return result;
            if(at>=0){prefix=result;prefixPages++;continue;}
            if(ranges.Count>bestScore){bestScore=ranges.Count;lexical=result;}
        }
        return (prefixPages==1?prefix:lexical)??new PdfEvidencePage(targetPage is int known&&known>=1&&known<=pdf.NumberOfPages?known:1,1,1,Array.Empty<EvidenceBox>(),"No se pudo ubicar el fragmento; no se inventan resaltados");
    }
}
