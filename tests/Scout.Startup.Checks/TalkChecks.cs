using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scout;
using Scout.Core;

internal static partial class Program
{
    /// <summary>Talking to Scout without its bar: the capsule comes, writes, answers and leaves, in the real windows. The words are given to it,
    /// because the machine of the test has no microphone.</summary>
    static async Task RunTalkChecks(MainWindow window)
    {
        async Task Until(Func<bool> ready,string what){for(var end=DateTime.UtcNow.AddSeconds(20);!ready();await Task.Delay(30))if(DateTime.UtcNow>end)throw new TimeoutException(what);}
        if(!window.IsVisible)Call(window,"ShowScout");
        await Started(window);
        var settings=(ScoutSettings)Get(window,"settings")!;var box=(TextBox)Get(window,"QueryBox")!;var countdown=(ScoutTimer)Get(window,"countdown")!;
        TalkCapsule? Talk()=>(TalkCapsule?)Get(window,"talk");
        void Picture(string name)
        {
            var shown=Talk()!;
            var picture=new RenderTargetBitmap((int)Math.Ceiling(shown.ActualWidth*2),(int)Math.Ceiling(shown.ActualHeight*2),192,192,PixelFormats.Pbgra32);
            var ground=new DrawingVisual();using(var dc=ground.RenderOpen())dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(96,110,128)),null,new Rect(0,0,shown.ActualWidth,shown.ActualHeight));
            picture.Render(ground);picture.Render(shown);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(picture));
            using var file=File.Create(Path.Combine(AppContext.BaseDirectory,"talk-"+name+".png"));encoder.Save(file);
        }
        async Task Hear(DictationState state,string text,string? code=null)
        {
            Call(window,"OnDictationEvent",new DictationEvent(1,1,state,text,state is DictationState.Finalized or DictationState.Error,code));
            await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Background);
        }
        // As if it had been called: the capsule, and what the dictation will say afterwards.
        async Task<TalkCapsule> Open()
        {
            if(Talk() is {} old){old.Leave(atOnce:true);await Until(()=>Talk() is null,"the one before leaves");}
            Set(window,"talkOrder",null);Set(window,"talkAnswered",false);
            var capsule=(TalkCapsule)Call(window,"OpenTalk")!;
            capsule.Doze();
            return capsule;
        }
        var screen=System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
        string place=settings.TalkPlace;
        Application.Current.Resources["UseAnimations"]=true;
        Check(ScoutMotion.Enabled,"talk: Windows lets things move in this session");
        window.Hide();countdown.Clear();box.Clear();
        try
        {
            settings.TalkPlace=TalkPlaces.Capsule;
            var capsule=await Open();
            await Until(()=>capsule.IsVisible,"the capsule shows");
            Check(!window.IsVisible&&!capsule.IsActive&&!capsule.ShowInTaskbar,"talk: the capsule comes without the bar and without taking the keyboard");
            GetWindowRect(capsule.Handle,out ScreenArea frame);
            Check(frame.Left>=screen.Left&&frame.Right<=screen.Right&&frame.Top>=screen.Top-20&&frame.Bottom<=screen.Bottom+20&&Math.Abs((frame.Left+frame.Right)/2-(screen.Left+screen.Right)/2)<=screen.Width/3,$"talk: it is on the screen ({frame.Left},{frame.Top} to {frame.Right},{frame.Bottom})");
            await Task.Delay(500);Picture("1-asleep");
            Check(capsule.Text.Length==0&&capsule.GlassWidth==TalkCapsule.GlassHeight,"talk: until it is sure that it was called, it is only the mascot");
            await Hear(DictationState.Listening,"");await Task.Delay(700);Picture("2-listening");
            Check(capsule.Spare>=-1&&capsule.Text.Length>0&&capsule.Heard.Length==0&&capsule.GlassWidth>TalkCapsule.GlassHeight,"talk: listening, it says so until there are words");
            await Hear(DictationState.Listening,"pon un temporizador");double some=capsule.GlassWidth;
            await Hear(DictationState.Listening,"pon un temporizador de cinco minutos");await Task.Delay(600);Picture("3-words");
            Check(capsule.Spare>=-1&&capsule.Heard=="pon un temporizador de cinco minutos"&&capsule.Text==capsule.Heard&&capsule.GlassWidth>some&&box.Text.Length==0,"talk: the words are written in the capsule while speaking, and it grows with them");
            await Hear(DictationState.Finalized,"pon un temporizador de cinco minutos");
            await Until(()=>countdown.Active,"the timer starts");await Task.Delay(600);Picture("4-done");
            Check(capsule.Spare>=-1&&countdown.Total==TimeSpan.FromMinutes(5)&&!window.IsVisible&&capsule.Text=="Temporizador de 5 minutos, en marcha",$"talk: the order is done and said without the bar ('{capsule.Text}')");
            await Until(()=>Talk() is null,"it leaves by itself");countdown.Clear();
            Check(!window.IsVisible,"talk: and it leaves by itself");

            // What can be taken back has its button on the capsule.
            capsule=await Open();await Hear(DictationState.Listening,"");
            Set(window,"talkOrder","sube el volumen");int undone=0;
            Call(window,"NotifyDone","Volumen al 60 %",(Action)(()=>undone++));
            await Task.Delay(600);Picture("5-undo");
            Check(capsule.Spare>=-1&&capsule.Offer.IsVisible&&Equals(capsule.Offer.Content,UiText.Get(UiStrings.PageUndo)),"talk: what can be undone has its button");
            capsule.Offer.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(undone==1&&capsule.Leaving,"talk: pressing it undoes, once, and it leaves");

            // Nothing heard, by its own keys: it is said and can be tried again.
            capsule=await Open();await Hear(DictationState.Listening,"");await Hear(DictationState.Finalized,"",DictationController.NoSpeech);
            await Task.Delay(500);Picture("6-nothing");
            Check(capsule.Spare>=-1&&capsule.Text==UiText.Get(UiStrings.VoiceNoSpeech)&&capsule.Offer.IsVisible&&!window.IsVisible,"talk: with no words it says so, with a button to try again");

            // The voice, made up: it moves with each syllable, and in silence it waits.
            capsule=await Open();await Hear(DictationState.Listening,"");await Task.Delay(700);
            var ear=(MascotListening)Get(capsule.Mascot,"ear")!;double most=0;
            for(int step=0;step<48;step++)
            {
                capsule.Hear(step%8<4?-24:-46);await Task.Delay(30);most=Math.Max(most,Math.Abs(ear.Pose.Tilt));
                if(step%6==5)Picture($"voice-{step/6+1}");
            }
            Check(ear.Beats>=4&&most>8,$"talk: the mascot moves with the voice ({ear.Beats} syllables, up to {most:0} degrees)");

            // Cancelled, it just goes.
            capsule=await Open();await Hear(DictationState.Listening,"hola");Call(window,"CancelTalk");
            await Until(()=>Talk() is null,"cancelled, it leaves");Check(!window.IsVisible&&box.Text.Length==0,"talk: cancelled, nothing is left behind");

            // Left halfway, it is waited for; whole, it is as quick as before.
            foreach(var (heard,pause) in new[]{("abre",VoiceOrders.UnfinishedPause),("anota que",VoiceOrders.UnfinishedPause),("busca",VoiceOrders.UnfinishedPause),("pon pausa",VoiceOrders.OpenEndedPause),("siguiente canción",VoiceOrders.WholePause),("baja el volumen al veinte",VoiceOrders.WholePause)})
            {
                capsule=await Open();await Hear(DictationState.Listening,heard);int waits=(int)Get(window,"dictationPause")!;
                Check(waits==pause,$"talk: after «{heard}» it waits {pause} ms ({waits})");
                Call(window,"CancelTalk");await Until(()=>Talk() is null,"cancelled, it leaves");
            }

            // The phrase was cut: the capsule asks, and the next words are the rest.
            var assistant=(AssistantList)Get(window,"assistant")!;
            capsule=await Open();await Hear(DictationState.Listening,"recuérdame en cinco minutos");
            Check((int)Get(window,"dictationPause")! ==VoiceOrders.UnfinishedPause,"talk: a reminder without its text is waited for");
            await Hear(DictationState.Listening,"recuérdame en cinco minutos llamar a Ana");
            Check((int)Get(window,"dictationPause")! ==VoiceOrders.ReminderPause,"talk: and one with it, a little, because it may go on");
            await Hear(DictationState.Finalized,"recuérdame en cinco minutos que");
            await Until(()=>assistant.Reminders.Count==1,"the reminder is kept, without its text");
            Check(capsule.Text.Contains("minutos",StringComparison.Ordinal)||capsule.Text.Length>0,"talk: and it is said ('"+capsule.Text+"')");
            // As when it opens the microphone again.
            capsule.Forget();Set(window,"talkQuestion","¿Qué te recuerdo?");Set(window,"talkOrder",null);
            await Hear(DictationState.Listening,"");await Task.Delay(700);Picture("reminder-rest");
            Check(capsule.Text=="¿Qué te recuerdo?","talk: it asks what for ('"+capsule.Text+"')");
            await Hear(DictationState.Finalized,"que llame al doctor");
            await Until(()=>assistant.Reminders is [{What:"Llame al doctor"}],"the next words complete it");
            Check(!window.IsVisible&&capsule.Text.StartsWith("Cambiado: ",StringComparison.Ordinal),"talk: the next words are the text, in the same reminder ('"+capsule.Text+"')");
            assistant.Remove([..assistant.Reminders]);
            // Without the hour, and nobody answers: the words wait in the bar.
            capsule=await Open();Set(window,"restAsked",((DateTime,string?,Reminder?))(DateTime.UtcNow,"recuérdame comprar leche",null));Set(window,"talkQuestion","¿A qué hora?");
            await Hear(DictationState.Finalized,"");
            await Until(()=>window.IsVisible,"the bar comes with the words");
            Check(box.Text=="recuérdame comprar leche a las "&&assistant.Reminders.Count==0,"talk: without an answer, nothing of what was said is lost ('"+box.Text+"')");
            await Until(()=>Talk() is null,"the capsule gives way");
            box.Clear();window.Hide();

            // Almost an order: it asks, and does not search.
            async Task<TalkCapsule> Doubt(bool bar=false)
            {
                countdown.Start(TimeSpan.FromMinutes(5),null);
                if(bar){if(Talk() is {} old){old.Leave(atOnce:true);await Until(()=>Talk() is null,"the one before leaves");}Call(window,"ShowScout");await Until(()=>window.IsVisible,"the bar shows");}
                else{await Open();await Hear(DictationState.Listening,"");}
                await Hear(DictationState.Finalized,"cansela el temporisador");
                await Until(()=>Talk() is {Other.IsVisible:true},"it asks");
                return Talk()!;
            }
            capsule=await Doubt();await Task.Delay(700);Picture("guess");
            Check(capsule.Spare>=-1&&capsule.Text=="¿Quitar el temporizador?"&&Equals(capsule.Offer.Content,"Hacerlo")&&Equals(capsule.Other.Content,"Buscarlo")&&!window.IsVisible&&countdown.Active,"guess: it asks what was probably meant, and does nothing yet ('"+capsule.Text+"')");
            capsule.Offer.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Until(()=>!countdown.Active,"it does it");Check(!window.IsVisible&&!capsule.Other.IsVisible,"guess: with the button, it does it in the same capsule ('"+capsule.Text+"')");
            capsule=await Doubt();await Hear(DictationState.Finalized,"Sí, por favor.");
            await Until(()=>!countdown.Active,"yes, by voice");Check(!window.IsVisible,"guess: «sí» does it too");
            capsule=await Doubt();await Hear(DictationState.Finalized,"");Check(!capsule.Leaving&&capsule.Other.IsVisible,"guess: silence leaves the question there");
            await Hear(DictationState.Finalized,"No.");await Until(()=>Talk() is null,"no, by voice");Check(countdown.Active&&!window.IsVisible,"guess: «no» does nothing");
            capsule=await Doubt(bar:true);Check(!window.IsVisible&&capsule.Text=="¿Quitar el temporizador?","guess: with the bar out, the question takes its place");
            capsule.Other.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Until(()=>window.IsVisible,"the bar comes");Check(box.Text=="cansela el temporisador"&&countdown.Active,"guess: or it is searched with the words that were heard ('"+box.Text+"')");
            await Until(()=>Talk() is null,"the capsule gives way");countdown.Clear();box.Clear();window.Hide();

            // More words than fit: the capsule stops growing.
            capsule=await Open();await Hear(DictationState.Listening,"busca el presupuesto que le mandamos en marzo a la gente de la oficina de Toronto sobre el edificio nuevo");
            await Task.Delay(700);Picture("7-long");
            Check(capsule.GlassWidth==TalkCapsule.Longest,"talk: with many words it stops growing and shows the last ones");

            // A search becomes the bar.
            capsule=await Open();await Hear(DictationState.Listening,"presupuesto 2026");await Hear(DictationState.Finalized,"presupuesto 2026");
            await Until(()=>window.IsVisible,"the bar comes");
            Check(box.Text=="presupuesto 2026"&&capsule.Leaving,$"talk: a search becomes the bar with its words ('{box.Text}')");
            await Until(()=>Talk() is null,"the capsule gives way");
            box.Clear();window.Hide();

            // Scout is opened in the middle of a phrase.
            settings.TalkPlace=TalkPlaces.Edge;
            capsule=await Open();await Task.Delay(600);Picture("8-edge-asleep");
            GetWindowRect(capsule.Handle,out frame);
            Check(Math.Abs(frame.Bottom-screen.Bottom)<=1,$"talk: the other place is the bottom of the screen ({frame.Bottom}, {screen.Bottom})");
            await Hear(DictationState.Listening,"");await Hear(DictationState.Listening,"abre el reporte");await Task.Delay(700);Picture("9-edge-words");
            Call(window,"ShowScout");
            await Until(()=>Talk() is null,"with the bar there is no capsule");Check(window.IsVisible,"talk: with Scout on screen, the bar is the one that listens");

            // The bar stays open when another window is used. Behind it nobody sees it listen: the capsule comes, by the key and by voice.
            bool InSight()=>(bool)Get(window,"BarInSight")!;
            Check(InSight(),"talk: in front, the bar is in sight");
            var other=new Window{Title="other",WindowStyle=WindowStyle.None,ShowInTaskbar=false,Topmost=true,Width=60,Height=60,Left=0,Top=0,WindowStartupLocation=WindowStartupLocation.Manual};
            try
            {
                other.Show();other.Activate();
                await Until(()=>!(bool)Get(window,"ScoutOwnsForeground")!,"the other window has the keyboard");
                Check(window.IsVisible&&InSight(),"talk: beside another window, the bar is still in sight");
                other.WindowState=WindowState.Maximized;
                await Until(()=>!InSight(),"the other window covers the bar");
                Check(window.IsVisible,"talk: covered, the bar is still open");
                var shortcut=(Task)Call(window,"RunShortcut",ShortcutMap.Talk)!;
                Check(!window.IsVisible&&Talk() is {IsVisible:true,Leaving:false},"talk: with the bar behind another window, holding the key shows the capsule");
                await shortcut;
                Call(window,"CancelTalk");await Until(()=>Talk() is null,"it leaves");
                Call(window,"ShowScout");await Until(()=>window.IsVisible,"the bar shows");
                other.Activate();await Until(()=>!InSight(),"covered again");
                Call(window,"OnWakeWordTriggered",new object?[]{null});
                await Until(()=>Talk() is {IsVisible:true},"called by voice, the capsule comes");
                Check(!window.IsVisible,"talk: and the bar behind does not take the words");
                Call(window,"CancelTalk");await Until(()=>Talk() is null,"it leaves");
                other.Close();

                // Asked for while the bar was leaving: its end must not cancel what is being said.
                Call(window,"ShowScout");await Until(()=>window.IsVisible,"the bar shows");
                Call(window,"LeaveScout");await (Task)Call(window,"RunShortcut",ShortcutMap.Talk)!;
                Check(!window.IsVisible&&(int)Get(window,"leaving")! ==0&&Talk() is {IsVisible:true},"talk: asked for while the bar leaves, the capsule comes at once");
                Call(window,"CancelTalk");await Until(()=>Talk() is null,"it leaves");
            }
            finally{other.Close();}
        }
        finally{settings.TalkPlace=place;Talk()?.Leave(atOnce:true);countdown.Clear();box.Clear();window.Hide();}
    }
}
