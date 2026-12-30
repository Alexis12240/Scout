using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

/// <summary>What no rule knows, understood by what it seems to ask for. Written, it is the first row, with the files below;
/// dictated, it is the question of the capsule. Nothing is done until the person says so.</summary>
public partial class MainWindow
{
    /// <summary>The numbers of the examples were made with this model; with another one they would mean nothing.</summary>
    const string MeaningModel="embeddinggemma-2-Q8_0.gguf";
    static readonly TimeSpan WritingPause=TimeSpan.FromMilliseconds(250),MeaningLimit=TimeSpan.FromMilliseconds(600);
    MeantOrder? meantOrders;
    /// <summary>What the model of meaning answered about a sentence, or that it is being asked.</summary>
    (string Text,GuessedIntent? Guess)? meaningSays;
    /// <summary>The checks put another one in its place.</summary>
    internal Func<string,CancellationToken,Task<float[]?>>? MeaningOf;

    MeantOrder Meant=>meantOrders??=new(CanDo);

    /// <summary>The rows of what was meant, when no rule knows it. While it is not certain, the model of meaning is asked and the search is drawn again if it is.</summary>
    IReadOnlyList<ResultItem> CreateMeantItems(string text)
    {
        // Its table is read with the first letter, long before there are enough words.
        if(!IntentGuess.Ready){if(text.Length>0)Task.Run(()=>IntentGuess.Default).Observe("order-examples");return [];}
        if(mode!=SearchModes.All||!MeantOrder.Worth(text,said:false)||RuleKnows(text))return [];
        var guess=IntentGuess.Default.Of(text);
        if(!MeantOrder.Certain(guess,said:false))
        {
            if(meaningSays is not {} says||says.Text!=text){AskMeaning(text).Observe("order-meaning");return [];}
            guess=says.Guess;
            if(!MeantOrder.Certain(guess,said:true))return [];
        }
        if(guess is null||Meant.Of(text,guess) is not {} order)return [];
        if(CreateWidgetOrderItem(order,guessed:true) is {} known)return [known];
        if(CreateCountdownItem(order) is {} countdownRow)return [countdownRow];
        if(MusicOrder.Parse(order) is not null)return AskedSong(order) is {Page:not null}?CreateSongItems(order):[];
        if(OrderPlan.Rule(order) is {Action:VoiceActionKind.OpenApp} opens&&VoiceOrders.Application(opens.Target,apps) is {} application)return [new ResultItem(application,ResultGroups.Applications)];
        return CreateWidgetOrderItem(WidgetOrders.Command(new(WidgetOrder.Plan,Value:OrderPlan.Write(new([order],null))),false),guessed:true) is {} step?[step]:[];
    }

    /// <summary>Another part of the search already answers it.</summary>
    bool RuleKnows(string text)=>levelQuery is not null||LauncherQueryPlan.Resolve(text,SearchModes.All) is {AssistantIntent:not null} or {SettingsQuery:true} or {LocalUtility:true} or {Filter.HasFilters:true}||ScoutActions.Intent(text) is not null;

    async Task AskMeaning(string text)
    {
        if(!MeaningReady)return;
        meaningSays=(text,null);
        await Task.Delay(WritingPause);
        if(exiting||QueryBox.Text.Trim()!=text)return;
        var guess=await ByMeaning(text);
        if(exiting||QueryBox.Text.Trim()!=text||!MeantOrder.Certain(guess,said:true)||guess!.What==IntentGuess.File)return;
        meaningSays=(text,guess);
        await RefreshResults(background:true);
    }

    /// <summary>Only the one that is already running: starting it takes seconds, and nobody waits for a guess.</summary>
    bool MeaningReady=>MeaningOf is not null||settings.SemanticEnabled&&semanticWorker is {Options:{Native:true,NativeModelPath:var model}}&&(string.IsNullOrWhiteSpace(model)||string.Equals(Path.GetFileName(model),MeaningModel,StringComparison.OrdinalIgnoreCase));

    async Task<GuessedIntent?> ByMeaning(string text)
    {
        try
        {
            using var limit=new CancellationTokenSource(MeaningLimit);
            return await (MeaningOf??EmbedVoiceIntentTextAsync)(text,limit.Token) is {} vector?IntentGuess.Default.Of(text,vector):null;
        }
        catch(OperationCanceledException){return null;}
    }

    /// <summary>What was dictated and no rule knows, to be asked back.</summary>
    async Task<(string Said,string Order)?> Understood(VoiceIntentResult intent)
    {
        if(!Unknown(intent)||SaidNow is not {Length:>0} said||!MeantOrder.Worth(said,said:true))return null;
        if(!IntentGuess.Ready)await Task.Run(()=>IntentGuess.Default);
        var guess=IntentGuess.Default.Of(said);
        if(!MeantOrder.Certain(guess,said:true)&&MeaningReady)guess=await ByMeaning(said);
        if(exiting||!MeantOrder.Certain(guess,said:true)||SaidNow!=said)return null;
        return Meant.Of(said,guess!) is {} order?(said,order):null;
    }
}
