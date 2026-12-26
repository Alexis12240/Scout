using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Scout.Core;
using Scout.Glass;
namespace Scout;

/// <summary>The widgets beside the bar: what is playing, volume, brightness and web shortcuts. It only shows what has
/// something to say. It has a window of its own, yet its glass reads the same live desktop as the launcher.</summary>
public partial class WidgetsPanel : Popup
{
    internal const double Gap=LiquidIslandMotion.Gap,PanelWidth=400;
    const double RestRadius=30,SeedRadius=16,SeedSize=44,SeedTop=15;
    // The panel overshoots about 3 % and is still after some 400 ms. It leaves faster, without a bounce.
    const double Stiffness=320,Damping=26.7,CloseSeconds=0.16,ContentFrom=0.6;

    readonly MainWindow owner;
    readonly SystemMediaWidgetService? media;
    readonly HardwareSliderService? hardware;
    readonly LiquidLegibility legibility;
    readonly DispatcherTimer clock=new(){Interval=TimeSpan.FromSeconds(1)};
    LiquidBackdropCapture? backdrop;
    IslandFrameClock frames;
    double growth,speed,closing=-1,closingFrom;
    bool ticking,painting,toTheLeft;
    NowPlayingSnapshot track=NowPlayingSnapshot.Empty;
    long trackReceived;
    byte[]? artBytes;
    int? pendingVolume,pendingBrightness;
    bool writing,scrubbing;
    TimeSpan scrubTarget;

    internal event Action? Finished;
    internal bool HasPlayer=>Player.Visibility==Visibility.Visible;
    internal bool HasContent=>HasPlayer||LevelsCard.Visibility==Visibility.Visible||WebCard.Visibility==Visibility.Visible;
    internal bool Leaving=>closing>=0;

    internal WidgetsPanel(MainWindow owner,SystemMediaWidgetService? media,HardwareSliderService? hardware,IReadOnlyList<WebWidgetDescriptor> web,Action<WebWidgetDescriptor> openWeb)
    {
        this.owner=owner;this.media=media;this.hardware=hardware;
        InitializeComponent();
        // The bar is black at the top with either theme, and so is this.
        Resources.MergedDictionaries.Add(ThemePalette.Glass);
        PlacementTarget=owner;CustomPopupPlacementCallback=Place;
        legibility=new(Tint,Shadow,relief:0.0);
        LensMask.SizeChanged+=(_,_)=>ClipLens();
        Contents.SizeChanged+=(_,_)=>{if(!ticking)Pose(growth);};
        clock.Tick+=(_,_)=>ShowPosition();
        Track.SizeChanged+=(_,_)=>ShowPosition();
        Timeline.Background=Brushes.Transparent;
        Timeline.Cursor=Cursors.Hand;
        Timeline.MouseLeftButtonDown+=Timeline_MouseDown;
        Timeline.MouseMove+=Timeline_MouseMove;
        Timeline.MouseLeftButtonUp+=Timeline_MouseUp;
        Timeline.LostMouseCapture+=(_,_)=>scrubbing=false;
        if(!SystemParameters.HighContrast){LiquidThumb.SetIsEnabled(Volume,true);LiquidThumb.SetIsEnabled(Brightness,true);}
        BuildWeb(web,openWeb);
        ShowLanguage();
        ShowTrack(media?.CurrentSnapshot??NowPlayingSnapshot.Empty);
        ShowLevels(hardware?.CurrentLevels??HardwareLevelsSnapshot.Unavailable);
        Opened+=(_,_)=>FollowCapture();
    }

    static bool English=>UiText.Language.StartsWith("en",StringComparison.OrdinalIgnoreCase);

    void ShowLanguage()
    {
        VolumeLabel.Text=English?"Volume":"Volumen";BrightnessLabel.Text=English?"Brightness":"Brillo";
        WebLabel.Text=UiText.Get(UiStrings.SettingsWebWidgets);
        void Name(FrameworkElement element,string text){element.ToolTip=text;AutomationProperties.SetName(element,text);}
        Name(CloseButton,English?"Close widgets":"Cerrar widgets");
        Name(PreviousButton,English?"Previous track":"Pista anterior");
        Name(NextButton,English?"Next track":"Pista siguiente");
        AutomationProperties.SetName(Volume,VolumeLabel.Text);AutomationProperties.SetName(Brightness,BrightnessLabel.Text);
    }

    // --- Opening and closing

