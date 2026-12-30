using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Scout.Core;
using Scout.Glass;
namespace Scout;

/// <summary>Scout listening without its bar: the mascot in one piece of glass, with the words that it hears at its right and then
/// what it understood. It is born where the bar would be, or it peeks out of the bottom of the screen. It never takes the keyboard.</summary>
internal sealed class TalkCapsule : Window
{
    internal const double GlassHeight=64,Longest=560,EdgeRise=66,PeekRise=36;
    const double Room=12,MascotSize=40,WordsFrom=38,WordsEnd=28,WordsHeight=56,WordsSize=17,SmallSize=14,EdgeCorner=30,Hidden=34,Smallest=0.82,ButtonGap=8;
    static readonly TimeSpan Reading=TimeSpan.FromSeconds(1.8),ReadingFailure=TimeSpan.FromSeconds(4),ReadingWithButton=TimeSpan.FromSeconds(6),ReadingQuestion=TimeSpan.FromSeconds(12);

    readonly bool edge;
    readonly Func<double,Point> place;
    readonly GlassPlate glass;
    readonly MascotView mascot=new(){Width=MascotSize,Height=MascotSize,Floating=true,IsHitTestVisible=false};
    readonly TextBlock kept=Words(),fresh=Words();
    readonly StackPanel line=new(){Orientation=Orientation.Horizontal,Height=WordsHeight};
    readonly Canvas view=new(){ClipToBounds=true,Height=WordsHeight};
    readonly Path check=new(){Width=24,Height=24};
    readonly Viewbox checkBox;
    readonly Button button=new(){MinHeight=30,Padding=new Thickness(12,3,12,3),Visibility=Visibility.Collapsed};
    readonly Button other=new(){MinHeight=30,Padding=new Thickness(12,3,12,3),Visibility=Visibility.Collapsed};
    readonly Canvas body=new(){Width=Longest+2*Room};
    readonly ScaleTransform size=new();
    readonly DispatcherTimer reading=new();
    IslandFrameClock frames;
    double width=GlassHeight,wide=GlassHeight,widthSpeed,rise,high,riseSpeed,middle=GlassHeight/2,centre=GlassHeight/2,middleSpeed,born,bornSpeed,shown,shownSpeed;
    double natural;
    bool ticking,gone,leaving,settled;
    Action? act,otherAct;
    bool asking;

    /// <summary>The words it heard, as they are on the glass.</summary>
    internal string Heard{get;private set;}="";
    /// <summary>What it says now, also when it is not what it heard.</summary>
    internal string Text=>kept.Text+fresh.Text;
    internal MascotView Mascot=>mascot;
    internal bool Leaving=>leaving||gone;
    internal Button Offer=>button;
    /// <summary>The second answer to a question.</summary>
    internal Button Other=>other;
    /// <summary>How wide its glass is going to be.</summary>
    internal double GlassWidth=>wide;
    /// <summary>What is left of the glass once its words and what goes after them are in. Below 0, something is cut.</summary>
    internal double Spare=>wide-(centre+WordsFrom+kept.ActualWidth+fresh.ActualWidth+After+WordsEnd);
    internal IntPtr Handle=>new WindowInteropHelper(this).Handle;
    internal event Action? Finished;
    /// <summary>A click on it while it listens: that was all.</summary>
    internal event Action? Pressed;

    static TextBlock Words()=>new(){FontSize=WordsSize,FontWeight=FontWeights.Medium,VerticalAlignment=VerticalAlignment.Center};

