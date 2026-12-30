using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Core;
namespace Scout;

/// <summary>
/// Talking to Scout without its bar on screen: with «Hey Scout» or with the keys, a small capsule with the mascot listens, writes
/// what it hears, does it and says so. What turns out to be a search becomes the bar, with its words.
/// With the bar on screen, the mascot that is already there listens, and there is no capsule.
/// </summary>
public partial class MainWindow
{
    TalkCapsule? talk;
    /// <summary>The words of the order that is being answered; null while it still listens.</summary>
    string? talkOrder;
    int talkTurn;
    bool talkAnswered;
    /// <summary>After an order that says nothing by itself, this long and it leaves.</summary>
    static readonly TimeSpan TalkPatience=TimeSpan.FromSeconds(1.5);

    /// <summary>The capsule is the one that listens and answers, and not the bar.</summary>
    bool Talking=>talk is {Leaving:false}&&!IsVisible;

    TalkCapsule OpenTalk()
    {
        if(talk is {Leaving:false} shown)return shown;
        talk?.Leave(atOnce:true);
        // Where the bar would come out now.
        if(!IsVisible&&PresentationSource.FromVisual(this) is not null){MoveToPreferredMonitor();ClampWindow();}
        bool edge=TalkPlaces.Normalize(settings.TalkPlace)==TalkPlaces.Edge;
        var capsule=new TalkCapsule(edge,settings.BrandColor,scale=>TalkPoint(edge,scale));
        talk=capsule;talkOrder=null;talkTurn++;
        capsule.Pressed+=()=>{if(IsDictationActive)dictation?.StopAndFinalizeAsync().Observe("talk-end");else CancelTalk();};
        capsule.Finished+=()=>
        {
            if(ReferenceEquals(talk,capsule))talk=null;
            RefreshSmallGlass();
        };
        var (live,material,rim)=SmallGlass(capsule);
        MeasureTalk(capsule);
        capsule.Open(live,material,rim);
        RefreshSmallGlass();
        return capsule;
    }

    /// <summary>In pixels: the middle of the top of the capsule, on the bar; at the edge, the middle of the bottom of the screen.</summary>
    Point TalkPoint(bool edge,double scale)
    {
        var screen=System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea??new(0,0,1280,720);
        Point middle=new(screen.Left+screen.Width/2.0,screen.Top+screen.Height*0.12);
        if(PresentationSource.FromVisual(this) is not null&&BarIsland.ActualWidth>0)
        {
            Point corner=BarIsland.PointToScreen(new Point()),end=BarIsland.PointToScreen(new Point(BarIsland.ActualWidth,BarIsland.ActualHeight));
            middle=new((corner.X+end.X)/2,(corner.Y+end.Y-TalkCapsule.GlassHeight*scale)/2);
            screen=System.Windows.Forms.Screen.FromPoint(new((int)middle.X,(int)middle.Y)).WorkingArea;
        }
        return edge?new(screen.Left+screen.Width/2.0,screen.Bottom):new(middle.X,Math.Clamp(middle.Y,screen.Top,Math.Max(screen.Top,screen.Bottom-TalkCapsule.GlassHeight*scale)));
    }

    /// <summary>The bar is on screen and the user can see it. Without the keyboard it stays open, and other windows cover it.</summary>
    bool BarInSight
    {
        get
        {
            if(!IsVisible||leaving!=0||preparingHidden)return false;
            if(ScoutOwnsForeground||BarIsland.ActualWidth<=0||source is null)return true;
            if(WindowState==WindowState.Minimized)return false;
            int seen=0;
            foreach(double part in new[]{0.1,0.5,0.9})
            {
                var at=BarIsland.PointToScreen(new Point(BarIsland.ActualWidth*part,BarIsland.ActualHeight/2));
                if(GetAncestor(WindowFromPoint(new ScreenPoint{X=(int)at.X,Y=(int)at.Y}),RootWindow)==source.Handle)seen++;
            }
            return seen>=2;
        }
    }
    const uint RootWindow=2;
    [StructLayout(LayoutKind.Sequential)]struct ScreenPoint{public int X,Y;}
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern IntPtr WindowFromPoint(ScreenPoint point);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern IntPtr GetAncestor(IntPtr window,uint which);

