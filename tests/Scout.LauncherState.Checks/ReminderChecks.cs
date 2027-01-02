using System.Globalization;
using Scout;

/// <summary>From what is said to when it rings: the ways of asking for it, those that come back, and phrases that arrive cut.</summary>
internal static class ReminderChecks
{
    // A Monday.
    static readonly DateTime Now=new(2026,12,28,15,40,0);
    static readonly CultureInfo Spanish=CultureInfo.GetCultureInfo("es-MX"),English=CultureInfo.GetCultureInfo("en-US");

    internal static void Run(Action<bool,string> check)
    {
        foreach(var (text,at,what) in new (string,string?,string)[]
        {
            // The day first and the hour at the end: it stayed for that same day.
            ("recuérdame que mañana tengo examen a las 9","12-29 09:00","Tengo examen"),("recuérdame que mañana a las 9 tengo examen","12-29 09:00","Tengo examen"),("recuérdame que a las 5 tengo junta","12-28 17:00","Tengo junta"),
            ("recuérdame que en 5 minutos tengo que tomar agua","12-28 15:45","Tengo que tomar agua"),("recuérdame el examen de mañana a las 9","12-29 09:00","El examen"),("recuérdame la junta de las 5","12-28 17:00","La junta"),
            ("recuérdame mañana ver el partido a las 5 en casa","12-29 17:00","Ver el partido en casa"),("recuérdame ver el partido a las 5 con Ana","12-28 17:00","Ver el partido con Ana"),("recuérdame llamar a las 5 a Juan","12-28 17:00","Llamar a Juan"),
            ("recuérdame llamar al doctor a las 5 y comprar pan","12-28 17:00","Llamar al doctor y comprar pan"),("recuérdame ver el partido a las 5 de la tarde de hoy","12-28 17:00","Ver el partido"),
            // Only the hour counted.
            ("recuérdame en 1 hora y 20 minutos salir","12-28 17:00","Salir"),("recuérdame en una hora y cuarto salir","12-28 16:55","Salir"),("recuérdame en hora y media salir","12-28 17:10","Salir"),("recuérdame en 2 horas 15 minutos salir","12-28 17:55","Salir"),
            ("recuérdame en un cuarto de hora salir","12-28 15:55","Salir"),("recuérdame en tres cuartos de hora salir","12-28 16:25","Salir"),("recuérdame en un par de horas salir","12-28 17:40","Salir"),("recuérdame salir en unos 10 minutos","12-28 15:50","Salir"),
            ("recuérdame en 2 minutos y medio salir","12-28 15:42","Salir"),("remind me to call mom in 1 hour and 20 minutes","12-28 17:00","Call mom"),
            ("recuérdame hacer la tarea mañana temprano","12-29 08:00","Hacer la tarea"),("recuérdame hacer la tarea la semana que viene","01-04 09:00","Hacer la tarea"),("recuérdame hacer la tarea el fin de semana","01-02 09:00","Hacer la tarea"),
            // Other ways of asking.
            ("hazme acordar a las 5 de llamar","12-28 17:00","Llamar"),("acuérdame a las 5 de llamar","12-28 17:00","Llamar"),("haz que me acuerde a las 5 de llamar","12-28 17:00","Llamar"),("no me dejes olvidar llamar a las 5","12-28 17:00","Llamar"),
            ("no dejes que se me olvide llamar mañana","12-29 09:00","Llamar"),("que no se me olvide llamar a las 5","12-28 17:00","Llamar"),("¿me podrías recordar a las 5 llamar?","12-28 17:00","Llamar"),("quiero que me recuerdes a las 5 llamar","12-28 17:00","Llamar"),
            ("necesito que me recuerdes llamar a las 5","12-28 17:00","Llamar"),("recuerda a las 5 llamar","12-28 17:00","Llamar"),("agéndame a las 5 llamar","12-28 17:00","Llamar"),("nuevo recordatorio a las 5 llamar","12-28 17:00","Llamar"),
            // As the dictation writes the pauses. A dot on its own made it fail.
            ("Recuérdame. . A las cinco. Llamar","12-28 17:00","Llamar"),("Recuérdame mañana a las ocho. Comprar leche","12-29 08:00","Comprar leche"),("Recuérdame que.. Tengo que pagar la renta",null,"Tengo que pagar la renta"),("Recuérdame en cinco minutos. Que llame a Juan.","12-28 15:45","Llame a Juan")
        })
        {
            var asked=ReminderText.Parse(text,Now);
            check(asked is {Alarm:false,Again:null}&&asked.At?.ToString("MM-dd HH:mm",CultureInfo.InvariantCulture)==at&&asked.What==what,$"asked: «{text}» ({asked})");
        }
        foreach(string text in new[]{"recordar contraseña","recuerda.txt","recuerda mañana","agenda del lunes","agenda telefónica","no me dejes solo","crear alarma.mp3","los lunes al sol","todos los días a las 8"})
            check(ReminderText.Parse(text,Now) is null,$"asked: «{text}» is another thing ({ReminderText.Parse(text,Now)})");

        Comes(check);
        Cut(check);
        Changes(check);
    }