    /// <param name="edge">Out of the bottom of the screen instead of on its own.</param>
    /// <param name="place">For a scale, in pixels: the middle of its top side; at the edge, the middle of that side of the screen.</param>
    internal TalkCapsule(bool edge,string color,Func<double,Point> place)
    {
        this.edge=edge;this.place=place;
        glass=new(edge?EdgeCorner:GlassHeight/2,slim:true);
        Title="Scout";WindowStyle=WindowStyle.None;Background=Brushes.Transparent;ResizeMode=ResizeMode.NoResize;
        ShowInTaskbar=false;ShowActivated=false;Topmost=true;Focusable=false;WindowStartupLocation=WindowStartupLocation.Manual;
        PerPixelAlpha.Prepare(this);
        Resources.MergedDictionaries.Add(ThemePalette.Glass);
        body.SetResourceReference(TextElement.ForegroundProperty,"Ink");
        body.SetResourceReference(TextElement.FontFamilyProperty,"UiFont");
        body.Height=edge?Room+EdgeRise:GlassHeight+2*Room;
        body.ClipToBounds=edge;
        body.RenderTransform=size;body.RenderTransformOrigin=new(0.5,0.5);
        mascot.SetColor(color);
        check.SetResourceReference(Path.DataProperty,"CheckMaterialIcon");
        check.SetResourceReference(Shape.FillProperty,"Accent");
        checkBox=new(){Width=20,Height=20,Child=new Canvas{Width=24,Height=24,Children={check}},Visibility=Visibility.Collapsed,IsHitTestVisible=false};
        line.Children.Add(kept);line.Children.Add(fresh);
        view.Children.Add(line);view.IsHitTestVisible=false;
        foreach(var piece in new UIElement[]{glass,mascot,view,checkBox,other,button})body.Children.Add(piece);
        AutomationProperties.SetLiveSetting(fresh,AutomationLiveSetting.Polite);
        Content=body;
        glass.Unsettled+=StartTicking;
        reading.Tick+=(_,_)=>Leave();
        MouseEnter+=(_,_)=>reading.Stop();
        MouseLeave+=(_,_)=>{if(settled&&!Leaving)reading.Start();};
        // What was answered is done in the same capsule, which goes on to say it.
        button.Click+=(_,_)=>{var run=act;if(!asking)Leave();run?.Invoke();};
        other.Click+=(_,_)=>otherAct?.Invoke();
        other.SetResourceReference(StyleProperty,"SecondaryButton");
        MouseLeftButtonUp+=(_,e)=>{e.Handled=true;if(settled)Leave();else Pressed?.Invoke();};
        DpiChanged+=(_,_)=>Follow();
    }

    double Scale=>VisualTreeHelper.GetDpi(this).DpiScaleX;

    internal void Open(LiquidBackdropCapture? live,Brush material,double rim)
    {
        rise=edge?0:GlassHeight;high=edge?PeekRise:GlassHeight;
        Measure();width=wide;middle=centre;
        if(!Motion.Enabled){born=1;rise=high;}
        if(edge)born=1;
        Pose();
        new WindowInteropHelper(this).EnsureHandle();
        ShowGlass(live,material,rim);
        Follow();
        Show();
        Follow();
        if(Motion.Level==MotionLevel.Reduced)body.BeginAnimation(OpacityProperty,Motion.FadeFloating(1,0));
        StartTicking();
    }

    internal void ShowGlass(LiquidBackdropCapture? live,Brush material,double rim)
    {
        glass.Show(live,material,rim);
        live?.Follow(Handle);
    }

    // --- What it is doing

    /// <summary>It may have been called, or the microphone is still opening.</summary>
    internal void Doze()=>mascot.Doze();

    /// <param name="hint">What it says until there are words.</param>
    internal void Listen(string hint)
    {
        if(Leaving)return;
        settled=asking=false;act=null;reading.Stop();
        other.Visibility=button.Visibility=checkBox.Visibility=Visibility.Collapsed;
        mascot.Listen();
        high=edge?EdgeRise:GlassHeight;
        if(Heard.Length==0)Write(hint,dim:true);
        else StartTicking();
    }

    /// <summary>What it had heard belongs to the order before.</summary>
    internal void Forget()=>Heard="";

    internal void Hear(double decibels)=>mascot.Hear(decibels);

    internal void Say(string words)
    {
        if(Leaving||words.Length==0||words==Heard)return;
        Heard=words;
        mascot.HearWord();
        Write(words,dim:false);
    }

