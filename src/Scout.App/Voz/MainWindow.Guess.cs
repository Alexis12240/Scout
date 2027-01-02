using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

/// <summary>What was dictated is no order but sounds like one: the capsule asks, «¿Maximizar Google Chrome?», instead of searching.
/// It is answered with its buttons or by voice. What is written is always searched.</summary>
public partial class MainWindow
{
    static readonly TimeSpan GuessWithin=TimeSpan.FromSeconds(20);
    OrderGuess? guesses;
    /// <summary>The question that has no answer yet.</summary>
    (DateTime At,string Said,string Order)? guessAsked;

    bool Unknown(VoiceIntentResult intent)=>VoiceOrders.Outcome(intent)==VoiceOutcome.Leave||intent.Action==VoiceActionKind.OpenApp&&VoiceOrders.Application(intent.Target,apps) is null;
    string? SaidNow=>Talking?talkOrder:QueryBox.Text.Trim();

    /// <summary>Null when it was understood, or when nothing sounds like it.</summary>
    (string Said,string Order)? Guessed(VoiceIntentResult intent)
    {
        if(!Unknown(intent)||SaidNow is not {Length:>0} said)return null;
        guesses??=new(CanDo);
        string[] names=[..apps.Select(app=>app.Title),..Native.AppWindows().Select(window=>RunningApps.TryReadExecutablePath(window.ProcessId)).OfType<string>().Select(ProgramName),..WebWidgetCatalog.ResolveEnabled(settings.EnabledWebWidgets).Select(page=>page.Title)];
        return guesses.Of(said,names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray()) is {} order?(said,order):null;
    }

    /// <summary>An order, or a command by its name, that can be done now.</summary>
    bool CanDo(string text)=>WidgetOrders.Of(text) is not null?AskedWidget(text) is not null:Plans.Known(text)&&(WidgetOrders.Parse(text) is null||AskedWidget(text) is not null);

    string GuessTitle(string order)=>WidgetOrders.Of(order)?.Order==WidgetOrder.Command&&CreateWidgetOrderItem(order)?.Title is {} place&&!place.Contains(' ')?(EnglishLevels?"Open ":"Abrir ")+place:CreateWidgetOrderItem(order)?.Title??OrderGuess.Asked(order);

    void AskGuess(string said,string order)
    {
        bool english=EnglishLevels,listens=CanHearMore;
        // With the bar out, the question takes its place.
        if(IsVisible)Hide();
        var capsule=OpenTalk();
        talkAnswered=true;talkTurn++;talkOrder=null;
        guessAsked=(DateTime.UtcNow,said,order);
        string title=GuessTitle(order);
        capsule.Ask(english?title+"?":"¿"+title+"?",english?"Do it":"Hacerlo",()=>DoGuess(order),english?"Search":"Buscarlo",()=>SearchGuess(said));
        capsule.Finished+=()=>
        {
            // Dismissed or left alone: the microphone does not stay open for an answer.
            if(guessAsked is null||!ReferenceEquals(talk??capsule,capsule))return;
            guessAsked=null;EndAnswer();
        };
        if(listens)HearGuess(capsule).Observe("guess-listen");
    }

    async Task HearGuess(TalkCapsule capsule)
    {
        for(int wait=0;IsDictationActive&&wait<40;wait++)await Task.Delay(50);
        if(exiting||guessAsked is null||IsDictationActive||capsule.Leaving||IsVisible)return;
        hotkeys.HoldEscape(true);
        try{await StartDictationAsync();}
        catch(Exception error){FailureLog.RecordTolerated(error,"guess-listen");hotkeys.HoldEscape(false);} // The buttons are still there.
    }

    void EndAnswer()
    {
        hotkeys.HoldEscape(false);
        if(IsDictationActive)CancelDictationSynchronously();
    }

    void DoGuess(string order)
    {
        guessAsked=null;
        talkOrder=order;
        EndAnswer();
        if(!Talking){ResolveVoiceIntentAsync(order,()=>true).Observe("guess-order");return;}
        talk!.Answer(GuessTitle(order),NoticeKind.Plain,null,null);
        AnswerTalk(order).Observe("guess-order");
    }

    void SearchGuess(string said)
    {
        guessAsked=null;
        talkOrder=said;
        EndAnswer();
        if(Talking){TalkToBar();return;}
        ShowScout();
        QueryBox.Text=said;QueryBox.CaretIndex=said.Length;QueryBox.Focus();
    }

    /// <summary>While the question is on the capsule it stays there, whatever the microphone says. False when the words go on as always.</summary>
    bool HearAnswer(DictationEvent evt)
    {
        switch(evt.State)
        {
            case DictationState.Listening:
                if(evt.Text.Length>0){dictationHeard=true;voiceSeen=true;wakeLastVoiceTick=lastWordsTick=Environment.TickCount64;}
                dictationPause=OrderGuess.Answer(evt.Text) is null?VoiceOrders.SearchPause:VoiceOrders.WholePause;
                return true;
            case DictationState.Finalized when string.IsNullOrWhiteSpace(evt.Text):
            case DictationState.Error:
                hotkeys.HoldEscape(false);
                return true;
            case DictationState.Idle:return true;
            case DictationState.Cancelled:
                guessAsked=null;hotkeys.HoldEscape(false);talk?.Leave();
                return true;
            default:return false;
        }
    }

    /// <summary>«Sí», «no» or «búscalo». Anything else is another order.</summary>
    bool TryGuessAnswer(string utterance)
    {
        if(guessAsked is not {} asked)return false;
        guessAsked=null;
        if(DateTime.UtcNow-asked.At>GuessWithin||OrderGuess.Answer(utterance) is not {} answer)return false;
        if(answer==GuessAnswer.Yes)DoGuess(asked.Order);
        else if(answer==GuessAnswer.Search)SearchGuess(asked.Said);
        else{QueryBox.Clear();talkAnswered=true;talk?.Leave();}
        return true;
    }
}
