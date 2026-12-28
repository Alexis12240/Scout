using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Scout.Core;
namespace Scout;

/// <summary>A photo among the results: the picture that Windows keeps of it, with its name below. Until it arrives, or when
/// there is none, its icon stays in its place.</summary>
internal sealed class PhotoTile : StackPanel
{
    internal const double PictureHeight=112,Corner=9;
    readonly Border picture=new(){Height=PictureHeight,CornerRadius=new CornerRadius(Corner)};
    readonly System.Windows.Shapes.Path fallback=new(){Width=26,Height=26,Stretch=Stretch.Uniform,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock name=new(){FontSize=12.5,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(3,5,3,1)};
    CancellationTokenSource? loading;
    string shown="";

    public PhotoTile()
    {
        Margin=new Thickness(5);
        fallback.SetResourceReference(System.Windows.Shapes.Path.DataProperty,"ImageMaterialIcon");
        fallback.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"Muted");
        name.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
        picture.Child=fallback;Children.Add(picture);Children.Add(name);Rest();
        DataContextChanged+=(_,_)=>Load();
        Loaded+=(_,_)=>Load();
        Unloaded+=(_,_)=>Stop();
    }
    /// <summary>In the shelf the name is only in the tooltip.</summary>
    internal static PhotoTile Small(ResultItem item)
    {
        var tile=new PhotoTile{DataContext=item,Margin=new Thickness(0)};
        tile.picture.Height=76;tile.name.Visibility=Visibility.Collapsed;return tile;
    }
    /// <summary>The picture without its name.</summary>
    internal Border Frame=>picture;
    internal ImageSource? Picture=>(picture.Background as ImageBrush)?.ImageSource;
    internal bool ShowsPicture=>picture.Background is ImageBrush;
    void Rest(){picture.SetResourceReference(Border.BackgroundProperty,"IconSurfaceBrush");fallback.Visibility=Visibility.Visible;}
    void Stop(){loading?.Cancel();loading=null;}
    async void Load()
    {
        if(DataContext is not ResultItem item){Stop();shown="";Rest();return;}
        name.Text=item.Title;ToolTip=item.HoverPath;AutomationProperties.SetName(this,item.Title);
        string key=item.Hit.Path+"|"+item.Hit.StampUtcTicks;
        if(!IsLoaded||shown==key&&(ShowsPicture||loading is not null))return;
        Stop();shown=key;Rest();
        var current=loading=new CancellationTokenSource();
        try
        {
            if(await PhotoPictures.GetAsync(item.Hit.Path,key,current.Token) is {} source&&ReferenceEquals(loading,current))
            {
                picture.Background=new ImageBrush(source){Stretch=Stretch.UniformToFill};
                fallback.Visibility=Visibility.Collapsed;
            }
        }
        catch(OperationCanceledException){}
        finally{if(ReferenceEquals(loading,current))loading=null;current.Dispose();}
    }
}

/// <summary>The small pictures of the photos in sight: two at a time, the latest ones kept while the results are open.</summary>
internal static class PhotoPictures
{
    const int Kept=120,PixelSize=256;
    static readonly SemaphoreSlim turns=new(2,2);
    static readonly Dictionary<string,ImageSource> pictures=new(StringComparer.OrdinalIgnoreCase);
    static readonly Queue<string> order=new();

    /// <summary>Call it on the window's thread. Null when Windows has no picture of that file.</summary>
    internal static async Task<ImageSource?> GetAsync(string path,string key,CancellationToken token)
    {
        if(pictures.TryGetValue(key,out var known))return known;
        await turns.WaitAsync(token);
        ImageSource? source;
        try{source=await ReadAsync(path,token);}
        finally{turns.Release();}
        if(source is not null&&pictures.TryAdd(key,source))
        {
            order.Enqueue(key);
            while(order.Count>Kept)pictures.Remove(order.Dequeue());
        }
        return source;
    }
    internal static void Forget(){pictures.Clear();order.Clear();}
    static Task<ImageSource?> ReadAsync(string path,CancellationToken token)
    {
        var done=new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker=new Thread(()=>
        {
            try{done.TrySetResult(ShellThumbnailLoader.LoadOnStaThread(path,PixelSize,token));}
            catch(Exception error){FailureLog.RecordTolerated(error,"photo-picture");done.TrySetResult(null);}
        }){IsBackground=true,Name="Scout photo picture"};
        worker.SetApartmentState(ApartmentState.STA);worker.Start();
        return done.Task;
    }
}