    internal void Open(LiquidBackdropCapture? live,Brush tint,bool frosted,double edge)
    {
        ShowGlass(live,tint,frosted,edge);
        if(media is not null)media.SnapshotChanged+=OnTrack;
        if(hardware is not null)hardware.LevelsChanged+=OnLevels;
        Contents.Measure(new Size(PanelWidth,double.PositiveInfinity));
        growth=ScoutMotion.Enabled?0:1;speed=0;closing=-1;
        Pose(growth);
        IsOpen=true;
        clock.IsEnabled=track.IsPlaying;
        if(growth<1)StartTicking();
    }

    /// <summary>The same material as the bar over its whole height; the tint goes up where the desktop is too bright for the text.</summary>
    internal void ShowGlass(LiquidBackdropCapture? live,Brush tint,bool frosted,double edge)
    {
        Tint.Background=tint;
        Tint.BorderBrush=LiquidBrushes.CreateGlassBorder();
        Tint.BorderThickness=new Thickness(LiquidBrushes.IsHighContrast?1:0);
        Rim.Show(edge);
        var muted=ThemePalette.OnGlass("Muted") is SolidColorBrush brush?(Color)brush.GetAnimationBaseValue(SolidColorBrush.ColorProperty):Colors.Gray;
        legibility.SetBaseline(frosted||LiquidBrushes.IsHighContrast?null:tint,true,muted);
        if(!ReferenceEquals(backdrop,live))
        {
            backdrop?.DetachSurface(Lens);
            backdrop=live;
            backdrop?.AttachSurface(Lens);
        }
        Lens.Visibility=live is null?Visibility.Collapsed:Visibility.Visible;
    }

    internal void Leave(bool atOnce=false)
    {
        if(!IsOpen)return;
        if(atOnce||!ScoutMotion.Enabled){Finish();return;}
        if(closing>=0)return;
        closing=0;closingFrom=Math.Clamp(growth,0,1);
        StartTicking();
    }

    void Finish()
    {
        StopTicking();clock.Stop();closing=-1;
        if(media is not null)media.SnapshotChanged-=OnTrack;
        if(hardware is not null)hardware.LevelsChanged-=OnLevels;
        backdrop?.DetachSurface(Lens);backdrop=null;
        IsOpen=false;
        Finished?.Invoke();
    }

    void StartTicking()
    {
        if(ticking)return;
        ticking=true;frames.Reset();
        CompositionTarget.Rendering+=OnFrame;
    }
    void StopTicking()
    {
        if(!ticking)return;
        ticking=false;
        CompositionTarget.Rendering-=OnFrame;
    }

    void OnFrame(object? sender,EventArgs e)
    {
        double dt=frames.Advance(e);
        if(dt<=0)return;
        if(closing>=0)
        {
            closing+=dt/CloseSeconds;
            if(closing>=1){Finish();return;}
            growth=closingFrom*(1-closing*closing);
        }
        else
        {
            // Small steps keep the spring exact when a frame is late.
            for(double left=dt;left>0;left-=0.004)
            {
                double step=Math.Min(left,0.004);
                speed+=(Stiffness*(1-growth)-Damping*speed)*step;
                growth+=speed*step;
            }
            if(Math.Abs(1-growth)<0.0008&&Math.Abs(speed)<0.02){growth=1;StopTicking();}
        }
        Pose(growth);
        backdrop?.UpdateCrops();
    }

    /// <summary>From a drop beside the bar to the whole panel.</summary>
    void Pose(double t)
    {
        double height=Math.Max(SeedSize,Contents.DesiredSize.Height),round=Math.Clamp(t,0,1);
        Glass.Width=SeedSize+(PanelWidth-SeedSize)*t;
        Glass.Height=SeedSize+(height-SeedSize)*t;
        Glass.HorizontalAlignment=toTheLeft?HorizontalAlignment.Right:HorizontalAlignment.Left;
        Glass.Margin=new Thickness(0,SeedTop*(1-round),0,0);
        double radius=SeedRadius+(RestRadius-SeedRadius)*round;
        if(Tint.CornerRadius.TopLeft!=radius)
        {
            Lens.CornerRadius=Tint.CornerRadius=new CornerRadius(radius);
            Shadow.Radius=Rim.Radius=radius;
            Shadow.InvalidateVisual();Rim.InvalidateVisual();
            ClipLens();
        }
        Contents.Opacity=Math.Clamp((t-ContentFrom)/(1-ContentFrom),0,1);
        Contents.IsHitTestVisible=Contents.Opacity>0.5&&closing<0;
    }

