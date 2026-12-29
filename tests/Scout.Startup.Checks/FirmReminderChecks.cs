using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Scout;
using Scout.Core;
internal static partial class Program
{
    /// <summary>A reminder that was cut, that comes back, that is corrected, or that the disk could not keep.</summary>
    static async Task RunFirmReminderChecks(MainWindow window,Func<string,Task<ResultItem>> type,Func<Task> enter,Func<Func<bool>,Task<bool>> until,Func<string,bool> said,Func<string> seen,Func<Task> closePanel)
    {
        var assistant=(AssistantList)Get(window,"assistant")!;var box=(TextBox)Get(window,"QueryBox")!;var notice=(TextBlock)Get(window,"Toast")!;var list=(ListBox)Get(window,"Results")!;
        var settings=(ScoutSettings)Get(window,"settings")!;string tone=settings.TimerTone;
        string kept=Path.Combine(ScoutSettings.DataDirectory,"assistant.bin");
        void Undo()=>((Button)Get(window,"ToastButton")!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        void Nothing(){assistant.Remove([..assistant.Reminders]);Call(window,"HideNotice");box.Clear();}
        try
        {
            Nothing();
            // In two parts.
            Check(window.TryWidgetOrder("Recuérdame en cinco minutos que.")&&await until(()=>assistant.Reminders is [{What:""}]),"rest: what was understood is kept at once ("+notice.Text+")");
            var at=assistant.Reminders[0].At;
            Check(window.TryWidgetOrder("Que llame al doctor.")&&await until(()=>assistant.Reminders is [{What:"Llame al doctor"} whole]&&whole.At==at),"rest: the next words are its text, at the same time ("+notice.Text+")");
            Check(window.TryWidgetOrder("Mejor que diga llamar a Ana.")&&await until(()=>assistant.Reminders is [{What:"Llamar a Ana"}]),"rest: and it can be said again ("+notice.Text+")");
            Check(window.TryWidgetOrder("Agrégale comprar pan.")&&await until(()=>assistant.Reminders is [{What:"Llamar a Ana y comprar pan"}]),"rest: or added to ("+notice.Text+")");
            Undo();Check(await until(()=>assistant.Reminders is [{What:"Llamar a Ana"}]),"rest: and each change undone");
            Nothing();
            Check(window.TryWidgetOrder("Recuérdame comprar leche.")&&said("¿A qué hora?")&&assistant.Reminders.Count==0&&box.Text=="recuérdame comprar leche a las ","rest: without the hour it asks, and the words stay ("+notice.Text+", "+box.Text+")");
            Check(window.TryWidgetOrder("A las ocho de la noche.")&&await until(()=>assistant.Reminders is [{What:"Comprar leche"} milk]&&milk.At.ToLocalTime().Hour==20),"rest: the hour alone completes it ("+notice.Text+")");
            Nothing();
            Check(window.TryWidgetOrder("Recuérdame en diez minutos.")&&window.TryWidgetOrder("Cancela el recordatorio.")&&await until(()=>assistant.Reminders.Count==0),"rest: another order is not taken for the text ("+notice.Text+")");

            // Every day.
            Check(await type("recuérdame todos los días a las 8 tomar la pastilla") is {IsBest:true,Title:"Recordarme: Tomar la pastilla"} daily&&daily.Subtitle.EndsWith(" · todos los días",StringComparison.Ordinal),"every day: the row says it ("+seen()+")");
            await Task.Delay(300);DrawRow(list,"order-every-day.png");
            await enter();
            Check(assistant.Reminders is [{Again:{Days:127}} pill]&&AssistantFile.Read(kept) is {Reminders:[{} onDisk]}&&onDisk==pill,"every day: Enter keeps it, also on the disk ("+notice.Text+")");

            // Corrected in the widgets.
            await type("mis recordatorios");await enter();
            Check(await until(()=>Get(window,"widgetsPanel") is WidgetsPanel),"change: the widgets open");
            ((Grid)((WidgetsPanel)Get(window,"widgetsPanel")!).Widgets.NotesRows.Children[0]).Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(box.Text=="recuérdame todos los días a las 08:00 tomar la pastilla","change: the reminder goes to the bar as it would be asked for ("+box.Text+")");
            string words=box.Text.Replace("a las 08:00","a las 9",StringComparison.Ordinal);
            await closePanel();
            Check(await type(words) is {IsBest:true} row&&row.Title.StartsWith("Cambiar · ",StringComparison.Ordinal),"change: the row says that it changes it ("+seen()+")");
            await enter();
            Check(assistant.Reminders is [{Again.Days:127,What:"Tomar la pastilla"} later]&&later.At.ToLocalTime().Hour==9,"change: and there is still only one ("+notice.Text+")");

            // The disk refuses, and the last one is damaged.
            Nothing();assistant.Add(new Reminder(DateTime.UtcNow.AddDays(1),"Uno",false));
            using(new FileStream(kept,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                Check(window.TryWidgetOrder("Recuérdame mañana a las nueve pagar la renta.")&&await until(()=>notice.Text.StartsWith("No se guardó. ",StringComparison.Ordinal)),"disk: what could not be written is said ("+notice.Text+")");
                Check(assistant.Reminders is [{What:"Uno"}],"disk: and it does not pretend to have it");
            }
            Undo();
            Check(await until(()=>assistant.Reminders.Count==2),"disk: trying again keeps it ("+notice.Text+")");
            File.WriteAllBytes(kept,[1,2,3]);
            Check(AssistantFile.Read(kept) is {Reminders:[{What:"Uno"}]}&&File.Exists(kept+".unreadable"),"disk: with the file damaged, the one before it is used");
            Nothing();

            // An alarm that nobody answers.
            settings.TimerTone=TimerTones.Silence;
            assistant.Add(new Reminder(DateTime.UtcNow,"Despierta",true));
            Check(await until(()=>Get(window,"rang") is ValueTuple<Reminder,DateTime,int>{Item3:1}&&Get(window,"reminderSaid") is Reminder{Alarm:true}),"alarm: it rings");
            var rang=(ValueTuple<Reminder,DateTime,int>)Get(window,"rang")!;
            Set(window,"rang",(rang.Item1,rang.Item2.AddMinutes(-6),rang.Item3));
            Check(await until(()=>Get(window,"rang") is ValueTuple<Reminder,DateTime,int>{Item3:2}),"alarm: without an answer, it rings again");
            assistant.Remove([..assistant.Reminders]);
            Check(await until(()=>Get(window,"rang") is null&&Get(window,"ownNotice") is null),"alarm: answered, it stops");
        }
        finally{settings.TimerTone=tone;Nothing();}
    }
}