    /// <summary>Listens in the capsule. It is on screen before the microphone opens, so nobody has to wait to see it.</summary>
    void StartTalk(bool fromWakeWord=false)
    {
        if(exiting||IsDictationActive)return;
        PerformanceLog.Add("talk",fromWakeWord?"called":"asked");
        CancelBackgroundBootGrace();
        // A bar that nobody sees would take the words, or cancel them as it finishes leaving.
        FinishHiddenPreparation();
        if(IsVisible){Hide();StopLeaving();}
        var target=Native.Capture();if(Native.ValidExternal(target))previous=target;
        bool fresh=talk is not {Leaving:false};
        var capsule=OpenTalk();
        talkOrder=null;talkAnswered=false;talkTurn++;
        capsule.Forget();
        if(fresh)capsule.Doze();
        hotkeys.HoldEscape(true);
        Begin().Observe("talk");

        async Task Begin()
        {
            try{await StartDictationAsync(fromWakeWord);}
            catch(Exception error)
            {
                FailureLog.RecordTolerated(error,"talk-start");
                NotifyFailure(UiText.Get(UiStrings.ErrorDictation,PlainError.Text(error,UiText.Language)),RetryDictation);
            }
        }
    }

    /// <summary>What the dictation says, while the capsule is the one that listens.</summary>
    void HearTalk(TalkCapsule capsule,DictationEvent evt)
    {
        if(guessAsked is not null&&HearAnswer(evt))return;
        switch(evt.State)
        {
            case DictationState.Listening:
                capsule.Listen(talkQuestion??UiText.Get(dictation?.IsEngineReady==false?UiStrings.VoicePreparing:UiStrings.VoiceListening));
                if(evt.Text.Length==0){dictationHeard=false;break;}
                WaitFor(evt.Text);dictationHeard=true;voiceSeen=true;wakeLastVoiceTick=lastWordsTick=Environment.TickCount64;
                capsule.Say(wakeDictation?WakeWordListenerService.StripWakePhrase(evt.Text):DictationText.ForSearch(evt.Text));
                break;
            case DictationState.Finalized:
                hotkeys.HoldEscape(false);
                bool silent=string.IsNullOrWhiteSpace(evt.Text);
                if(silent&&NoRest()){capsule.Leave();break;}
                if(silent&&!wakeDictation&&!dictationHeard){SayNothingHeard(evt.ErrorCode);break;}
                if(!silent)RememberDictated();
                string order=silent||wakeDictation&&VoiceIntentPolicy.IsBareWakePhrase(evt.Text)?""
                    :wakeDictation?VoiceIntentPolicy.ExtractCommandAfterWakePhrase(evt.Text):DictationText.ForSearch(evt.Text);
                if(order.Length==0){capsule.Leave();break;}
                capsule.Say(order);
                AnswerTalk(order).Observe("talk-order");
                break;
            case DictationState.Cancelled:
                // What was answered with a button is already being done.
                if(talkOrder is not null)break;
                NoRest(leave:true);hotkeys.HoldEscape(false);capsule.Leave();
                break;
            case DictationState.Idle:
                hotkeys.HoldEscape(false);if(talkOrder is null&&!talkAnswered)capsule.Leave();
                break;
            case DictationState.Error:
                NoRest(leave:true);hotkeys.HoldEscape(false);
                FailureLog.Record(new InvalidOperationException("dictation"),"dictation",component:"dictation",stateTransition:evt.ErrorCode??"error");
                NotifyFailure(MapDictationError(evt.ErrorCode),RetryDictation);
                break;
        }
    }

    async Task AnswerTalk(string order)
    {
        int turn=++talkTurn;
        talkOrder=order;talkAnswered=false;
        await ResolveVoiceIntentAsync(order,()=>turn==talkTurn&&talkOrder==order);
        await Task.Delay(TalkPatience);
        // Some orders say nothing: what they did is on the screen.
        if(turn==talkTurn&&!talkAnswered&&talkOrder==order&&!answeringTalk)talk?.Leave();
    }

