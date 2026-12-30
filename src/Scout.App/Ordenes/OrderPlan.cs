using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Scout.Core;
namespace Scout;

/// <summary>Several orders in one sentence, and orders for later: «pon pausa y abre Word», «baja el volumen al 20 en media hora».
/// Only when each part is an order by itself; otherwise the sentence is what it was before. No WPF, so it can be checked anywhere.</summary>
/// <param name="installed">Whether an application with that name can be opened.</param>
/// <param name="mode">Whether it is one of the modes of the user; null where one cannot go inside another.</param>
internal sealed partial class OrderPlan(Func<string,bool> installed,Func<string,bool>? mode=null)
{
    /// <param name="Steps">One after another, as they were said.</param>
    /// <param name="At">In the time of this computer; null for now.</param>
    internal sealed record Asked(IReadOnlyList<string> Steps,DateTime? At);

    internal const int Most=5,Longest=200;
    const RegexOptions Loose=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
    [GeneratedRegex(@"[\s,;]+(?:y\s+)?(?:luego|despu[eé]s|entonces|adem[aá]s|tambi[eé]n)\s+|[\s,;]+(?:and then|then|and|y|e)\s+|\s*[,;]\s*",Loose)]
    private static partial Regex Joins();
    [GeneratedRegex(@"^[\s¿¡]*(?:(?:oye|hey|ok|scout|por favor|porfa|please|puedes|podr[ií]as|quiero que|can you)[\s,¿¡]+)+|(?:[\s,]+(?:por favor|porfa|please|gracias))?[\s.!?]*$",Loose)]
    private static partial Regex Manners();
    [GeneratedRegex(@"\s+(?:en|on)\s+(?:spotify|apple music|you ?tube music)$",Loose)]
    private static partial Regex Page();
    /// <summary>«Abre Word y Excel», «baja el volumen y el brillo»: the second one goes with the same verb.</summary>
    [GeneratedRegex(@"^(?:abre|cierra|sube|baja|activa|desactiva|enciende|prende|apaga|quita|open|close)(?=\s)",Loose)]
    private static partial Regex Shared();
    [GeneratedRegex(@"^(?:abre(?:me)?|abrir|muestra(?:me)?|ve a|open|show(?: me)?|go to)\s",Loose)]
    private static partial Regex Opens();

    /// <summary>These take everything that follows as their own words.</summary>
    static bool TakesAll(WidgetOrders.Asked one)=>one.Order is WidgetOrder.Note or WidgetOrder.Remind or WidgetOrder.RemindWhen or WidgetOrder.Web or WidgetOrder.NewFolder or WidgetOrder.Answer;

    /// <summary>Null for one order alone and for now, and for what is not an order.</summary>
    internal Asked? Parse(string text,DateTime now)
    {
        if(text.Length is 0 or >Longest)return null;
        string said=Manners().Replace(text,"");
        if(!said.Contains(' ')||WidgetOrders.Parse(said,now) is {} whole&&(TakesAll(whole)||whole.Order is WidgetOrder.TurnOffLater or WidgetOrder.Seek)||TimerText.Ordered(said) is not null)return null;
        if(ReminderText.Moment(said,now) is {} moment)
        {
            // At the beginning it is for everything; at the end, for what it follows.
            var rest=moment.First||!Joins().IsMatch(moment.Order)?Steps(moment.Order):null;
            if(rest is not null&&rest.All(CanWait))return new(rest,moment.At);
        }
        // «Pon a Shakira a las 7 en Spotify»
        else if(Page().Match(said) is {Success:true} page&&ReminderText.Moment(said[..page.Index],now) is {} before&&before.Order+page.Value is var song&&Known(song)&&CanWait(song))
            return new([song],before.At);
        return Steps(said) is {Count:>1} several?new(several,null):null;
    }

    /// <summary>The orders in a sentence, one or several; null when some part is none.</summary>
    internal IReadOnlyList<string>? Steps(string said)
    {
        var steps=new List<string>();
        if(!Split(said.Trim(' ',',','.',';'),steps,null))return null;
        for(int step=1;step<steps.Count;step++)
            if(Subject(steps[step-1]) is {} named&&WidgetOrders.About(steps[step],named) is {} clear)steps[step]=clear;
        return steps;
    }

