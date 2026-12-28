using System.Text;
using UglyToad.PdfPig;

namespace Scout.Core;

public sealed record PdfTextGlyph(string Value,double X,double Y,double Width,double Height,double BaselineX=0,double BaselineY=0,double AdvanceX=0,double AdvanceY=0);
public sealed record PdfSelectablePage(int Number,double Width,double Height,IReadOnlyList<PdfTextGlyph> Glyphs)
{
    public int Nearest(double x,double y)
    {
        int best=-1;double distance=double.MaxValue;
        for(int i=0;i<Glyphs.Count;i++)
        {
            var g=Glyphs[i];double dx=Math.Max(g.X-x,Math.Max(0,x-g.X-g.Width));double dy=Math.Max(g.Y-y,Math.Max(0,y-g.Y-g.Height));
            double score=dy*dy*4+dx*dx;if(score<distance){best=i;distance=score;}
        }
        return best;
    }
    public string Selected(int start,int end)
    {
        if(Glyphs.Count==0)return "";start=Math.Clamp(start,0,Glyphs.Count-1);end=Math.Clamp(end,0,Glyphs.Count-1);if(start>end)(start,end)=(end,start);
        var text=new StringBuilder();PdfTextGlyph? previous=null;
        for(int i=start;i<=end;i++)
        {
            var g=Glyphs[i];
            if(previous is {} p)
            {
                double advance=Math.Sqrt(p.AdvanceX*p.AdvanceX+p.AdvanceY*p.AdvanceY);
                double lineDistance=advance>.001?Math.Abs((g.BaselineX-p.BaselineX)*p.AdvanceY/advance-(g.BaselineY-p.BaselineY)*p.AdvanceX/advance):Math.Abs((g.Y+g.Height)-(p.Y+p.Height));
                double gap=advance>.001?((g.BaselineX-p.BaselineX)*p.AdvanceX+(g.BaselineY-p.BaselineY)*p.AdvanceY)/advance-advance:g.X-(p.X+p.Width);
                double font=Math.Abs(p.AdvanceX)>=Math.Abs(p.AdvanceY)?Math.Max(g.Height,p.Height):Math.Max(g.Width,p.Width);
                if(lineDistance>font*.65&&(text.Length==0||text[^1]!='\n'))text.AppendLine();
                else if(!string.IsNullOrWhiteSpace(g.Value)&&!string.IsNullOrWhiteSpace(p.Value)&&gap>Math.Max(1.2,font*.18))text.Append(' ');
            }
            text.Append(g.Value);previous=g;
        }
        return text.ToString();
    }
}
public static class PdfSelectableText
{
    public static PdfSelectablePage Read(string path,int page,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();using var pdf=PdfDocument.Open(SharedFile.ReadAllBytes(path));
        if(page<1||page>pdf.NumberOfPages)throw new ArgumentOutOfRangeException(nameof(page));
        var source=pdf.GetPage(page);var glyphs=new List<PdfTextGlyph>();
        foreach(var letter in source.Letters)
        {
            cancellation.ThrowIfCancellationRequested();if(glyphs.Count>=100_000)throw new InvalidDataException("PDF page text exceeds the selection budget.");
            var box=letter.GlyphRectangle;
            if(string.IsNullOrEmpty(letter.Value))continue;
            glyphs.Add(new(letter.Value,box.Left,(double)source.Height-box.Top,Math.Max(.5,box.Width),Math.Max(.5,box.Height),letter.StartBaseLine.X,(double)source.Height-letter.StartBaseLine.Y,letter.EndBaseLine.X-letter.StartBaseLine.X,letter.StartBaseLine.Y-letter.EndBaseLine.Y));
        }
        return new(page,(double)source.Width,(double)source.Height,glyphs);
    }
}
