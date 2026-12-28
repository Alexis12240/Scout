using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scout.Core;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

internal static partial class Program
{
    /// <summary>One coming or going of the document at the side, frame by frame.</summary>
    sealed class SideWatch : IDisposable
    {
        readonly FrameworkElement side,list;readonly Stopwatch watch=Stopwatch.StartNew();readonly List<(double At,double Left,double Opacity,bool Seen)> frames=[];double last;
        internal int Layouts{get;private set;}
        internal SideWatch(FrameworkElement side,FrameworkElement list){this.side=side;this.list=list;last=list.ActualWidth;CompositionTarget.Rendering+=OnFrame;list.SizeChanged+=OnSize;}
        void OnSize(object? s,SizeChangedEventArgs e){if(e.WidthChanged)Layouts++;}
        void OnFrame(object? s,EventArgs e)
        {
            var panel=(FrameworkElement)side.Parent;bool seen=side.IsVisible&&side.Opacity>.01;double left=panel.ActualWidth;
            // How much of it is inside the panel.
            if(seen)left=Math.Min(left,side.TranslatePoint(default,panel).X);
            frames.Add((watch.Elapsed.TotalMilliseconds,left,side.Opacity,seen));
        }
        /// <summary>When it began to move, when it stopped, and the longest wait between two frames meanwhile.</summary>
        internal (double Began,double Ended,int Frames,double Worst,double Back) Tell()
        {
            int first=-1,end=-1;double back=0;
            for(int i=1;i<frames.Count;i++)if((frames[i].Seen||frames[i-1].Seen)&&(Math.Abs(frames[i].Left-frames[i-1].Left)>.4||Math.Abs(frames[i].Opacity-frames[i-1].Opacity)>.01||frames[i].Seen!=frames[i-1].Seen)){if(first<0)first=i;end=i;}
            if(first<0)return (0,0,0,0,0);
            double worst=0;for(int i=first;i<=end;i++)worst=Math.Max(worst,frames[i].At-frames[i-1].At);
            // Coming, it only goes one way; so does going.
            double way=Math.Sign(frames[end].Left-frames[first].Left);
            for(int i=first+1;i<=end;i++)if(frames[i].Seen&&frames[i-1].Seen)back=Math.Max(back,-way*(frames[i].Left-frames[i-1].Left));
            return (frames[first].At,frames[end].At,end-first,worst,back);
        }
        public void Dispose(){CompositionTarget.Rendering-=OnFrame;list.SizeChanged-=OnSize;}
    }

