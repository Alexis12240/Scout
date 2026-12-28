using UglyToad.PdfPig;
using UglyToad.PdfPig.Outline;
namespace Scout.Core;
public record PdfBookmark(string Title,int Page,int Depth){public string Caption=>new string(' ',Math.Min(Depth,12)*2)+Title;}
/// <param name="Page">From zero.</param>
/// <param name="Pages">How many the document has; 0 in positions saved before 0.14.</param>
/// <param name="ReadAt">When it was closed, in UTC.</param>
public record PdfViewPosition(long Stamp,int Page,double Fraction,double Zoom,bool Sidebar,int Pages=0,DateTime? ReadAt=null);
public static class PdfNavigation
{
    public const double Gap=14;
    public static int PageAt(IReadOnlyList<double> offsets,double position)
    {
        if(offsets.Count==0)return 0;int lo=0,hi=offsets.Count-1;
        while(lo<hi){int mid=(lo+hi+1)/2;if(offsets[mid]<=position)lo=mid;else hi=mid-1;}return lo;
    }
    public static double[] Offsets(IEnumerable<double> heights)
    {double total=0;return heights.Select(h=>{double offset=total;total+=Math.Max(1,h)+Gap;return offset;}).ToArray();}
    public static IReadOnlyList<PdfBookmark> Bookmarks(string path,CancellationToken token)
    {
        using var document=PdfDocument.Open(SharedFile.ReadAllBytes(path));var result=new List<PdfBookmark>();
        if(!document.TryGetBookmarks(out var bookmarks))return result;
        void Read(IEnumerable<BookmarkNode> nodes,int depth)
        {
            if(depth>30)return;
            foreach(var node in nodes){token.ThrowIfCancellationRequested();if(result.Count>=5000)return;if(node is DocumentBookmarkNode entry&&entry.PageNumber>0&&entry.PageNumber<=document.NumberOfPages)result.Add(new(entry.Title,entry.PageNumber,depth));Read(node.Children,depth+1);}
        }
        Read(bookmarks.Roots,0);return result;
    }
}
