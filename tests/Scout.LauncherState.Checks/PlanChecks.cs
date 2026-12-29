using System;
using System.Linq;
using Scout.Core;
using Scout;

/// <summary>Several orders in one sentence, for later, and after another one.</summary>
internal static class PlanChecks
{
    static readonly DateTime Now=new(2026,12,29,20,22,30);
    static readonly string[] Apps=["word","excel","chrome","visual studio code"];
    static readonly OrderPlan Plan=new(name=>Apps.Contains(name.ToLowerInvariant()));

    /// <summary>The steps, joined with «|», and the minutes from now; 0 for now.</summary>
    static readonly (string Text,string Steps,double Minutes)[] Said=
    [
        ("pon pausa en un minuto","pon pausa",1),("Pon pausa en un minuto.","pon pausa",1),("en un minuto pon pausa","pon pausa",1),("oye scout, pon pausa dentro de 5 minutos por favor","pon pausa",5),("pausa la música en media hora","pausa la música",30),
        ("baja el volumen al 20 en media hora","baja el volumen al 20",30),("sube el brillo al 80 en 10 minutos","sube el brillo al 80",10),("silencia el micrófono en 5 minutos","silencia el micrófono",5),("quita el volumen en una hora","quita el volumen",60),
        ("pon a Shakira a las 9","pon a Shakira",37.5),("pon a Shakira en Spotify a las 9","pon a Shakira en Spotify",37.5),("pon a Shakira a las 9 en Spotify","pon a Shakira en Spotify",37.5),("a las 8:23 pon pausa","pon pausa",.5),("reproduce mis favoritos de Apple Music a las 10 de la noche","reproduce mis favoritos de Apple Music",97.5),
        ("abre Word a las 9","abre Word",37.5),("abre Word en 10 minutos","abre Word",10),("toma una captura en un minuto","toma una captura",1),("pause the music in 10 minutes","pause the music",10),("open Word in 5 minutes","open Word",5),("siguiente canción en 2 minutos","siguiente canción",2),
        ("en 10 minutos pon pausa y abre Word","pon pausa|abre Word",10),

        ("pon pausa y abre Word","pon pausa|abre Word",0),("Pon pausa, y abre Word.","pon pausa|abre Word",0),("baja el volumen y pon a Shakira","baja el volumen|pon a Shakira",0),("abre Word y Excel","abre Word|abre Excel",0),("abre Word, Excel y Chrome","abre Word|abre Excel|abre Chrome",0),
        ("abre Word y luego baja el volumen al 20","abre Word|baja el volumen al 20",0),("abre Word, baja el volumen al 20 y pon un temporizador de 25 minutos","abre Word|baja el volumen al 20|pon un temporizador de 25 minutos",0),("sube el volumen y el brillo","sube el volumen|sube el brillo",0),
        ("baja el brillo al 30 después silencia el micrófono","baja el brillo al 30|silencia el micrófono",0),("minimiza todo y abre Excel","minimiza todo|abre Excel",0),("pon pausa y recuérdame a las 9 llamar a mamá y papá","pon pausa|recuérdame a las 9 llamar a mamá y papá",0),
        ("open Word and pause the music","open Word|pause the music",0),("abre WhatsApp y Word","abre WhatsApp|abre Word",0),("cierra Word y abre Excel","cierra Word|abre Excel",0)
    ];
    static readonly string[] Others=
    [
        "pon pausa","abre Word","pon Rosas y espinas","reproduce Perdón y olvido en Spotify","pon a Shakira y a Juanes","busca tacos y pozole en YouTube","apunta comprar leche y abre Word","recuérdame a las 9 pon pausa y abre Word","contrato y factura","fotos de ayer","informe a las 9","reunión en 10 minutos",
        "apaga la computadora en 30 minutos","temporizador de 10 minutos","adelanta 30 segundos","vacía la papelera en 10 minutos","cierra Word en 10 minutos","reinicia la computadora a las 9","abre Photoshop y Word","crea una carpeta fotos y videos","cuánto es 5 y 3","abre Nadie a las 9","pon pausa mañana","word y excel","Spotify y Word"
    ];