    void ClipLens()
    {
        var clip=new RectangleGeometry(new Rect(LensMask.RenderSize),Tint.CornerRadius.TopLeft,Tint.CornerRadius.TopLeft);
        clip.Freeze();
        LensMask.Clip=clip;
    }

    /// <summary>Keeps the panel beside the bar while the launcher moves.</summary>
    internal void Follow()
    {
        if(!IsOpen)return;
        // Any change of offset makes an open popup ask for its place.
        HorizontalOffset=HorizontalOffset==0?0.01:0;
        backdrop?.UpdateCrops();
    }

    internal IntPtr Handle=>PresentationSource.FromVisual(Body) is HwndSource window?window.Handle:IntPtr.Zero;
    internal void FollowCapture(){if(Handle!=IntPtr.Zero)owner.FollowCapture(Handle);}

    CustomPopupPlacement[] Place(Size popup,Size target,Point offset)
    {
        if(owner.ActualWidth<=0)return [];
        // The sizes come in screen pixels. The point is the corner of the popup's window, which has a transparent margin
        // around the glass; its size comes without that margin.
        double scale=target.Width/owner.ActualWidth,margin=Body.Margin.Left;
        var bar=owner.BarBounds;
        var origin=owner.PointToScreen(new Point());
        var area=System.Windows.Forms.Screen.FromPoint(new((int)(origin.X+target.Width/2),(int)(origin.Y+bar.Top*scale))).WorkingArea;
        double top=(bar.Top-margin)*scale,right=(bar.Right+Gap-margin)*scale,left=(bar.Left-Gap-margin)*scale-popup.Width;
        double inside=margin*scale;
        double x;
        bool before=toTheLeft;
        toTheLeft=false;
        if(origin.X+right+inside+popup.Width<=area.Right)x=right;
        else if(origin.X+left+inside>=area.Left){x=left;toTheLeft=true;}
        else
        {
            // No room at either side: under the bar, against its right end.
            x=(bar.Right-margin)*scale-popup.Width;top=(bar.Bottom+Gap-margin)*scale;toTheLeft=true;
        }
        if(before!=toTheLeft)Glass.HorizontalAlignment=toTheLeft?HorizontalAlignment.Right:HorizontalAlignment.Left;
        double bottom=origin.Y+top+inside+popup.Height;
        if(bottom>area.Bottom)top-=bottom-area.Bottom;
        return [new(new Point(x,top),PopupPrimaryAxis.None)];
    }

    // --- What is playing

