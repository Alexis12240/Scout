using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Scout.Core;
namespace Scout;

/// <summary>Several orders in one sentence, orders for later and what follows from the last one. Each part runs like the order alone:
/// what they say is gathered in one notice, and it names the part that could not be done.</summary>
public partial class MainWindow
{
    /// <summary>For how long «más» or «mejor a las 9» still speak of the last order.</summary>
    static readonly TimeSpan Follows=TimeSpan.FromMinutes(5);
    static bool Recent(DateTime at)=>DateTime.UtcNow-at<Follows;

    OrderPlan? plans,modePlans;
    bool Opens(string name)=>VoiceOrders.Application(name,apps) is not null;
    OrderPlan Plans=>plans??=new(Opens,text=>OrderModes.Find(text,settings.Modes) is not null);
    /// <summary>What a mode does cannot be another mode: it could be itself.</summary>
    OrderPlan ModePlans=>modePlans??=new(Opens);

    (DateTime At,Func<Task> Run)? lastOrder;
    (DateTime At,Action Run)? lastUndo;
    (DateTime At,Reminder One)? lastReminder;
    /// <param name="Asked">«Baja» was said, so «más» is more of that.</param>
    (DateTime At,bool Light,bool Down,bool Asked)? lastLevel;

    /// <summary>Null for one order alone, which goes on by its own way.</summary>
    WidgetOrders.Asked? AskedPlan(string text)
    {
        // Its name was chosen by the user: it goes before anything else.
        if(OrderModes.Find(text,settings.Modes) is {} mode)return new(WidgetOrder.Mode,Value:mode.Name);
        if(Plans.Parse(text,DateTime.Now) is {} plan)return new(WidgetOrder.Plan,Value:OrderPlan.Write(plan));
        if(OrderFollow.Of(text) is not {} way)return null;
        bool possible=way switch
        {
            Following.More or Following.Less=>lastLevel is {} level&&Recent(level.At),
            Following.Again=>lastOrder is {} order&&Recent(order.At)||lastLevel is {} again&&Recent(again.At),
            Following.Undo=>lastUndo is {} undo&&Recent(undo.At),
            Following.Say or Following.Add=>lastReminder is {} one&&Recent(one.At)&&one.One.Does is null&&Kept(one.One),
            _=>MovedTo(text) is not null
        };
        return possible?new(WidgetOrder.Follow,Value:way+"|"+text):null;
    }