    internal static void Run(Action<bool,string> check)
    {
        foreach(var (text,steps,minutes) in Said)
        {
            var asked=Plan.Parse(text,Now);
            check(asked is not null&&string.Equals(string.Join('|',asked.Steps),steps,StringComparison.OrdinalIgnoreCase)&&(minutes==0?asked.At is null:asked.At is {} at&&Math.Abs((at-Now).TotalMinutes-minutes)<.05),
                $"plan: «{text}» ({(asked is null?"nothing":string.Join('|',asked.Steps)+" "+asked.At)})");
            if(asked is not null)check(OrderPlan.Read(OrderPlan.Write(asked)) is {} back&&back.At==asked.At&&back.Steps.SequenceEqual(asked.Steps),$"plan: «{text}» comes back from its row");
        }
        // Enter would only set the level.
        foreach(var (text,_,_) in Said)check(Scout.Core.LevelQuery.Parse(text) is null,$"plan: «{text}» does not bring the slider");
        foreach(string text in Others)check(Plan.Parse(text,Now) is not {} other,$"plan: «{text}» is another thing ({(Plan.Parse(text,Now) is {} got?string.Join('|',got.Steps)+" "+got.At:"")})");

        foreach(var (text,way) in new (string,Following?)[]{("más",Following.More),("Otro poco.",Following.Again),("un poco más",Following.More),("menos",Following.Less),("un poquito menos",Following.Less),("otra vez",Following.Again),("de nuevo",Following.Again),("repítelo",Following.Again),("deshazlo",Following.Undo),("Deshacer",Following.Undo),
            ("mejor a las 9",Following.Move),("no, mejor a las 9 y media",Following.Move),("mejor mañana",Following.Move),("mejor en 10 minutos",Following.Move),("cámbialo a las 7",Following.Move),("make it 9 pm",Following.Move),("más fotos",null),("mejor amigo",null),("otra vez Shakira",null),("menos es más",null),("mejor",null)})
            check(OrderFollow.Of(text)==way,$"follow: «{text}» ({OrderFollow.Of(text)})");
        OrderMode[] modes=[new(){Name="Modo estudio",Does="abre Word, baja el volumen al 20 y pon un temporizador de 25 minutos"},new(){Name="Dormir",Does="pon pausa\nbaja el brillo al 20."},new(){Name="Vacío",Does=" "},new(){Name="Raro",Does="pon pausa y ordena mi vida"}];
        foreach(var (text,name) in new (string,string?)[]{("modo estudio","Modo estudio"),("Activa el modo estudio.","Modo estudio"),("pon modo estudio por favor","Modo estudio"),("dormir","Dormir"),("modo dormir","Dormir"),("oye scout, modo dormir","Dormir"),("estudio de mercado",null),("dormir bien",null),("vacío",null),("modo avión",null)})
            check(OrderModes.Find(text,modes)?.Name==name,$"mode: «{text}» ({OrderModes.Find(text,modes)?.Name})");
        check(OrderModes.Steps(modes[0],Plan) is ["abre Word","baja el volumen al 20","pon un temporizador de 25 minutos"]&&OrderModes.Steps(modes[1],Plan) is ["pon pausa","baja el brillo al 20"],"mode: what it does, in commas or in lines");
        check(OrderModes.Steps(modes[3],Plan) is null&&Plan.Unknown(OrderModes.Lines(modes[3].Does))=="ordena mi vida","mode: what is not an order is named");
        var withModes=new OrderPlan(_=>false,text=>OrderModes.Find(text,modes) is not null);
        check(withModes.Parse("modo dormir en 30 minutos",Now) is {Steps:["modo dormir"],At:not null}&&withModes.Parse("modo dormir y silencia el micrófono",Now) is {Steps:["modo dormir","silencia el micrófono"]},"mode: later, and with another order");
        foreach(string language in new[]{"es-MX","en-US"})foreach(var does in new[]{UiStrings.ModeStudyDoes,UiStrings.ModeSleepDoes})
            check(Plan.Steps(ScoutLocalization.Text(does,language)) is {Count:2},$"mode: the examples are understood ({language}, {ScoutLocalization.Text(does,language)})");
        var eight=new DateTime(2026,12,29,20,30,0);
        check(OrderFollow.To("mejor a las 9",eight,Now)==new DateTime(2026,12,29,21,0,0),"follow: moved to another hour");
        check(OrderFollow.To("mejor mañana",eight,Now)==eight.AddDays(1),"follow: moved to another day, at the same hour ("+OrderFollow.To("mejor mañana",eight,Now)+")");
        check(OrderFollow.To("mejor en 10 minutos",eight,Now)==Now.AddMinutes(10),"follow: moved from now");
        Wake(check);
    }

    /// <summary>What Windows is told, so it opens Scout when it is closed.</summary>
    static void Wake(Action<bool,string> check)
    {
        Reminder one=new(Now.AddHours(2),"Doctor",false),alarm=new(Now.AddHours(5),"",true),rang=new(Now.AddMinutes(-1),"Gas",false);
        check(ReminderWake.Hours([],null,Now)==(null,null),"closed: nothing to wait for");
        check(ReminderWake.Hours([alarm,rang,one],null,Now)==(one.At,alarm.At),"closed: the next one, and the next alarm apart; what already rang does not count");
        check(ReminderWake.Hours([one,alarm],Now.AddHours(1),Now)==(Now.AddHours(1),Now.AddHours(1)),"closed: the timer rings like an alarm");
        check(ReminderWake.Hours([one],Now.AddMinutes(-1),Now)==(one.At,null),"closed: a timer that ended is over");
        List<(DateTime?,DateTime?)> told=[];int failures=0;bool fails=false;
        var wake=new ReminderWake((next,other)=>{Thread.Sleep(30);lock(told)told.Add((next,other));if(fails)throw new InvalidOperationException();},_=>failures++);
        void Done()=>wake.Finish(TimeSpan.FromSeconds(10));
        wake.Update([one],null,Now);Done();wake.Update([one],null,Now);Done();
        check(told.Count==1&&told[0]==(one.At,null),"closed: Windows is told once");
        for(int i=0;i<20;i++)wake.Update([one with{At=Now.AddHours(3+i)}],null,Now);
        Done();
        check(told.Count<=4&&told[^1]==(Now.AddHours(22),null),"closed: of many changes in a row the last one stays ("+told.Count+")");
        wake.Update([],null,Now);Done();
        check(told[^1]==(null,null),"closed: and it is taken back when nothing is left");
        fails=true;int before=told.Count;
        wake.Update([one],null,Now);Done();wake.Update([one],null,Now);Done();wake.Update([alarm],null,Now);Done();
        check(told.Count==before+2&&failures==1,"closed: when Windows refuses it is said once, and only tried again with another hour");
        fails=false;wake.Update([one],null,Now);Done();
        check(told[^1]==(one.At,null),"closed: and it recovers");
    }
}