    void OnTrack(NowPlayingSnapshot snapshot)
    {
        if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{if(IsOpen)ShowTrack(snapshot);}));
    }

    void ShowTrack(NowPlayingSnapshot snapshot)
    {
        track=snapshot;trackReceived=Environment.TickCount64;
        bool any=snapshot.IsAvailable&&(snapshot.IsPlaying||snapshot.HasTrackMetadata);
        Player.Visibility=SourceButton.Visibility=any?Visibility.Visible:Visibility.Collapsed;
        clock.IsEnabled=IsOpen&&snapshot.IsPlaying;
        if(!any)return;
        TitleText.Text=string.IsNullOrWhiteSpace(snapshot.Title)?snapshot.SourceDisplayName:snapshot.Title;
        ArtistText.Text=snapshot.Artist;ArtistText.Visibility=string.IsNullOrWhiteSpace(snapshot.Artist)?Visibility.Collapsed:Visibility.Visible;
        SourceText.Text=snapshot.SourceDisplayName;
        string open=(English?"Open ":"Abrir ")+snapshot.SourceDisplayName;
        SourceButton.ToolTip=open;AutomationProperties.SetName(SourceButton,open);
        string play=snapshot.IsPlaying?(English?"Pause":"Pausar"):(English?"Play":"Reproducir");
        PlayButton.ToolTip=play;AutomationProperties.SetName(PlayButton,play);
        Icon(PlayButton,snapshot.IsPlaying?"PauseIcon":"PlayIcon");Icon(PreviousButton,"SkipBackIcon");Icon(NextButton,"SkipForwardIcon");
        PlayButton.IsEnabled=snapshot.CanPlayPause||snapshot.IsPlaying;
        PreviousButton.IsEnabled=snapshot.CanPrevious;NextButton.IsEnabled=snapshot.CanNext;
        ShowPosition();
        ShowArt(snapshot.ThumbnailBytes);
    }

    static void Icon(Button button,string key)
    {
        string chosen=UiIcons.PreferredKey(key);
        button.SetResourceReference(ContentControl.ContentProperty,chosen);
        if(UiIcons.IsMaterialSymbol(chosen))button.SetResourceReference(ContentControl.ContentTemplateProperty,"MaterialSymbolIconTemplate");
        else button.ClearValue(ContentControl.ContentTemplateProperty);
    }

    void ShowPosition()
    {
        Timeline.Visibility=track.Duration>TimeSpan.Zero?Visibility.Visible:Visibility.Collapsed;
        if(track.Duration<=TimeSpan.Zero)return;
        if(scrubbing)return;
        // Windows only reports the position now and then.
        var now=track.Position+(track.IsPlaying?TimeSpan.FromMilliseconds(Environment.TickCount64-trackReceived):TimeSpan.Zero);
        if(now>track.Duration)now=track.Duration;
        PositionText.Text=WidgetMath.FormatMediaTime(now);DurationText.Text=WidgetMath.FormatMediaTime(track.Duration);
        Elapsed.Width=Math.Max(0,Track.ActualWidth*(now/track.Duration));
    }

    void UpdateScrubFromPoint(Point point)
    {
        if(track.Duration<=TimeSpan.Zero||Track.ActualWidth<=0)return;
        double ratio=Math.Clamp(point.X/Track.ActualWidth,0,1);
        scrubTarget=TimeSpan.FromTicks((long)(track.Duration.Ticks*ratio));
        PositionText.Text=WidgetMath.FormatMediaTime(scrubTarget);
        Elapsed.Width=Math.Max(0,Track.ActualWidth*ratio);
    }

    void Timeline_MouseDown(object sender,MouseButtonEventArgs e)
    {
        if(track.Duration<=TimeSpan.Zero||Track.ActualWidth<=0)return;
        scrubbing=true;
        Timeline.CaptureMouse();
        UpdateScrubFromPoint(e.GetPosition(Track));
        e.Handled=true;
    }

    void Timeline_MouseMove(object sender,MouseEventArgs e)
    {
        if(!scrubbing)return;
        UpdateScrubFromPoint(e.GetPosition(Track));
    }

    void Timeline_MouseUp(object sender,MouseButtonEventArgs e)
    {
        if(!scrubbing)return;
        UpdateScrubFromPoint(e.GetPosition(Track));
        scrubbing=false;
        Timeline.ReleaseMouseCapture();
        var target=scrubTarget;
        track=track with {Position=target};
        trackReceived=Environment.TickCount64;
        ShowPosition();
        SeekMediaAsync(target).Observe("widgets-seek");
        e.Handled=true;
    }

    async Task SeekMediaAsync(TimeSpan target)
    {
        bool ok=media is not null && await Task.Run(()=>media.TrySeekAsync(target));
        if(!ok)await owner.TrySeekPlayingWebTabAsync(target);
    }

    void ShowArt(byte[]? bytes)
    {
        if(ReferenceEquals(artBytes,bytes)||artBytes is not null&&bytes is not null&&artBytes.AsSpan().SequenceEqual(bytes))return;
        artBytes=bytes;
        if(bytes is not {Length:>0}){ShowArt((BitmapSource?)null);return;}
        Task.Run(()=>
        {
            var picture=NowPlayingBar.DecodeArt(bytes,168);
            if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{if(ReferenceEquals(artBytes,bytes))ShowArt(picture);}));
        }).Observe("widgets-art");
    }
    void ShowArt(BitmapSource? picture)
    {
        ArtFallback.Visibility=picture is null?Visibility.Visible:Visibility.Collapsed;
        if(picture is null){Art.Background=new SolidColorBrush(Color.FromArgb(36,255,255,255));return;}
        var brush=new ImageBrush(picture){Stretch=Stretch.UniformToFill};brush.Freeze();
        Art.Background=brush;
    }

    void Close_Click(object sender,RoutedEventArgs e)=>Leave();
    void Source_Click(object sender,RoutedEventArgs e)=>owner.OpenPlayingSource();
    void Play_Click(object sender,RoutedEventArgs e)=>TogglePlayPauseAsync().Observe("widgets-play");
    async Task TogglePlayPauseAsync()
    {
        bool ok=media is not null && await Task.Run(()=>media.TryTogglePlayPauseAsync());
        if(!ok)await owner.TryTogglePlayPauseWebTabAsync();
    }
    void Previous_Click(object sender,RoutedEventArgs e)=>Task.Run(()=>media?.TryPreviousAsync()??Task.FromResult(false)).Observe("widgets-previous");
    void Next_Click(object sender,RoutedEventArgs e)=>Task.Run(()=>media?.TryNextAsync()??Task.FromResult(false)).Observe("widgets-next");

    // --- Volume and brightness

    void OnLevels(HardwareLevelsSnapshot levels)
    {
        if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>
        {
            if(IsOpen&&!writing&&!Volume.IsMouseCaptureWithin&&!Brightness.IsMouseCaptureWithin)ShowLevels(hardware?.CurrentLevels??levels);
        }));
    }

    void ShowLevels(HardwareLevelsSnapshot levels)
    {
        painting=true;
        try
        {
            VolumeRow.Visibility=levels.VolumeAvailable?Visibility.Visible:Visibility.Collapsed;
            BrightnessRow.Visibility=levels.BrightnessAvailable?Visibility.Visible:Visibility.Collapsed;
            LevelsCard.Visibility=levels.VolumeAvailable||levels.BrightnessAvailable?Visibility.Visible:Visibility.Collapsed;
            Volume.Value=levels.IsMuted?0:levels.VolumePercent;Brightness.Value=levels.BrightnessPercent;
            VolumeText.Text=((int)Volume.Value).ToString();BrightnessText.Text=((int)Brightness.Value).ToString();
        }
        finally{painting=false;}
    }

    void Level_Changed(object sender,RoutedPropertyChangedEventArgs<double> e)
    {
        if(painting||!IsOpen||hardware is null)return;
        int value=WidgetMath.ClampPercent(e.NewValue);
        if(ReferenceEquals(sender,Volume)){pendingVolume=value;VolumeText.Text=value.ToString();}
        else{pendingBrightness=value;BrightnessText.Text=value.ToString();}
        if(!writing)WriteLevels(hardware).Observe("widgets-level");
    }

    /// <summary>Sends the newest level about 18 times a second; what a drag passed over in between is never written.</summary>
    async Task WriteLevels(HardwareSliderService service)
    {
        writing=true;
        try
        {
            while(pendingVolume is not null||pendingBrightness is not null)
            {
                await Task.Delay(55);
                (int? volume,int? brightness)=(pendingVolume,pendingBrightness);
                pendingVolume=pendingBrightness=null;
                if(volume is int v)await (v>0?service.TrySetVolumeAndMuteAsync(v,false):service.TrySetVolumePercentAsync(0));
                if(brightness is int b)await service.TrySetBrightnessPercentAsync(b);
            }
        }
        finally
        {
            writing=false;
            if(IsOpen&&!Volume.IsMouseCaptureWithin&&!Brightness.IsMouseCaptureWithin)ShowLevels(service.CurrentLevels);
        }
    }

    // --- Web shortcuts

    void BuildWeb(IReadOnlyList<WebWidgetDescriptor> web,Action<WebWidgetDescriptor> open)
    {
        WebCard.Visibility=web.Count>0?Visibility.Visible:Visibility.Collapsed;
        foreach(var page in web)
        {
            var button=new Button{Style=(Style)Resources["RoundButton"],Tag=0.15,Width=44,Height=44,ToolTip=page.Title};
            if(page.IconKey is "message-circle" or "calendar")button.Content=Resources[page.IconKey=="calendar"?"CalendarGlyph":"MessageGlyph"];
            else Icon(button,page.IconKey=="music"?"MusicIcon":"GlobeIcon");
            AutomationProperties.SetName(button,page.Title);
            button.Click+=(_,_)=>open(page);
            var cell=new StackPanel{Margin=new Thickness(2,0,2,6)};
            cell.Children.Add(button);
            cell.Children.Add(new TextBlock{Text=page.Title,FontSize=11.5,Margin=new Thickness(0,6,0,0),TextAlignment=TextAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis});
            WebButtons.Children.Add(cell);
        }
    }

    internal void Observe(Border lens,BackdropSample sample){if(ReferenceEquals(lens,Lens))legibility.Observe(sample);}
    internal bool Settled=>legibility.Settled;
    internal void AdvanceLegibility(double elapsed,bool animate)=>legibility.Advance(elapsed,animate);
}