    /// <summary>The application an order was about: «ponlo a la derecha», after it, is that one.</summary>
    static string? Subject(string step)=>WidgetOrders.Parse(step) switch
    {
        {Order:WidgetOrder.Arrange} placed=>WidgetOrders.Arranged(placed).Named,
        {Order:WidgetOrder.Switch,Value:{} gone}=>gone,
        {Order:WidgetOrder.Page,Page:{} page}=>page.Title,
        null when Rule(step) is {Action:VoiceActionKind.OpenApp,Target:{} opened}=>opened,
        _=>null
    };

    bool Split(string said,List<string> steps,string? verb)
    {
        if(steps.Count==Most||said.Length==0)return false;
        string? own=Known(said)?said:verb is not null&&said.Split(' ').Length<=5&&Known(verb+" "+said)?verb+" "+said:null;
        // Its words may have an «y» of their own.
        if(own is not null&&WidgetOrders.Parse(own) is {} free&&TakesAll(free)){steps.Add(own);return true;}
        foreach(Match join in Joins().Matches(said))
        {
            string first=said[..join.Index].Trim();
            string? one=first.Length==0?null:Known(first)?first:verb is not null&&Known(verb+" "+first)?verb+" "+first:null;
            if(one is null)continue;
            int before=steps.Count;
            steps.Add(one);
            if(Split(said[(join.Index+join.Length)..].Trim(),steps,Shared().Match(one) is {Success:true} shared?shared.Value:null))return true;
            steps.RemoveRange(before,steps.Count-before);
        }
        if(own is null)return false;
        steps.Add(own);
        return true;
    }

    /// <summary>The first part that is not an order, to say it.</summary>
    internal string Unknown(string said)=>Joins().Split(said).Select(part=>part.Trim()).FirstOrDefault(part=>part.Length>0&&!Known(part))??said;

    /// <summary>An order that Scout can carry out as it is.</summary>
    internal bool Known(string text)
    {
        if(text.Length<3)return false;
        if(mode?.Invoke(text)==true)return true;
        if(WidgetOrders.Parse(text) is {Whole:true} one)
            return one.Order switch
            {
                // A name alone may be anything: «Shakira y Spotify».
                WidgetOrder.Page=>Opens().IsMatch(text),
                WidgetOrder.Switch or WidgetOrder.Close=>WidgetOrders.NamesApplication(text) is not null,
                WidgetOrder.Arrange=>WidgetOrders.NamesApplication(text) is not null||WidgetOrders.Arranged(one) is var (how,named)&&how is not ("maximize" or "minimize")&&(how is not ("left" or "right" or "other")||installed(named)),
                WidgetOrder.Web=>GeneralQuestion.Of(text) is null,
                WidgetOrder.Answer or WidgetOrder.RemindWhen=>false,
                _=>true
            };
        return TimerText.Ordered(text) is not null||MusicOrder.Parse(text) is {Plays:true}
            ||Rule(text) is {} order&&VoiceOrders.Outcome(order) is VoiceOutcome.Run or VoiceOutcome.Ask&&(order.Action!=VoiceActionKind.OpenApp||installed(order.Target!));
    }

    /// <summary>What empties, closes or turns off is asked first, and later there may be nobody to answer.</summary>
    bool CanWait(string text)
        =>mode?.Invoke(text)==true||(WidgetOrders.Parse(text) is {} one?!WidgetOrders.Delicate(one)&&one.Order is not (WidgetOrder.Remind or WidgetOrder.RemindWhen or WidgetOrder.TurnOffLater):TimerText.Ordered(text) is not null||MusicOrder.Parse(text) is not null||Rule(text) is {} order&&VoiceOrders.Outcome(order)==VoiceOutcome.Run);

    static readonly VoiceIntentEngine Rules=new();
    /// <summary>With the exact rules only, which answer at once.</summary>
    internal static VoiceIntentResult? Rule(string text)
        =>Rules.ResolveAsync(DictationText.ForSearch(text)) is {IsCompletedSuccessfully:true,Result:{Level:VoiceIntentLevel.Rule} order}?order:null;

    /// <summary>«En un minuto» comes back in the order of a row, with the words.</summary>
    internal static string Write(Asked plan)=>(plan.At is {} at?at.ToUniversalTime().Ticks:0)+"|"+string.Join('\n',plan.Steps);
    internal static Asked? Read(string? value)
        =>value?.IndexOf('|') is >0 and var bar&&long.TryParse(value.AsSpan(0,bar),out long ticks)?new(value[(bar+1)..].Split('\n'),ticks==0?null:new DateTime(ticks,DateTimeKind.Utc).ToLocalTime()):null;
}