    bool Kept(Reminder one)
    {
        try{return assistant.Reminders.Contains(one);}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){return false;}
    }

    /// <summary>The reminder that was just set, at the new time; null when there is none or it has already passed.</summary>
    Reminder? MovedTo(string text)
    {
        if(lastReminder is not {} last||!Recent(last.At)||!Kept(last.One))return null;
        return OrderFollow.To(text,last.One.At.ToLocalTime(),DateTime.Now) is {} at&&at>DateTime.Now?last.One with{At=at.ToUniversalTime()}:null;
    }

    static (Following Way,string Text)? Follow(WidgetOrders.Asked asked)
        =>asked.Value?.IndexOf('|') is >0 and var bar&&Enum.TryParse<Following>(asked.Value[..bar],out var way)?(way,asked.Value[(bar+1)..]):null;

    static string Sentence(string text)=>text.Length==0?text:char.ToUpper(text[0],Words)+text[1..];
    static string Sentence(IEnumerable<string> steps)=>string.Join(" · ",steps.Select(Sentence));

    (string Title,string Detail,string Icon,bool Sure)? DescribePlan(WidgetOrders.Asked asked)
    {
        bool english=EnglishLevels;
        if(asked.Order==WidgetOrder.Plan)
        {
            if(OrderPlan.Read(asked.Value) is not {} plan)return null;
            return (Sentence(plan.Steps),plan.At is {} at?ReminderWords.When(at,DateTime.Now,Words)+(english?" · Also with Scout closed":" · También con Scout cerrado"):english?"One after another":"Una cosa detrás de otra",plan.At is null?"ListMaterialIcon":"TimerMaterialIcon",true);
        }
        if(asked.Order==WidgetOrder.Mode)
        {
            if(OrderModes.Find(asked.Value!,settings.Modes) is not {} mode)return null;
            return OrderModes.Steps(mode,ModePlans) is {} steps?(mode.Name,Sentence(steps),UiIcons.PreferredKey("SparklesGlassIcon"),true)
                :(mode.Name,UiText.Get(UiStrings.ModeNotUnderstood,ModePlans.Unknown(OrderModes.Lines(mode.Does))),UiIcons.PreferredKey("SparklesGlassIcon"),true);
        }
        if(Follow(asked) is not {} follow)return null;
        string level=lastLevel is {Light:true}?english?"brightness":"brillo":english?"volume":"volumen";
        return follow.Way switch
        {
            Following.More when lastLevel is {Down:true,Asked:true}=>((english?"A little less ":"Bajar otro poco el ")+level,english?"Like the last time":"Como la última vez","SlidersMaterialIcon",true),
            Following.More=>((english?"A little more ":"Subir otro poco el ")+level,english?"After the last change":"Después del último cambio","SlidersMaterialIcon",true),
            Following.Less=>((english?"A little less ":"Bajar un poco el ")+level,english?"After the last change":"Después del último cambio","SlidersMaterialIcon",true),
            Following.Again=>(english?"Do it again":"Hacerlo otra vez",english?"The last order":"Lo último que pediste","RefreshMaterialIcon",true),
            Following.Undo=>(english?"Undo the last thing":"Deshacer lo último",english?"What Scout just did":"Lo que Scout acaba de hacer","RefreshMaterialIcon",true),
            Following.Say or Following.Add=>lastReminder is {} said?((english?"Remind me: ":"Recordarme: ")+OrderFollow.What(follow.Text,said.One.What),At(said.One),"BellMaterialIcon",true):null,
            _=>MovedTo(follow.Text) is {} moved?((english?"Change it to: ":"Cambiarlo a: ")+At(moved),ReminderWords.Name(moved,english),"BellMaterialIcon",true):null
        };
    }

    async Task RunPlanOrder(WidgetOrders.Asked asked)
    {
        if(asked.Order==WidgetOrder.Plan)
        {
            if(OrderPlan.Read(asked.Value) is not {} plan)return;
            if(plan.At is {} at)KeepForLater(plan.Steps,at);else await RunSteps(plan.Steps);
            return;
        }
        if(asked.Order==WidgetOrder.Mode){if(OrderModes.Find(asked.Value!,settings.Modes) is {} mode)await RunMode(mode);return;}
        if(Follow(asked) is not {} follow)return;
        switch(follow.Way)
        {
            case Following.More when lastLevel is {} level:await StepLevel(level.Light,level is {Down:true,Asked:true},asked:level.Asked&&level.Down);return;
            case Following.Less when lastLevel is {} level:await StepLevel(level.Light,down:true,asked:false);return;
            case Following.Again when lastLevel is {} level&&(lastOrder is not {} other||other.At<=level.At):await StepLevel(level.Light,level.Down,level.Asked);return;
            case Following.Again when lastOrder is {} order:await order.Run();return;
            case Following.Undo when lastUndo is {} undo:
                lastUndo=null;
                QueryBox.Clear();HideNotice();
                Notify(EnglishLevels?"Undone":"Deshecho"); // Before: what cannot be undone says so afterwards.
                undo.Run();
                return;
            case Following.Move when lastReminder is {} last&&MovedTo(follow.Text) is {} moved:
                Exchange(last.One,moved);
                return;
            case Following.Say or Following.Add when lastReminder is {} named:
                Exchange(named.One,named.One with{What=OrderFollow.What(follow.Text,named.One.What)});
                return;
        }
    }

    async Task RunMode(OrderMode mode)
    {
        if(OrderModes.Steps(mode,ModePlans) is {} steps){await RunSteps(steps);return;}
        // Written before an application was removed, or half written: nothing is done by halves.
        QueryBox.Clear();
        NotifyFailure(mode.Name+": "+UiText.Get(UiStrings.ModeNotUnderstood,ModePlans.Unknown(OrderModes.Lines(mode.Does))));
    }

    async Task StepLevel(bool light,bool down,bool asked)
    {
        await RunVoiceOrder(new(light?VoiceActionKind.SetBrightness:VoiceActionKind.SetVolume,null,down?"-10":"+10",1,VoiceIntentLevel.Rule,false));
        if(lastLevel is {} level)lastLevel=level with{Asked=asked};
    }

    // --- For later

    void KeepForLater(IReadOnlyList<string> steps,DateTime at)
    {
        var one=new Reminder(at.ToUniversalTime(),Sentence(steps),false,string.Join('\n',steps));
        if(!assistant.Add(one)){NotifyFailure(EnglishLevels?"There are too many reminders. Remove some in the widgets.":"Ya hay demasiados recordatorios. Quita alguno en los widgets.");return;}
        lastReminder=(DateTime.UtcNow,one);
        QueryBox.Clear();
        NotifyDone((EnglishLevels?"I will do it: ":"Lo hago: ")+char.ToLower(At(one)[0],Words)+At(one)[1..]+" · "+one.What,()=>Change(()=>assistant.Remove([one])));
    }

    /// <summary>Its time has come. Late, because Scout was closed or the computer asleep, it is offered and not done: nobody expects it any more.</summary>
    void DoKept(Reminder due,bool late)
    {
        var steps=due.Does!.Split('\n');
        void Go(string origin,Reminder? now){Change(()=>assistant.Answer(due));RunSteps(steps,now).Observe(origin);}
        if(!late){Go("plan-due",due);return;}
        // Like a reminder: nothing holds it back, and it is kept until it is answered.
        if(reminderSaid is null)ownNotice?.Leave();
        ownNotices.Add(new(new("BellGlyph",due.What,(EnglishLevels?"It was for: ":"Era para: ")+At(due),EnglishLevels?"Do it":"Hacerlo",Stays:true),()=>Go("plan-late",null),DateTime.UtcNow,Waits:false,For:due));
    }

    // --- One after another

    /// <summary>What the steps say, while they run.</summary>
    List<(string Text,NoticeKind Kind,Action? Act)>? stepsSay;

    /// <summary>Keeps for the end what a step says. False when no steps are running.</summary>
    bool GatherNotice(string message,NoticeKind kind,Action? action)
    {
        if(kind==NoticeKind.Done&&stepsSay is null)lastUndo=action is null?null:(DateTime.UtcNow,action);
        if(stepsSay is null)return false;
        stepsSay.Add((message,kind,action));
        return true;
    }

    async Task RunSteps(IReadOnlyList<string> steps,Reminder? due=null)
    {
        // Another one that is still going ends first.
        for(int wait=0;stepsSay is not null&&wait<100;wait++)await Task.Delay(100);
        if(exiting||stepsSay is not null)return;
        var said=stepsSay=[];
        var failed=new List<string>();
        bool mine=Talking;
        if(mine)answeringTalk=true;
        try
        {
            foreach(string step in steps)
            {
                int before=said.Count;
                bool done;
                try{done=await DoStep(step);}
                catch(Exception error){FailureLog.RecordTolerated(error,"plan-step");done=false;}
                if(exiting)return;
                if(!done||said.Skip(before).Any(one=>one.Kind==NoticeKind.Failed))failed.Add(step);
            }
        }
        finally{stepsSay=null;if(mine)answeringTalk=false;}
        lastOrder=(DateTime.UtcNow,()=>RunSteps(steps));
        string what=string.Join(" · ",said.Where(one=>one.Kind!=NoticeKind.Failed).Select(one=>one.Text).Distinct());
        Action[] back=[..said.Where(one=>one is {Kind:NoticeKind.Done,Act:not null}).Select(one=>one.Act!).Reverse()];
        Action? undo=back.Length==0?null:()=>{foreach(var one in back)one();};
        if(failed.Count>0)
        {
            string not=(EnglishLevels?"I couldn't do: ":"No pude hacer: ")+string.Join(", ",failed.Select(Quoted));
            string why=said.Find(one=>one.Kind==NoticeKind.Failed).Text??"";
            if(due is not null&&!IsVisible)Say(new("WarningGlyph",not,why.Length>0?why:At(due),EnglishLevels?"Try again":"Reintentar",Stays:true),()=>RunSteps(failed).Observe("plan-again"));
            else{if(!IsVisible&&!Talking)ShowScout();NotifyFailure(not+(why.Length>0?". "+why:"")+(what.Length>0?" · "+what:""),()=>RunSteps(failed).Observe("plan-again"));}
            return;
        }
        if(due is not null&&!IsVisible)Say(new("CheckGlyph",due.What,(EnglishLevels?"You asked for it at ":"Lo pediste para las ")+due.At.ToLocalTime().ToString("t",Words),undo is null?EnglishLevels?"OK":"Entendido":UiText.Get(UiStrings.PageUndo)),undo??(()=>{}));
        else if(what.Length>0)NotifyDone(what,undo);
        if(mine&&!talkAnswered)talk?.Leave();
    }

    /// <summary>One order alone, by the same way as when it is said. False when it cannot be done now.</summary>
    async Task<bool> DoStep(string text)
    {
        if(OrderModes.Find(text,settings.Modes) is {} mode)
        {
            if(OrderModes.Steps(mode,ModePlans) is not {} steps)return false;
            bool all=true;
            foreach(string step in steps)all&=await DoOne(step);
            return all;
        }
        return await DoOne(text);
    }

    async Task<bool> DoOne(string text)
    {
        if(AskedOne(text) is {Whole:true} asked&&(asked.Page is not {} page||PageOn(page))){await RunWidgetOrder(asked);return true;}
        if(TryTimerOrder(text)||TrySongOrder(text))return true;
        if(OrderPlan.Rule(text) is not {} order||VoiceOrders.Outcome(order) is not (VoiceOutcome.Run or VoiceOutcome.Ask))return false;
        if(order.Action==VoiceActionKind.OpenApp&&VoiceOrders.Application(order.Target,apps) is null)return false;
        await RunVoiceOrder(order);
        return true;
    }
}