    static void Comes(Action<bool,string> check)
    {
        foreach(var (text,at,what,again,alarm) in new (string,string,string,string,bool)[]
        {
            ("recuérdame todos los días a las 8 tomar la pastilla","12-29 08:00","Tomar la pastilla","todos los días",false),("recuérdame tomar la pastilla todos los días","12-29 09:00","Tomar la pastilla","todos los días",false),
            ("recuérdame todas las noches a las 10 tomar la pastilla","12-28 22:00","Tomar la pastilla","todos los días",false),("recuérdame cada lunes a las 9 sacar la basura","01-04 09:00","Sacar la basura","los lunes",false),
            ("recuérdame los lunes, miércoles y viernes a las 6 pm ir al gym","12-28 18:00","Ir al gym","los lunes, miércoles y viernes",false),("recuérdame ir al gym los martes a las 6 de la tarde","12-29 18:00","Ir al gym","los martes",false),
            ("recuérdame tomar la pastilla cada 8 horas","12-28 23:40","Tomar la pastilla","cada 8 horas",false),("recuérdame cada media hora pararme","12-28 16:10","Pararme","cada 30 minutos",false),("recuérdame cada hora tomar agua","12-28 16:40","Tomar agua","cada hora",false),
            ("recuérdame cada dos días regar las plantas","12-30 15:40","Regar las plantas","cada 2 días",false),("pon una alarma de lunes a viernes a las 7","12-29 07:00","","de lunes a viernes",true),("despiértame todos los días a las 7","12-29 07:00","","todos los días",true),
            ("pon una alarma los sábados y domingos a las 9","01-02 09:00","","los fines de semana",true),("remind me every monday at 9 am to take out the trash","01-04 09:00","Take out the trash","los lunes",false)
        })
        {
            var asked=ReminderText.Parse(text,Now);
            check(asked is {Again:not null}&&asked.At?.ToString("MM-dd HH:mm",CultureInfo.InvariantCulture)==at&&asked.What==what&&asked.Alarm==alarm&&asked.Again.Say(Spanish)==again,$"comes back: «{text}» ({asked}, {asked?.Again?.Say(Spanish)})");
            check(WidgetOrders.Parse(text,Now) is {Order:WidgetOrder.Remind} order&&WidgetOrders.Reminds(WidgetOrders.Of(WidgetOrders.Command(order,true))!) is {} kept&&kept.Again==asked!.Again&&kept.What==what&&kept.Alarm==alarm,$"comes back: the row keeps it: «{text}»");
        }
        check(ReminderText.Parse("pon una alarma todos los días",Now) is {At:null,Again:null},"comes back: an alarm needs its hour");
        check(new OrderPlan(_=>true).Parse("pon pausa todos los días a las 8",Now) is null,"comes back: an order is not left for every day by mistake");

        DateTime Utc(int day,int hour,int minute=0)=>new DateTime(2026,12,day,hour,minute,0,DateTimeKind.Local).ToUniversalTime();
        KeptThings? disk=null;
        AssistantList Open()=>new(()=>disk,next=>disk=next);
        var list=Open();
        Reminder pill=new(Utc(20,8),"Pastilla",false,null,new(127,0)),gym=new(Utc(21,18),"Gym",false,null,new(0b0001010,0)),water=new(Utc(20,8),"Agua",false,null,new(0,480));
        list.Add(pill);
        check(list.Due(Utc(20,8)) == pill&&list.Due(Utc(20,8,1)) is null,"every day: it is said once");
        list.Answer(pill,now:Utc(20,8,5));
        check(list.Reminders is [{} next]&&next==pill with{At=Utc(21,8)},"every day: answered, it waits for tomorrow");
        check(list.Due(Utc(21,8)) is {} second&&list.Due(Utc(22,7)) is null&&list.Due(Utc(22,8)) is {} third&&third.At==Utc(22,8)&&second!=third&&list.Reminders.Count==1,"every day: without an answer, it calls again the next day");
        check(Open().Due(Utc(25,9)) is {} late&&late.At==Utc(25,8),"every day: with the computer off for days, only the last one counts");
        list=Open();var ringing=list.Due(Utc(25,9))!;
        list.Answer(ringing,Utc(25,9,5),Utc(25,9));
        check(list.Reminders is [{Again:null} more,{Again:not null} after]&&more.At==Utc(25,9,5)&&after.At==Utc(26,8),"every day: five more minutes, and tomorrow all the same");
        check(gym.Again!.Next(gym.At,gym.At)==Utc(23,18)&&gym.Again.Next(gym.At,Utc(23,18))==Utc(28,18)&&gym.Again.Last(gym.At,Utc(27,12))==Utc(23,18),"some days: only those");
        check(water.Again!.Next(water.At,Utc(20,17))==Utc(21,0)&&water.Again.Last(water.At,Utc(21,1))==Utc(21,0),"every 8 hours: from the first one");
        check(ReminderWake.Hours([pill],null,Utc(20,8,1)).Next==Utc(21,8),"every day: unanswered and with Scout closed, Windows still waits for tomorrow");
        check(ReminderWords.When(pill,Utc(20,7).ToLocalTime(),Spanish).EndsWith(" · todos los días",StringComparison.Ordinal)&&gym.Again.Say(English)=="on Mondays and Wednesdays","every day: it says so");
        check(System.Text.Json.JsonSerializer.Deserialize<Reminder>("""{"At":"2026-12-28T21:00:00Z","What":"Doctor","Alarm":false,"Does":null}""") is {Again:null,What:"Doctor"}&&System.Text.Json.JsonSerializer.Deserialize<Reminder>(System.Text.Json.JsonSerializer.Serialize(gym))==gym,"every day: what was kept before is still read");
    }

