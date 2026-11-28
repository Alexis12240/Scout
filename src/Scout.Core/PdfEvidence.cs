using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
namespace Scout.Core;
public record EvidenceBox(double X,double Y,double Width,double Height);
public record PdfEvidencePage(int Page,double Width,double Height,IReadOnlyList<EvidenceBox> Boxes,string Label);
public static class PdfEvidence
{
    /// <summary>Normalized characters of a semantic passage window: the query words are
    /// highlighted only where they gather, not at every occurrence on the page.</summary>
    const int PassageWindow=320;
    static string Normalize(string text)=>string.Concat(Ranking.Normalize(text).Where(char.IsLetterOrDigit));
    public static PdfEvidencePage Locate(string path,string fragment,string query,CancellationToken token,int? targetPage=null)
    {
        using var pdf=PdfDocument.Open(path);
        var clean=Regex.Replace(fragment,@"\[Página \d+\]", " ");
        var needle=Normalize(clean).Trim();if(needle.Length>180)needle=needle[..180];
        PdfEvidencePage? lexical=null,prefix=null;int prefixPages=0;
        var stop=new[]{"una","uno","los","las","del","por","que","con","para","the","and","this"};
        var words=Regex.Matches(query,@"[\p{L}\p{N}]{3,}").Select(m=>Normalize(m.Value)).Where(w=>!stop.Contains(w)).Distinct().Take(12).ToArray();
        (int Distinct,int Count) bestScore=(0,0);
        // Page evidence bypasses the broad lookup cap, including matches after page 500.
        var pages=targetPage is int requested&&requested>=1&&requested<=pdf.NumberOfPages?new[]{pdf.GetPage(requested)}:pdf.GetPages().Take(500);
        foreach(var page in pages)
        {
            token.ThrowIfCancellationRequested();
            var letters=DistinctGlyphs(page.Letters);
            var text=new StringBuilder();var positions=new List<int>();
            for(int i=0;i<letters.Count;i++)foreach(var ch in Normalize(letters[i].Value)){text.Append(ch);positions.Add(i);}
            string normalized=text.ToString();int at=needle.Length>=12?normalized.IndexOf(needle,StringComparison.Ordinal):-1;
            bool exact=at>=0;int length=needle.Length;
            if(at<0&&needle.Length>=32){at=normalized.IndexOf(needle[..32],StringComparison.Ordinal);length=32;}
            var ranges=new List<(int Start,int Length)>();(int Distinct,int Count) score=(0,0);
            if(at>=0)ranges.Add((at,Math.Min(length,normalized.Length-at)));
            else (ranges,score)=Passage(normalized,words);
            if(ranges.Count==0)continue;
            var boxes=Merge(ranges.SelectMany(r=>Lines(positions.Skip(r.Start).Take(r.Length).Distinct().Select(i=>letters[i].GlyphRectangle))))
                .Select(r=>new EvidenceBox(r.Left,(double)page.Height-r.Top,r.Width,r.Height)).ToArray();
            var result=new PdfEvidencePage(page.Number,(double)page.Width,(double)page.Height,boxes,exact?"Fragmento del resultado localizado en el documento":at>=0?"Inicio del fragmento localizado en el documento":"Palabras de la consulta; no es una explicación de la similitud semántica");
            if(exact)return result;
            if(at>=0){prefix=result;prefixPages++;continue;}
            if(score.CompareTo(bestScore)>0){bestScore=score;lexical=result;}
        }
        return (prefixPages==1?prefix:lexical)??new PdfEvidencePage(targetPage is int known&&known>=1&&known<=pdf.NumberOfPages?known:1,1,1,Array.Empty<EvidenceBox>(),"No se pudo ubicar el fragmento; no se inventan resaltados");
    }