    /// <summary>What was written, with several kinds of document, and Tab going from one filter to another.</summary>
    static void WriteSideDocuments(string library)
    {
        var body=new StringBuilder();
        for(int i=0;i<420;i++)
        {
            if(i%30==0)body.Append($"<w:p><w:pPr><w:outlineLvl w:val=\"0\"/></w:pPr><w:r><w:rPr><w:b/><w:sz w:val=\"32\"/></w:rPr><w:t>Part {i/30+1}</w:t></w:r></w:p>");
            if(i%45==20)
            {
                body.Append("<w:tbl><w:tblPr><w:tblW w:w=\"9000\" w:type=\"dxa\"/></w:tblPr><w:tblGrid><w:gridCol w:w=\"3000\"/><w:gridCol w:w=\"3000\"/><w:gridCol w:w=\"3000\"/></w:tblGrid>");
                for(int r=0;r<8;r++){body.Append("<w:tr>");for(int c=0;c<3;c++)body.Append($"<w:tc><w:tcPr><w:tcW w:w=\"3000\" w:type=\"dxa\"/></w:tcPr><w:p><w:r><w:t>Cell {r} {c}</w:t></w:r></w:p></w:tc>");body.Append("</w:tr>");}
                body.Append("</w:tbl>");
            }
            body.Append($"<w:p><w:r><w:t xml:space=\"preserve\">Paragraph {i} {(i%12==0?"cobaltword ":"")}about the slow river that goes through the valley and the towns that were built beside it, one after another, </w:t></w:r><w:r><w:rPr><w:i/></w:rPr><w:t>with their bridges and their mills.</w:t></w:r></w:p>");
        }
        // Without styles Scout does not know how it looks, and shows its text.
        foreach(bool drawn in new[]{true,false})
        using(var zip=ZipFile.Open(Path.Combine(library,drawn?"cobaltword report.docx":"cobaltplain report.docx"),ZipArchiveMode.Create))
        {
            void Add(string name,string text){using var to=new StreamWriter(zip.CreateEntry(name).Open(),new UTF8Encoding(false));to.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"+text);}
            Add("[Content_Types].xml","<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
            Add("_rels/.rels","<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
            if(drawn)
            {
                Add("word/_rels/document.xml.rels","<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"s\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>");
                Add("word/styles.xml","<w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"Arial\"/><w:sz w:val=\"20\"/></w:rPr></w:rPrDefault></w:docDefaults></w:styles>");
            }
            Add("word/document.xml","<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>"+(drawn?body.ToString():body.ToString().Replace("cobaltword","cobaltplain"))+"<w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\"/></w:sectPr></w:body></w:document>");
        }
        var pdf=new PdfDocumentBuilder();var font=pdf.AddStandard14Font(Standard14Font.Helvetica);
        for(int p=0;p<40;p++){var page=pdf.AddPage(PageSize.A4);for(int l=0;l<40;l++)page.AddText($"Line {l} of page {p+1}{(l%10==0?" cobaltpdf":"")} about the slow river that goes through the valley.",11,new PdfPoint(50,780-l*18),font);}
        File.WriteAllBytes(Path.Combine(library,"cobaltpdf book.pdf"),pdf.Build());
        string folder=Path.Combine(library,"cobaltfolder");Directory.CreateDirectory(folder);
        for(int i=0;i<60;i++)File.WriteAllText(Path.Combine(folder,$"entry {i:D2}.txt"),"Something short "+i);
        File.WriteAllText(Path.Combine(library,"cobalttext notes.txt"),string.Join("\n",Enumerable.Range(0,600).Select(i=>$"Line {i} {(i%20==0?"cobalttext":"")} about the slow river")));
    }

    /// <summary>The document comes to the side and goes away, as when Tab goes from one filter to the next.</summary>
    static async Task RunSmoothSideChecks(Scout.MainWindow window,Action<bool,string> Check,Func<string,Func<Task>,Task> Part,Func<Func<bool>,string,Task> Until)
    {
        var query=(TextBox)Get(window,"QueryBox")!;var list=(ListBox)Get(window,"Results")!;
        var side=(FrameworkElement)Get(window,"PreviewHost")!;var column=(ColumnDefinition)Get(window,"PreviewColumn")!;
        bool There()=>(bool)Get(window,"BesideIsOpen")!&&side.IsVisible&&side.Opacity==1;
        bool Loaded()=>There()&&((Panel)side).Children.OfType<Scout.PreviewView>().LastOrDefault() is {Opacity:>0} view&&((FrameworkElement)view.FindName("LoadingShape")).Visibility!=Visibility.Visible&&Get(view,"currentSurface")!.ToString() is not "Nothing";
        bool Gone()=>!side.IsVisible&&column.ActualWidth<1;
        foreach(string kind in new[]{"text","folder","word","plain","pdf","word"})
        {
            string word="cobalt"+kind;
            Call(window,"ChooseFilter",SearchModes.Apps);query.Text=word;query.CaretIndex=word.Length;
            await Until(Gone,"the side empty before "+kind);await Task.Delay(400);
            using(var way=new SideWatch(side,list))
            {
                await Part(kind+" in",async()=>
                {
                    Call(window,"ChooseFilter",SearchModes.All);
                    await Until(()=>list.SelectedItem is Scout.ResultItem item&&item.Hit.Title.StartsWith(word,StringComparison.Ordinal)&&side.IsVisible&&Loaded(),"the "+kind+" at the side");
                    await Task.Delay(700);
                });
                var told=way.Tell();
                Console.WriteLine($"INFO smooth {kind} in: began {told.Began:F0} ms, over {told.Ended:F0} ms, {told.Frames} frames, worst wait {told.Worst:F0} ms, list laid out {way.Layouts} times, went back {told.Back:F1}");
                Check(way.Layouts<=2,$"smooth: the {kind} comes in without laying the list out again in each frame ({way.Layouts} times)");
                Check(told.Back<1,$"smooth: the {kind} comes in one way ({told.Back:F1} back)");
            }
            using(var way=new SideWatch(side,list))
            {
                await Part(kind+" out",async()=>{Call(window,"ChooseFilter",SearchModes.Apps);await Until(Gone,"the "+kind+" gone");await Task.Delay(300);});
                var told=way.Tell();
                Console.WriteLine($"INFO smooth {kind} out: began {told.Began:F0} ms, over {told.Ended:F0} ms, {told.Frames} frames, worst wait {told.Worst:F0} ms, list laid out {way.Layouts} times, went back {told.Back:F1}");
                Check(way.Layouts<=2,$"smooth: the {kind} goes without laying the list out again in each frame ({way.Layouts} times)");
            }
        }
        // It is asked for again while it leaves: the same one comes back from where it was.
        query.Text="cobaltword";Call(window,"ChooseFilter",SearchModes.All);await Until(Loaded,"the document before it is called back");await Task.Delay(300);
        var held=((Panel)side).Children.OfType<Scout.PreviewView>().Single();
        Call(window,"MoveBeside",false);await Task.Delay(60);
        double least=side.Opacity;bool leaving=(bool)Get(window,"besideLeaves")!;
        await (Task)Call(window,"ShowSelectionCard")!;await Until(There,"the document that was called back");
        Check(ReferenceEquals(((Panel)side).Children.OfType<Scout.PreviewView>().Single(),held)&&!(bool)Get(window,"besideLeaves")!,$"smooth: called back half way, the same document returns (was leaving {leaving}, at {least:F2})");
        // Tab pressed several times in a row, faster than anything can come in.
        query.Text="cobaltword";Call(window,"ChooseFilter",SearchModes.All);await Until(()=>side.IsVisible&&Loaded(),"the document before going through the filters");await Task.Delay(500);
        using(var way=new SideWatch(side,list))
        {
            await Part("tab, tab, tab",async()=>
            {
                foreach(string next in new[]{SearchModes.Documents,SearchModes.Photos,SearchModes.Apps,SearchModes.Videos,SearchModes.Audio,SearchModes.Files}){Call(window,"ChooseFilter",next);await Task.Delay(140);}
                await Until(()=>side.IsVisible&&Loaded(),"the document again after the filters");await Task.Delay(700);
            });
            var told=way.Tell();Console.WriteLine($"INFO smooth tab: over {told.Ended:F0} ms, worst wait {told.Worst:F0} ms, list laid out {way.Layouts} times");
        }
        Check(((TextBox)query).Text=="cobaltword"&&Math.Abs(column.ActualWidth/((FrameworkElement)side.Parent).ActualWidth-.45)<.01&&side.Opacity==1,"smooth: after going through the filters the document is in its place");
        Call(window,"ChooseFilter",SearchModes.All);
    }
}
