using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout.Core;
using Scout.Glass;
namespace Scout;

/// <summary>What Scout shows before the page of a music service: a search, what is playing and three shortcuts. The page is not
/// even loaded until one of them is used. What is playing is the same the music island shows, with the same buttons.</summary>
public partial class MusicWelcome : UserControl
{
    static bool English=>UiText.Language.StartsWith("en",StringComparison.OrdinalIgnoreCase);
    static readonly Brush FieldEdge=Frozen(Color.FromArgb(0x70,255,255,255));
    static SolidColorBrush Frozen(Color color){var brush=new SolidColorBrush(color);brush.Freeze();return brush;}

    readonly DispatcherTimer clock=new(DispatcherPriority.Background);
    WebWidgetDescriptor? page;
    NowPlayingSnapshot track=NowPlayingSnapshot.Empty;
    TrackLine line;
    byte[]? art;

    /// <summary>Where to take the page.</summary>
    internal event Action<string>? Chosen;
    /// <summary>The user asks for the song before, to play or pause, or for the next one.</summary>
    internal enum Order{Previous,Play,Next}
    internal event Action<Order,Button>? Ordered;
    /// <summary>Reads a cover at a width; away from the window.</summary>
    internal Func<byte[],int,BitmapSource?>? ReadCover { get; init; }
    /// <summary>The song of the page behind was touched: the page is wanted as it is.</summary>
    internal event Action? SongOpened;
    /// <summary>It takes more or less room than before.</summary>
    internal event Action? Resized;

    public MusicWelcome()
    {
        InitializeComponent();
        foreach(var (button,name) in new[]{(Previous,UiStrings.NowPlayingPrevious),(Play,UiStrings.NowPlayingPlayPause),(Next,UiStrings.NowPlayingNext)})
        {
            UiText.Bind(button,ToolTipProperty,name);UiText.Bind(button,AutomationProperties.NameProperty,name);
        }
        Search.TextChanged+=(_,_)=>Hint.Visibility=Search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        Search.IsKeyboardFocusWithinChanged+=(_,_)=>Field.BorderBrush=Search.IsKeyboardFocusWithin?FieldEdge:Brushes.Transparent;
        Search.KeyDown+=(_,e)=>
        {
            if(e.Key!=Key.Enter||page is null||string.IsNullOrWhiteSpace(Search.Text)||MusicOrder.Address(page.Id,Search.Text.Trim()) is not {} address)return;
            e.Handled=true;Search.Clear();
            Chosen?.Invoke(address);
        };
        Field.MouseLeftButtonDown+=(_,e)=>{Search.Focus();e.Handled=true;};
        Previous.Click+=(_,_)=>Ordered?.Invoke(Order.Previous,Previous);
        Play.Click+=(_,_)=>Ordered?.Invoke(Order.Play,Play);
        Next.Click+=(_,_)=>Ordered?.Invoke(Order.Next,Next);
        SongRow.MouseLeftButtonUp+=(_,e)=>{if(Cuts.Visibility!=Visibility.Visible)return;e.Handled=true;SongOpened?.Invoke();};
        Rail.SizeChanged+=(_,_)=>ShowLine();
        clock.Tick+=(_,_)=>ShowLine();
        IsVisibleChanged+=(_,_)=>ShowLine();
    }

    internal void ShowPage(WebWidgetDescriptor shown)
    {
        page=shown;
        Hint.Text=(English?"Search in ":"Buscar en ")+shown.Title;
        AutomationProperties.SetName(Search,Hint.Text);
        Cuts.Text=English?"Looking for something else stops this song":"Buscar otra cosa detiene esta canción";
        Places.Children.Clear();
        foreach(var place in MusicPlaces.Of(shown))
        {
            string name=MusicPlaces.Name(place.Kind,English);
            var button=new Button{Style=(Style)Resources["PlaceButton"],Content=Resources[place.Kind+"Place"],Tag=place.Address};
            AutomationProperties.SetName(button,name);
            button.Click+=(_,_)=>Chosen?.Invoke(place.Address);
            var under=new TextBlock{Text=name,FontSize=12.5,TextAlignment=TextAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
            Places.Children.Add(new StackPanel{Children={button,under}});
        }
    }

    /// <summary>The page behind is the one that plays: taking it to another place cuts the song, and that is said first.</summary>
    internal bool PagePlays{set{if(value==(Cuts.Visibility==Visibility.Visible))return;Cuts.Visibility=value?Visibility.Visible:Visibility.Collapsed;SongRow.Cursor=value?Cursors.Hand:null;Resized?.Invoke();}}

    internal void FocusSearch(){Search.Focus();Keyboard.Focus(Search);}

    internal void ShowTrack(NowPlayingSnapshot next)
    {
        line=TrackLine.Follow(line,track,next,Environment.TickCount64,DateTimeOffset.UtcNow);
        track=next;
        bool was=Now.Visibility==Visibility.Visible;
        // With nothing to say it is not there, and the window is shorter.
        Now.Visibility=next.HasTrackMetadata?Visibility.Visible:Visibility.Collapsed;
        // Windows sees the pages of Scout as Edge; that name would only confuse.
        bool named=next.SourceDisplayName.Length>0&&!next.SourceAppId.Contains("edge",StringComparison.OrdinalIgnoreCase)&&!next.SourceAppId.Contains("webview",StringComparison.OrdinalIgnoreCase);
        string label=next.IsPlaying?English?"Now playing":"Suena ahora":English?"Paused":"En pausa";
        NowLabel.Text=named?label+" · "+next.SourceDisplayName:label;
        Song.Text=string.IsNullOrWhiteSpace(next.Title)?next.Artist:next.Title;
        Artist.Text=string.IsNullOrWhiteSpace(next.Title)?"":next.Artist;
        Artist.Visibility=Artist.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        Play.Content=Resources[next.IsPlaying?"PauseGlyph":"PlayGlyph"];
        Previous.IsEnabled=next.CanPrevious;Next.IsEnabled=next.CanNext;Play.IsEnabled=next.CanPlayPause||next.IsPlaying;
        ShowCover(next.ThumbnailBytes);
        ShowLine();
        if(was!=(Now.Visibility==Visibility.Visible))Resized?.Invoke();
    }

    void ShowCover(byte[]? bytes)
    {
        if(ReferenceEquals(art,bytes)||art is not null&&bytes is not null&&art.AsSpan().SequenceEqual(bytes))return;
        art=bytes;
        if(bytes is not {Length:>0}||ReadCover is not {} read){Put(null);return;}
        // A cover that cannot be read comes back as none.
        _=Task.Run(()=>
        {
            var decoded=read(bytes,128);
            if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(DispatcherPriority.Background,()=>{if(ReferenceEquals(art,bytes))Put(decoded);});
        });

        void Put(BitmapSource? cover)
        {
            if(cover is null)Cover.SetResourceReference(Border.BackgroundProperty,"IconSurfaceBrush");
            else{var brush=new ImageBrush(cover){Stretch=Stretch.UniformToFill};brush.Freeze();Cover.Background=brush;}
            NoCover.Visibility=cover is null?Visibility.Visible:Visibility.Collapsed;
        }
    }

    void ShowLine()
    {
        clock.Stop();
        Rail.Visibility=line.Visible?Visibility.Visible:Visibility.Collapsed;
        Elapsed.Width=Rail.ActualWidth*line.At(Environment.TickCount64);
        // Out of sight or in pause there is nothing to draw.
        if(IsVisible&&line.Step(Rail.ActualWidth*VisualTreeHelper.GetDpi(this).DpiScaleX) is {} step){clock.Interval=step;clock.Start();}
    }
}
