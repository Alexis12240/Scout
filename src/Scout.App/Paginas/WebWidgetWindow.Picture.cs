using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Scout.Glass;
namespace Scout;

/// <summary>A page takes as long as it wants to arrange itself for another size, and it did so in sight, at the beginning of the movement
/// or at the end. Now its picture goes with the glass, the browser arranges itself out of sight, and it comes back once it is done.</summary>
internal sealed partial class WebWidgetWindow
{
    const double AheadLasts=1.5;

    readonly PagePicture picture=new();
    /// <summary>The picture is what is seen and the browser is aside.</summary>
    bool covered;
    /// <summary>The browser has its new size, and there is nothing else to wait for.</summary>
    bool arranged;
    int carry;
    PagePhoto? ahead;
    DateTime aheadAt;

    void PreparePicture()
    {
        ((Border)frame.Slot).Child=picture;
        picture.Arrived+=TakeBack;
        // The pointer gets to the button before the press: by then the picture is there and the movement does not wait for it.
        frame.Expand.MouseEnter+=(_,_)=>LookAhead().Observe("web-widget-picture");
        frame.Expand.PreviewMouseLeftButtonDown+=(_,_)=>LookAhead().Observe("web-widget-picture");
        frame.Expand.MouseLeave+=(_,_)=>ahead=null;
    }

    async Task LookAhead()
    {
        if(!ScoutMotion.Enabled||covered||!AtRest||!PageBelongs)return;
        var size=page!.Arranged;
        var photo=await page.Photograph();
        if(photo is null||gone||covered||page.Arranged!=size)return;
        ahead=photo;aheadAt=DateTime.UtcNow;
    }

    /// <summary>After <see cref="TurnTo"/>: the page goes to its new size without being seen to.</summary>
    async Task CarryPage()
    {
        int mine=++carry;
        arranged=false;
        if(!covered)
        {
            var before=ahead is not null&&(DateTime.UtcNow-aheadAt).TotalSeconds<AheadLasts?ahead:await page!.Photograph();
            ahead=null;
            // It takes its size in sight when there is no picture, and when the glass got there first.
            if(mine!=carry||gone||!turning||!PageBelongs||before is null)return;
            picture.Begin(before);
            var drawn=new TaskCompletionSource();
            OnceDrawn(drawn.SetResult);
            await drawn.Task;
            if(mine!=carry||gone)return;
            if(!turning||!PageBelongs){picture.Clear();return;}
            covered=true;
        }
        var whole=PageIn(OnScreen(GlassAtRest));
        await page!.ArrangeAside((int)Math.Round(whole.Width),(int)Math.Round(whole.Height));
        var after=mine==carry&&!gone?await page.Photograph():null;
        if(mine!=carry||gone)return;
        arranged=true;
        if(after is null)TakeBack();else picture.Come(after);
    }

    /// <summary>The browser comes back over its picture, which is the same, once nothing moves.</summary>
    void TakeBack()
    {
        if(!covered||!arranged||!AtRest||picture.Coming&&!picture.Settled)return;
        covered=false;
        PlacePage();
        if(IsActive)page?.Focus();
        OnceDrawn(()=>{if(!covered)picture.Clear();});
    }

    /// <summary>At once: something else takes the place of the page.</summary>
    void DropPicture()
    {
        carry++;covered=false;ahead=null;
        picture.Clear();
    }
}