    /// <summary>What it did, or why it could not. It leaves by itself once it has been read.</summary>
    internal void Answer(string message,MainWindow.NoticeKind kind,Action? action,string? label)
    {
        if(Leaving)return;
        bool first=!settled;
        asking=false;other.Visibility=Visibility.Collapsed;
        settled=true;act=action;high=edge?EdgeRise:GlassHeight;
        if(kind==MainWindow.NoticeKind.Done){if(first)mascot.Understand(MascotPhase.Selected);}else mascot.StopListening();
        checkBox.Visibility=kind==MainWindow.NoticeKind.Done&&action is null?Visibility.Visible:Visibility.Collapsed;
        button.Visibility=action is null?Visibility.Collapsed:Visibility.Visible;
        button.Content=label;
        button.SetResourceReference(StyleProperty,kind==MainWindow.NoticeKind.Failed?"SecondaryButton":"QuietButton");
        Write(message,dim:false);
        if(checkBox.IsVisible)CheckTrace.Draw(check);
        reading.Stop();
        reading.Interval=action is not null?ReadingWithButton:kind==MainWindow.NoticeKind.Done?Reading:ReadingFailure;
        if(!IsMouseOver)reading.Start();
        if(AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(fresh)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    /// <summary>A question with two answers. Without any, it leaves by itself.</summary>
    internal void Ask(string question,string yes,Action accept,string no,Action refuse)
    {
        if(Leaving)return;
        Heard="";
        Answer(question,MainWindow.NoticeKind.Plain,accept,yes);
        button.SetResourceReference(StyleProperty,"PrimaryButton");
        asking=true;otherAct=refuse;other.Content=no;other.Visibility=Visibility.Visible;
        Measure();StartTicking();
        reading.Interval=ReadingQuestion;
    }

    /// <summary>It is opening something: the mascot makes way, as in the bar.</summary>
    internal void Launch(string message)
    {
        if(Leaving)return;
        mascot.Understand(MascotPhase.Launch);
        Answer(message,MainWindow.NoticeKind.Done,null,null);
    }

    /// <summary>It goes back into the mascot and leaves; at the edge, it goes down.</summary>
    /// <param name="toBar">The bar is taking its place: it only fades.</param>
    internal void Leave(bool atOnce=false,bool toBar=false)
    {
        reading.Stop();
        if(gone||leaving&&!atOnce)return;
        if(atOnce||Motion.Level==MotionLevel.None||!IsVisible){Finish();return;}
        leaving=true;
        IsHitTestVisible=false;
        mascot.StopListening();
        other.Visibility=button.Visibility=checkBox.Visibility=Visibility.Collapsed;
        bool folds=Motion.Enabled&&!toBar;
        if(folds){wide=edge?84:GlassHeight;centre=wide/2;high=edge?-4:GlassHeight;StartTicking();}
        var fade=Motion.FadeFloating(0);
        if(folds)fade.BeginTime=TimeSpan.FromSeconds(edge?0.26:0.18);
        fade.Completed+=(_,_)=>Finish();
        body.BeginAnimation(OpacityProperty,fade);
    }

    void Finish(){if(gone)return;Ended();Close();Finished?.Invoke();}
    void Ended(){gone=true;StopTicking();reading.Stop();glass.Detach();}
    /// <summary>The system can also close it, when the session ends.</summary>
    protected override void OnClosed(EventArgs e){base.OnClosed(e);if(gone)return;Ended();Finished?.Invoke();}

    // --- Its size and its words

    void Write(string text,bool dim)
    {
        string before=Text;
        // What was already there stays still and only the new word comes in.
        fresh.FontSize=WordsSize;fresh.TextWrapping=TextWrapping.NoWrap;fresh.MaxWidth=double.PositiveInfinity;
        string stays=!dim&&!settled&&before.Length>0&&text.StartsWith(before,StringComparison.Ordinal)?before:"";
        kept.Text=stays;fresh.Text=text[stays.Length..];
        foreach(var part in new[]{kept,fresh})part.SetResourceReference(TextBlock.ForegroundProperty,dim?"Muted":"Ink");
        fresh.BeginAnimation(OpacityProperty,Motion.Level==MotionLevel.None?null:Motion.Fade(1,0));
        Measure();
        if(!Motion.Enabled||!IsVisible){width=wide;middle=centre;}
        StartTicking();
    }

    void Measure()
    {
        // Measuring only the line would give its old size: the letters that changed are further inside.
        UpdateLayout();
        natural=Math.Ceiling(line.DesiredSize.Width);
        // What it answers is read from the start and whole: if it is long, in smaller letters and more than one line.
        if(settled&&natural>Most)
        {
            fresh.FontSize=SmallSize;fresh.TextWrapping=TextWrapping.Wrap;fresh.TextTrimming=TextTrimming.CharacterEllipsis;fresh.MaxWidth=Most;
            UpdateLayout();
            natural=Math.Min(Most,Math.Ceiling(line.DesiredSize.Width));
        }
        if(Text.Length==0){wide=edge?high<=PeekRise?84:100:GlassHeight;centre=wide/2;return;}
        centre=edge?46:GlassHeight/2;
        wide=Math.Min(Longest,centre+WordsFrom+natural+After+WordsEnd);
    }

    /// <summary>How long the words can be.</summary>
    double Most=>Longest-(edge?46:GlassHeight/2)-WordsFrom-WordsEnd-After;

    /// <summary>What goes after the words.</summary>
    double After
    {
        get
        {
            if(button.Visibility==Visibility.Visible)return button.DesiredSize.Width+4+(other.Visibility==Visibility.Visible?other.DesiredSize.Width+ButtonGap:0);
            return checkBox.Visibility==Visibility.Visible?28:0;
        }
    }

    void Pose()
    {
        double w=Math.Clamp(width,GlassHeight,Longest+4),left=Room+(Longest-w)/2,visible=Math.Max(0,rise);
        double top=edge?Room+EdgeRise-visible:Room,tall=edge?visible+Hidden:GlassHeight;
        glass.Width=w;glass.Height=tall;
        Canvas.SetLeft(glass,left);Canvas.SetTop(glass,top);
        // At the edge the mascot goes up with the glass, and while it only peeks, half of it is still under.
        double row=edge?top+Math.Min(32,24+Math.Max(0,visible-PeekRise)*0.4):Room+GlassHeight/2;
        Canvas.SetLeft(mascot,left+middle-MascotSize/2);Canvas.SetTop(mascot,row-MascotSize/2);
        double from=left+middle+WordsFrom,after=After,seen=Math.Max(0,left+w-WordsEnd-after-from);
        view.Width=seen;
        Canvas.SetLeft(view,from);Canvas.SetTop(view,row-view.Height/2);
        view.Opacity=shown;
        // Too long to fit, the end is what matters: it is what was just said.
        double past=Math.Max(0,natural-Most);
        Canvas.SetLeft(line,-past);
        view.OpacityMask=past>0?longFade:null;
        Canvas.SetLeft(checkBox,left+w-WordsEnd-20);Canvas.SetTop(checkBox,row-10);
        Canvas.SetLeft(button,left+w-WordsEnd-button.DesiredSize.Width+14);Canvas.SetTop(button,row-button.DesiredSize.Height/2);
        Canvas.SetLeft(other,Canvas.GetLeft(button)-ButtonGap-other.DesiredSize.Width);Canvas.SetTop(other,row-other.DesiredSize.Height/2);
        checkBox.Opacity=button.Opacity=other.Opacity=shown;
        size.ScaleX=size.ScaleY=edge?1:Smallest+(1-Smallest)*born;
        glass.Opacity=Math.Clamp(born*1.4,0,1);mascot.Opacity=glass.Opacity;
    }
    static readonly Brush longFade=MakeFade();
    static LinearGradientBrush MakeFade()
    {
        var fade=new LinearGradientBrush(Colors.Transparent,Colors.Black,0){MappingMode=BrushMappingMode.Absolute,StartPoint=new(0,0),EndPoint=new(28,0)};
        fade.Freeze();return fade;
    }

    void StartTicking()
    {
        if(ticking||gone)return;
        ticking=true;frames.Reset();
        CompositionTarget.Rendering+=OnFrame;
    }
    void StopTicking()
    {
        if(!ticking)return;
        ticking=false;
        CompositionTarget.Rendering-=OnFrame;
    }

    static readonly Spring Growing=new(0.32,0.10);

    void OnFrame(object? sender,EventArgs e)
    {
        double dt=frames.Advance(e);
        if(dt<=0)return;
        glass.Advance(dt);
        var spring=leaving?Spring.Shape.Exit:Growing;
        double words=Text.Length>0&&!leaving?1:0;
        LiquidSpring.Step(ref width,ref widthSpeed,wide,spring,dt);
        LiquidSpring.Step(ref middle,ref middleSpeed,centre,spring,dt);
        LiquidSpring.Step(ref rise,ref riseSpeed,high,spring,dt);
        LiquidSpring.Step(ref born,ref bornSpeed,1,Spring.Shape,dt);
        LiquidSpring.Step(ref shown,ref shownSpeed,words,Spring.Response,dt);
        Pose();
        glass.Moved();
        if(width==wide&&middle==centre&&rise==high&&born==1&&shown==words&&glass.Settled)StopTicking();
    }

    // --- Its place

    internal void Follow()
    {
        if(gone||Handle==IntPtr.Zero)return;
        double scale=Scale;var at=place(scale);
        double wideness=body.Width*scale,tallness=body.Height*scale;
        SetWindowPos(Handle,IntPtr.Zero,(int)Math.Round(at.X-wideness/2),(int)Math.Round(edge?at.Y-tallness:at.Y-Room*scale),(int)Math.Round(wideness),(int)Math.Round(tallness),NoZOrder|NoActivate);
        glass.Moved();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if(HwndSource.FromHwnd(Handle) is {} source){PerPixelAlpha.Attach(this,source);PerPixelAlpha.Still(source);}
        // A click works without taking the keyboard from what the user is writing, and it stays out of Alt+Tab.
        SetWindowLongPtr(Handle,ExtendedStyle,GetWindowLongPtr(Handle,ExtendedStyle)|NeverActive|ToolWindow);
    }

    const int ExtendedStyle=-20;
    const nint NeverActive=0x08000000,ToolWindow=0x80;
    const uint NoZOrder=4,NoActivate=0x10;
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]static extern nint GetWindowLongPtr(IntPtr window,int index);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")]static extern nint SetWindowLongPtr(IntPtr window,int index,nint value);
}
