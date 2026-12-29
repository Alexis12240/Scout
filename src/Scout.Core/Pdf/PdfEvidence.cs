using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
namespace Scout.Core;
public record EvidenceBox(double X,double Y,double Width,double Height);
public record PdfEvidencePage(int Page,double Width,double Height,IReadOnlyList<EvidenceBox> Boxes,string Label);
/// <summary>The text of a page and where each of its letters is, so it can be searched any number of times.</summary>
public sealed class PdfSearchPage
{
    readonly int[] owner;readonly float[] places;
    internal PdfSearchPage(int number,string text,int[] owner,float[] places){Number=number;Text=text;this.owner=owner;this.places=places;}
    public int Number {get;}
    public string Text {get;}
    /// <summary>The boxes of a piece of the text, one for each line it crosses, in fractions of the page from its top left corner.</summary>
    public IReadOnlyList<EvidenceBox> Boxes(int start,int length)
    {
        var lines=new List<EvidenceBox>();
        foreach(int letter in owner.Skip(start).Take(length).Where(i=>i>=0).Distinct())
        {
            var box=new EvidenceBox(places[letter*4],places[letter*4+1],places[letter*4+2],places[letter*4+3]);
            // A space has no height, and would break the line in two.
            if(box.Height<=.0005)continue;
            if(lines.Count>0&&lines[^1] is {} last&&box.X>=last.X-.002&&Math.Min(last.Y+last.Height,box.Y+box.Height)-Math.Max(last.Y,box.Y)>=.5*Math.Min(last.Height,box.Height))
            {
                double top=Math.Min(last.Y,box.Y),right=Math.Max(last.X+last.Width,box.X+box.Width),bottom=Math.Max(last.Y+last.Height,box.Y+box.Height);
                lines[^1]=new(last.X,top,right-last.X,bottom-top);
            }
            else lines.Add(box);
        }
        return lines;
    }
}
public static class PdfEvidence
{
    /// <summary>How many pages are read to count matches.</summary>
    public const int MaxSearchedPages=500;
    /// <summary>The pages with text, from the one asked for to the end and then from the start.
    /// A page that cannot be read is passed over: the others still have their matches.</summary>
    public static IEnumerable<PdfSearchPage> SearchPages(string path,int first,CancellationToken token)
    {
        using var pdf=PdfDocument.Open(SharedFile.ReadAllBytes(path));
        int total=pdf.NumberOfPages;first=Math.Clamp(first,1,Math.Max(1,total));
        for(int i=0;i<Math.Min(total,MaxSearchedPages);i++)
        {
            token.ThrowIfCancellationRequested();
            PdfSearchPage? page=null;
            try{page=SearchPage(pdf.GetPage((first-1+i)%total+1));}
            catch(Exception error)when(error is not OperationCanceledException){}
            if(page is not null)yield return page;
        }
    }
    /// <summary>False for a page that is only a picture.</summary>
    public static bool HasText(string path,int page)
    {
        using var pdf=PdfDocument.Open(SharedFile.ReadAllBytes(path));
        return page>=1&&page<=pdf.NumberOfPages&&pdf.GetPage(page).Letters.Any(l=>!string.IsNullOrWhiteSpace(l.Value));
    }
    static PdfSearchPage SearchPage(Page page)=>SearchPage(page,DistinctGlyphs(page.Letters));
    static PdfSearchPage SearchPage(Page page,List<Letter> letters)
    {
        var text=new StringBuilder(letters.Count+64);var owner=new List<int>(letters.Count+64);var places=new float[letters.Count*4];
        double width=Math.Max(1,(double)page.Width),height=Math.Max(1,(double)page.Height);
        for(int i=0;i<letters.Count;i++)
        {
            var box=letters[i].GlyphRectangle;
            places[i*4]=(float)(box.Left/width);places[i*4+1]=(float)((height-box.Top)/height);places[i*4+2]=(float)(box.Width/width);places[i*4+3]=(float)(box.Height/height);
            // Many documents store no spaces: the distance to the letter before is what tells two words apart.
            if(i>0&&Separation(letters[i-1],letters[i]) is char space&&text.Length>0&&!char.IsWhiteSpace(text[^1])){text.Append(space);owner.Add(-1);}
            foreach(char ch in letters[i].Value??""){text.Append(ch);owner.Add(i);}
        }
        return new(page.Number,text.ToString(),owner.ToArray(),places);
    }
    static char? Separation(Letter before,Letter letter)
    {
        double ax=before.EndBaseLine.X-before.StartBaseLine.X,ay=before.EndBaseLine.Y-before.StartBaseLine.Y,advance=Math.Sqrt(ax*ax+ay*ay);
        double dx=letter.StartBaseLine.X-before.StartBaseLine.X,dy=letter.StartBaseLine.Y-before.StartBaseLine.Y;
        double size=Math.Max(1,Math.Max(before.GlyphRectangle.Height,letter.GlyphRectangle.Height));
        if(advance<.001)return Math.Abs(dy)>size*.65?'\n':Math.Abs(dx)>size?' ':null;
        double along=(dx*ax+dy*ay)/advance,across=Math.Abs(dx*ay-dy*ax)/advance;
        return across>size*.65||along<-size?'\n':along-advance>Math.Max(1.2,size*.18)?' ':null;
    }
    /// <summary>Normalized characters of a semantic passage window: the query words are
    /// highlighted only where they gather, not at every occurrence on the page.</summary>
    const int PassageWindow=320;
    static string Normalize(string text)=>string.Concat(Ranking.Normalize(text).Where(char.IsLetterOrDigit));
    public static PdfEvidencePage Locate(string path,string fragment,string query,CancellationToken token,int? targetPage=null)
    {
        using var pdf=PdfDocument.Open(SharedFile.ReadAllBytes(path));
        var clean=Regex.Replace(fragment,@"\[Página \d+\]", " ");
        var needle=Normalize(clean).Trim();if(needle.Length>180)needle=needle[..180];
        PdfEvidencePage? lexical=null,prefix=null,passage=null;int prefixPages=0;double passageShare=0;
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
            if(at<0)
            {
                // Columns, tables and hyphens put the words of the index in another order: the page with most of them together.
                var read=SearchPage(page,letters);
                if(PassageLocator.Find([read.Text],fragment,query,token) is {} found&&found.Share>passageShare&&(found.Asked?read.Boxes(found.Start,found.Length):found.Spans.SelectMany(s=>read.Boxes(s.Start,s.Length)).ToArray()) is {Count:>0} places)
                {
                    passageShare=found.Share;
                    passage=new(page.Number,(double)page.Width,(double)page.Height,places.Select(b=>new EvidenceBox(b.X*(double)page.Width,b.Y*(double)page.Height,b.Width*(double)page.Width,b.Height*(double)page.Height)).ToArray(),ScoutLocalization.Text(UiStrings.PdfEvidencePrefix,ScoutLocalization.CurrentLanguage));
                }
            }
            var ranges=new List<(int Start,int Length)>();(int Distinct,int Count) score=(0,0);
            if(at>=0)ranges.Add((at,Math.Min(length,normalized.Length-at)));
            else (ranges,score)=Passage(normalized,words);
            if(ranges.Count==0)continue;
            var boxes=Merge(ranges.SelectMany(r=>Lines(positions.Skip(r.Start).Take(r.Length).Distinct().Select(i=>letters[i].GlyphRectangle))))
                .Select(r=>new EvidenceBox(r.Left,(double)page.Height-r.Top,r.Width,r.Height)).ToArray();
            var result=new PdfEvidencePage(page.Number,(double)page.Width,(double)page.Height,boxes,ScoutLocalization.Text(exact?UiStrings.PdfEvidenceExact:at>=0?UiStrings.PdfEvidencePrefix:UiStrings.PdfEvidenceKeywords,ScoutLocalization.CurrentLanguage));
            if(exact)return result;
            if(at>=0){prefix=result;prefixPages++;continue;}
            if(score.CompareTo(bestScore)>0){bestScore=score;lexical=result;}
        }
        return (prefixPages==1?prefix:passage??lexical)??new PdfEvidencePage(targetPage is int known&&known>=1&&known<=pdf.NumberOfPages?known:1,1,1,Array.Empty<EvidenceBox>(),ScoutLocalization.Text(UiStrings.PdfEvidenceNotFound,ScoutLocalization.CurrentLanguage));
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