    static void Cut(Action<bool,string> check)
    {
        foreach(string text in new[]{"recuérdame en cinco minutos","recuérdame a las ocho","Recuérdame en cinco minutos. Que","recuérdame a las 5 llamar a","Recuérdame mañana a las ocho comprar pan y..","recuérdame que","recuérdame que tengo"})
            check(text=="recuérdame que"||ReminderText.Unfinished(text,Now),$"cut: «{text}» waits for more");
        foreach(string text in new[]{"recuérdame en cinco minutos tomar agua","recuérdame a las 5 llamar a Ana","pon una alarma a las 7","pon pausa","busca fotos de"})
            check(!ReminderText.Unfinished(text,Now),$"cut: «{text}» is whole");
        foreach(var (said,what) in new (string,string?)[]{("que llame a Juan","Llame a Juan"),("Llamar al doctor.","Llamar al doctor"),("de comprar pan","Comprar pan"),("nada",null),("No.",null),("así déjalo",null),("...",null)})
            check(ReminderText.Rest(said)==what,$"cut: the rest, «{said}» ({ReminderText.Rest(said)})");
        check(WidgetOrders.Parse("recuérdame llamar al doctor a las 5",Now) is {Order:WidgetOrder.Remind}&&WidgetOrders.Parse("Recuérdame llamar al doctor mañana a las ocho",Now) is {Order:WidgetOrder.Remind},"cut: the hour in a second phrase completes it");
    }

    static void Changes(Action<bool,string> check)
    {
        check(OrderFollow.Of("que diga llamar a Ana")==Following.Say&&OrderFollow.What("Mejor que diga llamar a Ana.","Llamar a")=="Llamar a Ana","change: what it says");
        check(OrderFollow.Of("agrégale comprar pan")==Following.Add&&OrderFollow.What("agrégale comprar pan","Llamar a Ana")=="Llamar a Ana y comprar pan"&&OrderFollow.What("y también comprar pan","")=="Comprar pan","change: something more");
        check(OrderFollow.Of("mejor a las 9")==Following.Move&&OrderFollow.Of("mejor que mañana") is not Following.Say&&OrderFollow.Of("más")==Following.More,"change: the hour, as always");
        foreach(var culture in new[]{Spanish,English})
            foreach(var one in new Reminder[]{new(Now.AddHours(2).ToUniversalTime(),"Llamar a Ana",false),new(new DateTime(2026,12,29,8,30,0).ToUniversalTime(),"Pan",false),new(new DateTime(2027,1,15,1,0,0).ToUniversalTime(),"Junta",false),new(new DateTime(2026,12,29,7,0,0).ToUniversalTime(),"",true),
                new(new DateTime(2026,12,29,8,0,0).ToUniversalTime(),"Pastilla",false,null,new(127,0)),new(new DateTime(2026,12,30,18,0,0).ToUniversalTime(),"Gym",false,null,new(0b0101000,0))})
                check(ReminderText.Parse(ReminderWords.Phrase(one,Now,culture),Now) is {} back&&back.At?.ToUniversalTime()==one.At&&back.What==one.What&&back.Alarm==one.Alarm&&back.Again==one.Again,$"change: the words that set it again: «{ReminderWords.Phrase(one,Now,culture)}» ({ReminderText.Parse(ReminderWords.Phrase(one,Now,culture),Now)})");
        Reminder doctor=new(Now.AddHours(1),"Llamar al doctor",false),bread=new(Now.AddHours(3),"Comprar pan",false),alarm=new(new DateTime(2099,1,1,7,0,0),"",true);
        var list=new AssistantList(()=>new([doctor,bread,alarm],[]),_=>{});
        check(list.Of("reminder|comprar").Single()==bread&&list.Of("reminder|el doctor").Count==0&&list.Of("alarm|las 7").Single()==alarm&&list.Of("alarm|las 8").Count==0,"cancel: the one that is named");
        check(WidgetOrders.Parse("quita el recordatorio de las 5",Now) is {Order:WidgetOrder.RemindCancel,Value:"reminder|las 5"}&&WidgetOrders.Parse("cancela la alarma",Now) is {Value:"alarm"},"cancel: by its hour");
    }
}
