using System.Globalization;
using Scout;

/// <summary>Reminders, days and hours, notes and what is looked for on the internet.</summary>
static class AssistantChecks
{
    // A Monday, a little after half past three in the afternoon.
    static readonly DateTime Now=new(2026,12,28,15,40,0);

    /// <summary>As it is written in Mexico, which changes with the version of Windows.</summary>
    static string Hour(int hour,int minute)=>new DateTime(2026,1,1,hour,minute,0).ToString("t",CultureInfo.GetCultureInfo("es-MX"));

    internal static void Run(Action<bool,string> check)
    {
        foreach(var (text,at,what,alarm) in new (string,string?,string,bool)[]
        {
            ("Recuérdame a las 5 llamar al doctor","2026-12-28 17:00","Llamar al doctor",false),("recuérdame llamar al doctor a las 5","2026-12-28 17:00","Llamar al doctor",false),
            ("Recuérdame a las cinco y media de la tarde que tengo que salir.","2026-12-28 17:30","Tengo que salir",false),("recuerdame mañana a las 9 pagar la luz","2026-12-29 09:00","Pagar la luz",false),
            ("Recuérdame pagar la luz mañana","2026-12-29 09:00","Pagar la luz",false),("recuérdame mañana por la tarde comprar pan","2026-12-29 16:00","Comprar pan",false),
            ("recuérdame el viernes a las 10 de la mañana la junta","2027-01-01 10:00","La junta",false),("recuérdame el 15 de enero a las 8 de la noche el cumpleaños de Ana","2027-01-15 20:00","El cumpleaños de Ana",false),
            ("recuérdame en 20 minutos sacar la ropa","2026-12-28 16:00","Sacar la ropa",false),("recuérdame en una hora y media sacar el pan","2026-12-28 17:10","Sacar el pan",false),
            ("recuérdame a las 3 llamar","2026-12-29 15:00","Llamar",false),("recuérdame esta noche sacar la basura","2026-12-28 20:00","Sacar la basura",false),
            ("recuérdame a las 17:45 el partido","2026-12-28 17:45","El partido",false),("recuérdame al mediodía comer","2026-12-29 12:00","Comer",false),
            ("recuérdame llamar a las 5 empresas",null,"Llamar a las 5 empresas",false),("Recuérdame comprar leche",null,"Comprar leche",false),
            ("oye scout, por favor recuérdame a las 6 apagar el horno","2026-12-28 18:00","Apagar el horno",false),("crea un recordatorio para mañana a las 7 pm de ir al cine","2026-12-29 19:00","Ir al cine",false),
            ("remind me to call mom at 6 pm","2026-12-28 18:00","Call mom",false),("remind me tomorrow at 9 to pay the rent","2026-12-29 09:00","Pay the rent",false),
            ("Pon una alarma a las 7","2026-12-28 19:00","",true),("pon una alarma a las 7 de la mañana","2026-12-29 07:00","",true),("pon una alarma para mañana a las 6 y media","2026-12-29 06:30","",true),
            ("despiértame a las 7","2026-12-29 07:00","",true),("Despiértame mañana a cuarto para las ocho","2026-12-29 07:45","",true),("alarma a las 6:15 am","2026-12-29 06:15","",true),("pon una alarma",null,"",true)
        })
        {
            var asked=ReminderText.Parse(text,Now);
            check(asked is not null&&asked.At==(at is null?null:DateTime.ParseExact(at,"yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture))&&asked.What==what&&asked.Alarm==alarm,$"reminder: «{text}» ({asked})");
        }
        // Said at 8:22 in the evening for one minute later, and it had stayed for the next morning.
        DateTime evening=new(2026,12,28,20,22,10);
        foreach(var (text,at,what) in new (string,string,string)[]
        {
            ("Recuérdame a las ocho veintitrés de poner pausa","2026-12-28 20:23:00","Poner pausa"),("recuérdame a las 8 23 poner pausa","2026-12-28 20:23:00","Poner pausa"),("recuérdame a las 8:23 poner pausa","2026-12-28 20:23:00","Poner pausa"),
            ("recuérdame a las ocho y veintitrés poner pausa","2026-12-28 20:23:00","Poner pausa"),("recuérdame poner pausa a las ocho veintitrés","2026-12-28 20:23:00","Poner pausa"),("recuérdame a las ocho cuarenta y siete de la noche llamar","2026-12-28 20:47:00","Llamar"),
            ("recuérdame a las nueve cero cinco ir por Ana","2026-12-28 21:05:00","Ir por Ana"),("recuérdame mañana a las ocho veintitrés de la mañana salir","2026-12-29 08:23:00","Salir"),
            ("recuérdame en un minuto poner pausa","2026-12-28 20:23:10","Poner pausa"),("recuérdame dentro de un minuto de poner pausa","2026-12-28 20:23:10","Poner pausa"),("recuérdame poner pausa en un minuto","2026-12-28 20:23:10","Poner pausa"),
            // It finishes being said within that very minute.
            ("recuérdame a las ocho veintidós poner pausa","2026-12-28 20:22:11","Poner pausa"),
            ("recuérdame a las 9 20 correos","2026-12-28 21:00:00","20 correos"),("recuérdame a las 9 tomar 2 pastillas","2026-12-28 21:00:00","Tomar 2 pastillas")
        })
            check(ReminderText.Parse(text,evening) is {At:{} on} said&&on==DateTime.ParseExact(at,"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture)&&said.What==what,$"reminder in the evening: «{text}» ({ReminderText.Parse(text,evening)})");
        foreach(string text in new[]{"recuérdame","alarma","recordatorio","alarma sorda","recordatorios de pago.pdf","avísame en 20 minutos","avísame cuando llegue Ana","despiértame","temporizador 20 min","reminder letter","la alarma del coche"})
            check(ReminderText.Parse(text,Now) is null,$"reminder: «{text}» is another thing ({ReminderText.Parse(text,Now)})");

        foreach(var (text,order,value) in new (string,WidgetOrder,string?)[]
        {
            ("Apunta comprar leche",WidgetOrder.Note,"Comprar leche"),("anota que el código del portón es 4512",WidgetOrder.Note,"El código del portón es 4512"),("Toma nota: llevar el coche al taller.",WidgetOrder.Note,"Llevar el coche al taller"),
            ("nota: regar las plantas",WidgetOrder.Note,"Regar las plantas"),("Mis notas",WidgetOrder.Notes,null),("borra mis notas",WidgetOrder.NotesClear,null),
            ("¿Qué recordatorios tengo?",WidgetOrder.Reminders,null),("mis alarmas",WidgetOrder.Reminders,null),("cancela la alarma",WidgetOrder.RemindCancel,"alarm"),("borra mis recordatorios",WidgetOrder.RemindCancel,"reminders"),
            ("Busca tacos al pastor en YouTube",WidgetOrder.Web,"youtube|tacos al pastor"),("busca en google vuelos a Oaxaca",WidgetOrder.Web,"google|vuelos a Oaxaca"),("googlea recetas de mole",WidgetOrder.Web,"google|recetas de mole"),
            ("pon videos de gatos en youtube",WidgetOrder.Web,"youtube|videos de gatos"),("busca zapatos en internet",WidgetOrder.Web,"google|zapatos"),
            ("¿Cuántos días faltan para el 15 de enero?",WidgetOrder.Answer,"cuantos dias faltan para el 15 de enero"),("¿Qué hora es en Tokio?",WidgetOrder.Answer,"que hora es en tokio"),
            // As the dictation hears them.
            ("Punta a comprar leche",WidgetOrder.Note,"Comprar leche"),("Junta a comprar leche.",WidgetOrder.Note,"Comprar leche"),("Apunta a comprar leche",WidgetOrder.Note,"Comprar leche"),("Se nota que el taller cierra a las seis",WidgetOrder.Note,"El taller cierra a las seis"),
            ("Dis notas",WidgetOrder.Notes,null),("Qué dora es en Tokio",WidgetOrder.Answer,"que hora es en tokio"),("Qué día cae en Navidad",WidgetOrder.Answer,"que dia cae en navidad"),
            ("recuérdame comprar leche a las",WidgetOrder.RemindWhen,"recuérdame comprar leche")
        })
        {
            var asked=WidgetOrders.Parse(text,Now);
            check(asked is {Whole:true}&&asked.Order==order&&asked.Value==value&&WidgetOrders.Of(WidgetOrders.Command(asked,true)) is {} back&&back.Order==order&&back.Value==value,$"assistant: «{text}» ({asked})");
        }
        check(WidgetOrders.Parse("recuérdame a las 5 llamar al doctor | urgente",Now) is {} fixedTime&&WidgetOrders.Reminds(WidgetOrders.Of(WidgetOrders.Command(fixedTime,true))!) is {What:"Llamar al doctor | urgente",Alarm:false} kept&&kept.At.ToLocalTime()==Now.Date.AddHours(17),"assistant: the row keeps its moment and its words");
        check(WidgetOrders.Parse("apunta "+new string('x',200),Now) is {Order:WidgetOrder.Note},"assistant: a note may be long");
        foreach(string text in new[]{"Con una alarma a las siete de la mañana","Despierta me mañana a las siete","Procuérame mañana a las siete salir","Recuerdan a las siete salir"})
            check(WidgetOrders.Parse(text,Now) is {Order:WidgetOrder.Remind},$"assistant: heard «{text}» ({WidgetOrders.Parse(text,Now)})");
        foreach(string text in new[]{"punto de venta","junta directiva","punta cana","como una flor","con una alarma","recuerdan aquella tarde","notas","nota de voz","apuntes de historia","apunta","busca facturas","busca shakira en youtube music","reproduce weltita en youtube music","google","youtube","hora","dias festivos","que hora es en narnia","cuantos dias faltan para que llegue","quita la alarma del carro.docx"})
            check(WidgetOrders.Parse(text,Now) is null or {Order:<WidgetOrder.Remind},$"assistant: «{text}» is another thing ({WidgetOrders.Parse(text,Now)})");

        var there=new DateTimeOffset(Now,TimeSpan.FromHours(-6));
        foreach(var (text,title,detail) in new[]
        {
            ("cuantos dias faltan para el 15 de enero","Faltan 18 días","Viernes 15 de enero de 2027"),("cuanto falta para navidad","Faltan 362 días","Sábado 25 de diciembre de 2027"),("cuantos dias faltan para el viernes","Faltan 4 días","Viernes 1 de enero de 2027"),
            ("cuantos dias han pasado desde el 1 de diciembre","Hace 27 días","Martes 1 de diciembre de 2026"),("que dia es hoy","Lunes 28 de diciembre de 2026","Hoy"),("que dia cae el 5 de mayo","Miércoles 5 de mayo de 2027","En 128 días"),
            ("que hora es en tokio",Hour(6,40)+" en Tokio","Mañana · 15 horas más que aquí"),("que hora es en madrid",Hour(22,40)+" en Madrid","7 horas más que aquí"),("que hora es en la ciudad de mexico",Hour(15,40)+" en Ciudad de México","La misma hora que aquí"),
            ("cuantos dias faltan para manana","Falta 1 día","Martes 29 de diciembre de 2026"),("cuantos dias faltan para el 30 de febrero","",""),("que hora es en la paz",Hour(17,40)+" en Bolivia","2 horas más que aquí")
        })
        {
            var answer=DateAnswers.To(text,there,english:false);
            check(title.Length==0?answer is null:answer?.Title==title&&answer.Detail==detail,$"days: «{text}» ({answer})");
        }

        KeptThings? disk=null;bool refuses=false;
        AssistantList Again()=>new(()=>disk,next=>{if(refuses)throw new IOException();disk=next;});
        var list=Again();var utc=new DateTime(2026,12,28,21,0,0,DateTimeKind.Utc);
        Reminder later=new(utc.AddHours(2),"Doctor",false),soon=new(utc.AddMinutes(1),"",true);
        check(list.Empty&&list.Add(later)&&list.Add(soon)&&list.Reminders.SequenceEqual([soon,later]),"list: the next one goes first");
        check(list.Due(utc) is null&&list.Due(utc.AddMinutes(2))==soon&&list.Due(utc.AddMinutes(2)) is null,"list: each one is said once");
        check(Again().Due(utc.AddMinutes(2))==soon,"list: closed without an answer, it is said again");
        list.Answer(soon,utc.AddMinutes(7));
        check(list.Due(utc.AddMinutes(3)) is null&&list.Due(utc.AddMinutes(8)) is {Alarm:true} snoozed&&snoozed.At==utc.AddMinutes(7),"list: five more minutes");
        list.Remove(list.Of("alarm"));
        check(list.Of("alarms").Count==0&&list.Of("reminder").Single()==later,"list: an alarm and a reminder are not the same");
        list.Add("uno");list.Add("dos");list.Add("tres");
        int place=list.Remove("dos");list.Add("dos",place);
        check(list.Notes.SequenceEqual(["tres","dos","uno"])&&Again().Notes.Count==3,"list: a note goes back where it was");
        refuses=true;
        try{list.Add("cuatro");check(false,"list: the failure is told");}catch(IOException){}
        check(list.Notes.Count==3,"list: what could not be kept is not shown as kept");
    }
}
