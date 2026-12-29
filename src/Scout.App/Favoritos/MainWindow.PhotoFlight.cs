using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scout.Core;
using Scout.Glass;
namespace Scout;

// The small photo becomes the big one, and goes back to its place when it is closed.
public partial class MainWindow
{
    PhotoFlight? photoFlight;

    /// <summary>A small photo that is about to grow: where it is, and what it shows.</summary>
    internal readonly record struct SmallPhoto(PhotoTile Tile,ImageSource Picture);

    /// <summary>The small photo of a file among the results, when it is in sight and its picture has arrived.</summary>
    SmallPhoto? SmallPhotoOf(string? path)
    {
        if(path is null||!Motion.Enabled||!LauncherPanel.IsVisible||!MediaFormats.IsImage(path))return null;
        foreach(var tile in Tiles(LauncherPanel))
            if(tile is {IsVisible:true,Picture:{} picture,DataContext:ResultItem item}&&item.Hit.Path.Equals(path,StringComparison.OrdinalIgnoreCase)&&InSight(tile))return new(tile,picture);
        return null;
    }

    static IEnumerable<PhotoTile> Tiles(DependencyObject root)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is PhotoTile tile)yield return tile;
            else foreach(var inside in Tiles(child))yield return inside;
        }
    }

    /// <summary>At least half of it: from out of the list, a photo would fly out of nowhere.</summary>
    bool InSight(PhotoTile tile)
    {
        var place=On(tile.Frame,LauncherPanel);
        var seen=Rect.Intersect(place,tile.IsDescendantOf(Results)?On(Results,LauncherPanel):new Rect(LauncherPanel.RenderSize));
        return !seen.IsEmpty&&seen.Height>=place.Height/2;
    }

    static Rect On(FrameworkElement one,UIElement place)=>one.IsVisible&&PresentationSource.FromVisual(one) is not null?new(one.TranslatePoint(new Point(),place),one.TranslatePoint(new Point(one.ActualWidth,one.ActualHeight),place)):Rect.Empty;

    PhotoFlight Flight=>photoFlight??=new((Panel)ResultsSurface.Child);

    /// <summary>From its place among the results to the one it takes in the preview. What the preview has read by then takes over without a jump.</summary>
    void GrowPhoto(SmallPhoto small,Rect from,PreviewView view)
    {
        var flight=Flight;
        view.PictureSurface.Opacity=0;
        flight.Go(small.Picture,from,PhotoTile.Corner,Spring.Page,()=>
        {
            if(!view.IsVisible||view.WithoutPicture)return null;
            if(view.WholePicture is {} whole)flight.Show(whole);
            var place=PicturePlace(view,small.Picture);
            return place.IsEmpty?(flight.At,PhotoTile.Corner):(place,0);
        },()=>view.WholePicture is not null,()=>view.PictureSurface.ClearValue(OpacityProperty));
    }

    /// <summary>Where the picture is, or where one of that shape will be once it is read.</summary>
    Rect PicturePlace(PreviewView view,ImageSource shape)
    {
        if(view.WholePicture is not null)return Rect.Intersect(On(view.PictureSurface,Flight.Sky),On(view.PictureScroller,Flight.Sky));
        var room=On((FrameworkElement)view.PictureScroller.Parent,Flight.Sky);
        if(room.IsEmpty||room.Width<1||room.Height<1||shape.Width<=0||shape.Height<=0)return Rect.Empty;
        double fit=Math.Min(room.Width/shape.Width,room.Height/shape.Height),width=shape.Width*fit,height=shape.Height*fit;
        return new(room.X+(room.Width-width)/2,room.Y+(room.Height-height)/2,width,height);
    }

    /// <summary>Call it while the preview still is in sight. What it returns sends the photo back once the results are there again.</summary>
    Action? PhotoLeaves()
    {
        if(!Motion.Enabled||!IsVisible||preview is not {IsVisible:true,Beside:false,WholePicture:{} whole} view)return null;
        string? path=previewPath;
        var from=photoFlight is {Flying:true} flying?flying.At:PicturePlace(view,whole);
        if(from.IsEmpty)return null;
        return ()=>
        {
            // The list has just come back and does not know yet where its photos are.
            ResultsSurface.UpdateLayout();
            if(webVisible||SmallPhotoOf(path) is not {} small){photoFlight?.Land();return;}
            small.Tile.Frame.Opacity=0;
            Flight.Go(whole,from,0,Spring.Page.Exit,()=>On(small.Tile.Frame,Flight.Sky) is {IsEmpty:false} place?(place,PhotoTile.Corner):null,()=>true,()=>small.Tile.Frame.ClearValue(OpacityProperty));
        };
    }
}