    /// <summary>Simulated bold and OCR layers draw the same glyph twice at almost the same
    /// place. Matching both doubled the text ("uunn") and stacked a second box.</summary>
    static List<Letter> DistinctGlyphs(IReadOnlyList<Letter> letters)
    {
        var kept=new List<Letter>(letters.Count);
        foreach(var letter in letters)
        {
            var r=letter.GlyphRectangle;double tolerance=Math.Max(.5,r.Width*.4);
            bool duplicate=false;
            for(int k=kept.Count-1;k>=0&&k>=kept.Count-64;k--)
            {
                var o=kept[k].GlyphRectangle;
                if(kept[k].Value==letter.Value&&Math.Abs(o.Left-r.Left)<tolerance&&Math.Abs(o.Bottom-r.Bottom)<Math.Max(.5,r.Height*.2)){duplicate=true;break;}
            }
            if(!duplicate)kept.Add(letter);
        }
        return kept;
    }

    /// <summary>Occurrences of the query words in the tightest passage that gathers the
    /// most distinct ones; its score ranks pages the same way.</summary>
    static (List<(int Start,int Length)> Ranges,(int Distinct,int Count) Score) Passage(string normalized,string[] words)
    {
        var hits=new List<(int Start,int Length,int Word)>();
        for(int w=0;w<words.Length;w++){int offset=0,found=0;while((offset=normalized.IndexOf(words[w],offset,StringComparison.Ordinal))>=0&&found++<50){hits.Add((offset,words[w].Length,w));offset+=words[w].Length;}}
        if(hits.Count==0)return ([],(0,0));
        hits.Sort((a,b)=>a.Start.CompareTo(b.Start));
        // The shortest run of occurrences that gathers the most distinct query words
        // within one passage window; ties go to the earliest.
        int bestStart=0,bestEnd=0,bestDistinct=0,bestSpan=int.MaxValue;
        for(int i=0;i<hits.Count;i++)
        {
            var seen=new HashSet<int>();
            for(int j=i;j<hits.Count&&hits[j].Start+hits[j].Length-hits[i].Start<=PassageWindow;j++)
            {
                seen.Add(hits[j].Word);int span=hits[j].Start+hits[j].Length-hits[i].Start;
                if(seen.Count>bestDistinct||seen.Count==bestDistinct&&span<bestSpan){bestDistinct=seen.Count;bestSpan=span;bestStart=i;bestEnd=j;}
            }
        }
        return (hits.Skip(bestStart).Take(bestEnd-bestStart+1).Select(h=>(h.Start,h.Length)).ToList(),(bestDistinct,-bestSpan));
    }

    /// <summary>One box per visual line of a matched run, covering only its glyphs.</summary>
    static IEnumerable<PdfRectangle> Lines(IEnumerable<PdfRectangle> glyphs)
    {
        PdfRectangle? current=null;
        foreach(var g in glyphs)
        {
            if(current is PdfRectangle c&&SameLine(c,g)&&g.Left>=c.Left-1){current=Union(c,g);continue;}
            if(current is PdfRectangle done)yield return done;
            current=g;
        }
        if(current is PdfRectangle last)yield return last;
    }
    static bool SameLine(PdfRectangle a,PdfRectangle b)=>Math.Min(a.Top,b.Top)-Math.Max(a.Bottom,b.Bottom)>=.5*Math.Min(a.Height,b.Height);
    static PdfRectangle Union(PdfRectangle a,PdfRectangle b)=>new(Math.Min(a.Left,b.Left),Math.Min(a.Bottom,b.Bottom),Math.Max(a.Right,b.Right),Math.Max(a.Top,b.Top));

    /// <summary>Boxes of different runs that overlap (a word inside the fragment that is
    /// also a query word) become one box instead of painting the same glyphs twice.</summary>
    static List<PdfRectangle> Merge(IEnumerable<PdfRectangle> boxes)
    {
        var merged=new List<PdfRectangle>();
        foreach(var box in boxes)
        {
            var current=box;
            for(int k=merged.Count-1;k>=0;k--)
            {
                var o=merged[k];
                if(Math.Min(o.Right,current.Right)>Math.Max(o.Left,current.Left)&&SameLine(o,current)){current=Union(o,current);merged.RemoveAt(k);}
            }
            merged.Add(current);
        }
        return merged;
    }
}