    bool answeringTalk;
    /// <summary>The order itself. While it runs, however long it takes, the capsule stays.</summary>
    async Task ObeyVoice(VoiceIntentResult intent)
    {
        if((Guessed(intent)??await Understood(intent)) is {} meant){AskGuess(meant.Said,meant.Order);return;}
        bool mine=Talking;
        if(mine)answeringTalk=true;
        try{await RunVoiceOrder(intent);}
        finally{if(mine)answeringTalk=false;}
        if(mine&&!talkAnswered)talk?.Leave();
    }

    /// <summary>A notice while the capsule is out is said by the capsule. False when it is for the bar.</summary>
    bool TalkSays(string message,NoticeKind kind,Action? action,UiString? label)
    {
        if(!Talking||talkOrder is null&&(kind!=NoticeKind.Failed||IsDictationActive))return false;
        talkAnswered=true;
        talk!.Answer(message,kind,action,action is null?null:UiText.Get(label??(kind==NoticeKind.Failed?UiStrings.Retry:UiStrings.PageUndo)));
        return true;
    }

    void TalkOpens(string name)
    {
        if(!Talking||talkOrder is null)return;
        talkAnswered=true;
        talk!.Launch(UiText.Get(UiStrings.VoiceOpening,name));
    }

    /// <summary>It was not an order, or it needs more than a capsule: the bar comes with the words.</summary>
    void TalkToBar()
    {
        if(!Talking||talkOrder is not {} words)return;
        talkAnswered=true;
        ShowScout();
        QueryBox.Text=words;QueryBox.CaretIndex=words.Length;QueryBox.Focus();
    }

    /// <summary>Scout came out while the capsule was there: it goes on listening in the bar, with what it had heard.</summary>
    void WatchTalk()
    {
        IsVisibleChanged+=(_,_)=>
        {
            if(!IsVisible||talk is not {Leaving:false} capsule)return;
            hotkeys.HoldEscape(false);talkQuestion=null;
            if(IsDictationActive)
            {
                BrandMascot.Listen();
                if(capsule.Heard.Length>0){QueryBox.Text=capsule.Heard;QueryBox.CaretIndex=capsule.Heard.Length;}
            }
            PerformanceLog.Add("talk","to-bar");
            capsule.Leave(toBar:true);
        };
        Closed+=(_,_)=>talk?.Leave(atOnce:true);
    }

    void CancelTalk()
    {
        hotkeys.HoldEscape(false);
        CancelDictationSynchronously();
        talkOrder=null;talkTurn++;
        talk?.Leave();
    }

    // --- The keys: a touch listens until the voice stops; held down, until they are let go

    static readonly TimeSpan HoldLook=TimeSpan.FromMilliseconds(30);
    const int HoldMs=450;
    DispatcherTimer? holdTimer;
    volatile bool talkHeld;

    /// <summary>Windows only tells when a shortcut goes down, so while it lasts the key is looked at.</summary>
    void WatchTalkKeys()
    {
        holdTimer?.Stop();talkHeld=false;
        int key=(int)shortcuts[ShortcutMap.Talk].Chord.Key;
        if(key==0||!IsKeyDown(key))return;
        long since=Environment.TickCount64;
        var look=holdTimer=new DispatcherTimer(DispatcherPriority.Input){Interval=HoldLook};
        look.Tick+=(_,_)=>
        {
            if(!exiting&&IsDictationActive&&IsKeyDown(key)){if(Environment.TickCount64-since>HoldMs)talkHeld=true;return;}
            look.Stop();
            if(!talkHeld)return;
            talkHeld=false;
            if(!exiting&&IsDictationActive)dictation?.StopAndFinalizeAsync().Observe("talk-release");
        };
        look.Start();
    }

    static bool IsKeyDown(int key)=>(GetAsyncKeyState(key)&0x8000)!=0;
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)][DllImport("user32.dll")]static extern short GetAsyncKeyState(int key);
}
