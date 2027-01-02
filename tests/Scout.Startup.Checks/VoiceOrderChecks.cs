using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Scout;
using Scout.Core;
internal static partial class Program
{
    /// <summary>The voice orders in the real window, from the sentence to the notice. It leaves the theme and the volume of Windows as they were.</summary>
    static async Task RunVoiceOrderChecks(MainWindow window)
    {
        if(!window.IsVisible)Call(window,"ShowScout");
        await Started(window);
        var box=(TextBox)Get(window,"QueryBox")!;var notice=(TextBlock)Get(window,"Toast")!;var host=(FrameworkElement)Get(window,"ToastHost")!;var undo=(Button)Get(window,"ToastButton")!;
        var engine=new VoiceIntentEngine();
        // A notice fades out: what comes next is looked at once it has left.
        async Task Quiet(){Call(window,"HideNotice");for(int wait=0;wait<50&&host.Visibility==Visibility.Visible;wait++)await Task.Delay(20);}
        async Task Say(string phrase)
        {
            await Quiet();
            box.Text=phrase;box.CaretIndex=phrase.Length;
            await window.RunVoiceOrder(await engine.ResolveAsync(phrase)).WaitAsync(TimeSpan.FromSeconds(20));
        }
        // When it stops listening, with the real method and the clock moved back.
        bool unused=Get(window,"dictation") is null;Call(window,"EnsureDictationController");
        bool Ends(bool called,int pause,int silence,int since,int words)
        {
            long now=Environment.TickCount64;
            Set(window,"wakeDictation",called);Set(window,"dictationPause",pause);Set(window,"voiceSeen",true);Set(window,"wakeNoiseFloor",.001f);Set(window,"wakeEndRequested",0);
            Set(window,"wakeStartTick",now-since);Set(window,"wakeLastVoiceTick",now-silence);Set(window,"lastWordsTick",now-words);
            Call(window,"EndDictationOnSilence",0f);
            bool ended=(int)Get(window,"wakeEndRequested")! is 1;
            Set(window,"wakeEndRequested",0);Set(window,"wakeDictation",false);Set(window,"dictationPause",VoiceOrders.SearchPause);
            return ended;
        }
        Check(Ends(true,VoiceOrders.SearchPause,1500,6000,1500)&&!Ends(false,VoiceOrders.SearchPause,1500,6000,1500)&&Ends(false,VoiceOrders.SearchPause,1900,6000,1900),"voice: a search ends after its silence, a little sooner with «Hey Scout»");
        Check(!Ends(true,3000,2600,6000,2600)&&Ends(true,3000,3100,6000,3100)&&!Ends(false,3000,2600,6000,2600),"voice: a phrase left halfway is waited for, also with «Hey Scout»");
        Check(!Ends(true,VoiceOrders.SearchPause,300,16000,300)&&Ends(true,VoiceOrders.SearchPause,300,16000,9000)&&Ends(true,VoiceOrders.SearchPause,300,31000,300),"voice: with «Hey Scout», whoever is still talking is not cut at 15 s, and the noise of the room is");
        // With a song or a television there is always a voice: no new words end it. With the keys held, never.
        bool EndsInNoise(int pause,int since,int? words,bool ready=true,bool live=true,bool held=false)
        {
            object heard=Get(window,"dictation")!,microphone=Get(heard,"capture")!;long now=Environment.TickCount64;
            Set(heard,"engineReady",ready);((IMicrophoneCapture)microphone).Untreated=live;
            Set(window,"talkHeld",held);Set(window,"wakeDictation",false);Set(window,"dictationPause",pause);Set(window,"voiceSeen",true);Set(window,"wakeNoiseFloor",.001f);Set(window,"wakeEndRequested",0);
            Set(window,"wakeStartTick",now-since);Set(window,"writingSince",now-since);Set(window,"wakeLastVoiceTick",now);Set(window,"lastWordsTick",words is {} ago?now-ago:0L);
            Call(window,"EndDictationOnSilence",.2f);
            bool ended=(int)Get(window,"wakeEndRequested")! is 1;
            Set(window,"wakeEndRequested",0);Set(window,"talkHeld",false);Set(window,"dictationPause",VoiceOrders.SearchPause);Set(heard,"engineReady",false);((IMicrophoneCapture)microphone).Untreated=false;
            return ended;
        }
        Check(EndsInNoise(VoiceOrders.WholePause,4000,2300)&&!EndsInNoise(VoiceOrders.WholePause,4000,1500)&&EndsInNoise(VoiceOrders.SearchPause,8000,4300)&&!EndsInNoise(VoiceOrders.SearchPause,8000,3500),"voice: with a song it ends when there are no new words");
        Check(EndsInNoise(VoiceOrders.SearchPause,11000,null)&&!EndsInNoise(VoiceOrders.SearchPause,9000,null)&&!EndsInNoise(VoiceOrders.SearchPause,20000,null,ready:false),"voice: sound that nothing is written of ends, but not while the engine loads");
        Check(!EndsInNoise(VoiceOrders.WholePause,9000,6000,held:true)&&!EndsInNoise(VoiceOrders.WholePause,9000,6000,live:false),"voice: not with the keys held, nor with an engine that does not write live");
        // Enter does what is written. If Scout went on listening, the same order would be done again when it finished.
        {
            await Quiet();
            var listening=(DictationController)Get(window,"dictation")!;var gate=(DictationRevisionGate)Get(listening,"gate")!;
            gate.TryAdvance(gate.BeginSession().SessionId,DictationState.Listening,out _);
            box.Focus();box.Text="volumen";box.CaretIndex=7;
            box.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,PresentationSource.FromVisual(box)!,Environment.TickCount,System.Windows.Input.Key.Enter){RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent});
            Check(listening.State==DictationState.Cancelled&&box.Text=="volumen",$"voice: Enter stops listening and keeps what is written ({listening.State})");
            await Task.Delay(300);box.Text="";await Task.Delay(300);
        }
        // As it was found: the bar says something else while an engine is not loaded yet.
        if(unused){((IDisposable)Get(window,"dictation")!).Dispose();Set(window,"dictation",null!);}
        bool Said(string text)=>host.Visibility==Visibility.Visible&&notice.Text==text;
        async Task Undo(Func<bool> back)
        {
            undo.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            for(int wait=0;wait<100&&!back();wait++)await Task.Delay(50);
        }

        await Say("presupuesto 2026");Check(host.Visibility!=Visibility.Visible&&box.Text=="presupuesto 2026","voice: a search stays as a search");
        await Say("borra ese archivo");Check(Said(UiText.Get(UiStrings.VoiceNoDelete))&&undo.Visibility!=Visibility.Visible,"voice: deleting files is not done, and it is said");
        await Say("envía un mensaje a Juan");Check(Said(UiText.Get(UiStrings.VoiceNoSend)),"voice: nor sending messages");

        string? Theme()=>QuickSettings.StateAsync(QuickToggles.Theme).GetAwaiter().GetResult();
        string first=Theme()!,dark=UiText.Get(UiStrings.QuickToggleDark),light=UiText.Get(UiStrings.QuickToggleLight);
        await Say(first==dark?"pon el modo claro":"pon el modo oscuro");string other=first==dark?light:dark;
        Check(Theme()==other&&Said(other)&&undo.IsVisible&&box.Text.Length==0,"voice: the theme changes by itself, it is said and it can be undone");
        await Undo(()=>Theme()==first);Check(Theme()==first,"voice: undoing leaves the theme as it was");
        await Say(first==dark?"pon el modo oscuro":"pon el modo claro");Check(Said(first)&&undo.Visibility!=Visibility.Visible,"voice: with nothing changed there is nothing to undo");

        if(Get(window,"hardwareSliderService") is not HardwareSliderService levels){Call(window,"InitializeMediaAndHardwareWidgets");levels=(HardwareSliderService)Get(window,"hardwareSliderService")!;}
        var now=await levels.RefreshAsync(false);
        await Say("sube el volumen al 60");
        if(now.VolumeAvailable)
        {
            Check((await levels.RefreshAsync(false)).VolumePercent==60&&Said(UiText.Get(UiStrings.VoiceVolume,60)),"voice: the volume is the one that was said");
            await Undo(()=>levels.CurrentLevels.VolumePercent==now.VolumePercent);var back=await levels.RefreshAsync(false);
            Check(back.VolumePercent==now.VolumePercent&&back.IsMuted==now.IsMuted,"voice: undoing leaves the volume as it was");
        }
        else Check(Said(UiText.Get(UiStrings.VoiceNoVolume)),"voice: without a sound device it is said (this machine has none)");

        await Say("pausa la música");
        if(((SystemMediaWidgetService)Get(window,"mediaWidgetService")!).CurrentSnapshot?.IsPlaying!=true)Check(Said(UiText.Get(UiStrings.VoiceNothingPlaying)),"voice: pausing with nothing playing does not start it");

        await Say("abre una aplicación imaginaria");Check(Said(UiText.Get(UiStrings.VoiceNoApplication,"una aplicación imaginaria"))&&box.Text=="abre una aplicación imaginaria","voice: what is not installed stays as a search, and it is said");

        await RunSongChecks(window,box,Said);
        // The page that played is closed: Windows takes a moment to forget its song, and pausing means something else until then.
        var player=(SystemMediaWidgetService)Get(window,"mediaWidgetService")!;
        for(int wait=0;wait<100&&player.CurrentSnapshot?.IsPlaying==true;wait++)await Task.Delay(100);
        Check(player.CurrentSnapshot?.IsPlaying!=true,$"song: with its page closed, nothing is left playing ({player.CurrentSnapshot?.Title}, {player.CurrentSnapshot?.SourceAppId})");

        // The timer, by the same way the dictation takes when it ends.
        var countdown=(ScoutTimer)Get(window,"countdown")!;countdown.Clear();
        Call(window,"HideNotice");box.Text="pon un temporizador de cinco minutos";
        await ((Task)Call(window,"ResolveVoiceIntentAsync",box.Text)!).WaitAsync(TimeSpan.FromSeconds(20));
        Check(countdown.Active&&countdown.Total==TimeSpan.FromMinutes(5)&&Said("Temporizador de 5 minutos, en marcha")&&box.Text.Length==0,"voice: a timer that is asked for starts, and it is said");
        countdown.Clear();

        // «Al» heard as «de» does not turn the order into a search.
        await Quiet();box.Text="Sube el volumen de setenta";
        await ((Task)Call(window,"ResolveVoiceIntentAsync",box.Text,null)!).WaitAsync(TimeSpan.FromSeconds(20));
        for(int wait=0;wait<200&&host.Visibility!=Visibility.Visible;wait++)await Task.Delay(50);
        if(now.VolumeAvailable){Check((await levels.RefreshAsync(false)).VolumePercent==70&&Said(UiText.Get(UiStrings.VoiceVolume,70)),"voice: the volume is set though a short word was misheard");await Undo(()=>levels.CurrentLevels.VolumePercent==now.VolumePercent);}
        else Check(Said(UiText.Get(UiStrings.VoiceNoVolume)),"voice: a misheard short word is still an order (this machine has no sound)");

        // Written or said, an order is answered the same way.
        async Task<bool> Write(string phrase){await Quiet();box.Text=phrase;return await window.TryWrittenOrder().WaitAsync(TimeSpan.FromSeconds(20));}
        await Say("pausa la música");string said=notice.Text;
        bool answered=await Write("pausa la música");
        Check(answered&&Said(said),$"voice: written, it answers the same as said (answered {answered}, said '{said}', written '{notice.Text}' {host.Visibility}, row '{(((ListBox)Get(window,"Results")!).SelectedItem as ResultItem)?.Title}')");
        string written=Theme();
        Check(await Write(written==dark?"pon el modo claro":"pon el modo oscuro")&&Theme()!=written&&undo.IsVisible,"voice: written, the theme changes and can be undone");
        await Undo(()=>Theme()==written);
        Check(!await Write("presupuesto 2026")&&box.Text=="presupuesto 2026","voice: written, a search stays as a search");

        // What dictation shows in the bar: the words while speaking, and the reason when there are none.
        async Task Hear(DictationState state,string text,string? code=null){Call(window,"OnDictationEvent",new DictationEvent(1,1,state,text,state is DictationState.Finalized or DictationState.Error,code));await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Background);}
        await Quiet();box.Clear();
        await Hear(DictationState.Listening,"");
        var hint=(TextBlock)Get(window,"Placeholder")!;
        Check(hint.Text==UiText.Get(UiStrings.VoiceListening)&&hint.IsVisible&&host.Visibility!=Visibility.Visible,"voice: the empty bar says it is listening, without a notice");
        await Hear(DictationState.Listening,"presupuesto");await Hear(DictationState.Listening,"presupuesto anual");
        await Hear(DictationState.Cancelled,"");Check(hint.Text==UiText.Get(UiStrings.SearchPlaceholder),"voice: afterwards the bar invites to search again");
        Check(box.Text=="presupuesto anual","voice: the words are written in the bar while speaking");
        await Quiet();box.Clear();
        await Hear(DictationState.Listening,"");await Hear(DictationState.Finalized,"",DictationController.NoAudio);
        Check(host.Visibility==Visibility.Visible&&notice.Text.Contains(UiText.Get(UiStrings.SettingsMicrophoneDefault))&&undo.IsVisible,"voice: a microphone without sound is said, with a button to try again");
        await Hear(DictationState.Listening,"");await Hear(DictationState.Finalized,"",DictationController.NoSpeech);
        Check(Said(UiText.Get(UiStrings.VoiceNoSpeech)),"voice: sound without words is said");
        await Hear(DictationState.Error,"","speech_runtime_unavailable");
        Check(Said(UiText.Get(UiStrings.VoiceErrorRuntimeUnavailable)),"voice: a missing engine is said");
        Call(window,"HideNotice");

        // The delicate ones: the question comes first and saying no leaves everything as it was.
        foreach(var phrase in new[]{"limpia el portapapeles","apaga la computadora","reinicia la computadora","suspende la computadora","cierra sesión","cierra Scout"})
        {
            var before=Application.Current.Windows.OfType<Window>().ToHashSet();int asked=0;bool cancelled=false;
            var watch=new DispatcherTimer(DispatcherPriority.Normal){Interval=TimeSpan.FromMilliseconds(100)};
            watch.Tick+=(_,_)=>{foreach(var dialog in Application.Current.Windows.OfType<MaterialWindow>().Where(one=>one.IsVisible&&one.Owner==window&&!before.Contains(one)).ToArray()){asked++;cancelled=true;dialog.Close();}};
            watch.Start();
            try{await Say(phrase);}finally{watch.Stop();}
            Check(asked==1&&cancelled&&host.Visibility!=Visibility.Visible&&window.IsVisible,$"voice: '{phrase}' asks, and with a no nothing happens");
        }
        // The checks that follow use the index with their own folders, and a window in sight keeps working on it.
        box.Clear();window.Hide();
    }
}
