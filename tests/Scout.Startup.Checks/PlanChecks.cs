using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Scout;
internal static partial class Program
{
    /// <summary>Several orders in one sentence, for later, and what follows from the last one.</summary>
    static async Task RunPlanChecks(MainWindow window,Func<string,Task<ResultItem>> type,Func<Task> enter,Func<Func<bool>,Task<bool>> until,Func<string,bool> said,Func<string> seen)
    {
        var assistant=(AssistantList)Get(window,"assistant")!;var countdown=(ScoutTimer)Get(window,"countdown")!;var notice=(TextBlock)Get(window,"Toast")!;var list=(ListBox)Get(window,"Results")!;
        bool Paused()=>(bool)Get(window,"paused")!;
        void Undo()=>((Button)Get(window,"ToastButton")!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        NoticeWindow? Capsule()=>(NoticeWindow?)Get(window,"ownNotice");
        try
        {
            Check(await type("pausa el índice y pon un temporizador de 25 minutos") is {IsBest:true} both&&both.Title=="Pausa el índice · Pon un temporizador de 25 minutos","plan: one row for the two ("+seen()+")");
            await Task.Delay(300);DrawRow(list,"order-plan.png");
            await enter();
            Check(await until(()=>Paused()&&countdown.Active)&&await until(()=>notice.Text.StartsWith("Índice en pausa · ",StringComparison.Ordinal)),"plan: Enter does both, and one notice says it ("+notice.Text+")");
            Check(window.TryWidgetOrder("Reanuda el índice y cancela el temporizador.")&&await until(()=>!Paused()&&!countdown.Active),"plan: said, too");
            await until(()=>Get(window,"stepsSay") is null);
            Check(window.TryWidgetOrder("Pausa el índice y cancela el temporizador.")&&await until(()=>notice.Text.StartsWith("No pude hacer: «cancela el temporizador»",StringComparison.Ordinal))&&Paused(),"plan: it names the one that could not be done, and does the other ("+notice.Text+")");
            Call(window,"HideNotice");
            Check(window.TryWidgetOrder("Reanuda el índice.")&&await until(()=>!Paused()),"plan: and goes on");

            // For later.
            Check(await type("pausa el índice en 10 minutos") is {IsBest:true,Title:"Pausa el índice"} later&&later.Subtitle.Contains("Lo hace Scout",StringComparison.Ordinal),"later: the row says when ("+seen()+")");
            await Task.Delay(300);DrawRow(list,"order-later.png");
            await enter();
            Check(assistant.Reminders is [{Does:"pausa el índice"} kept]&&Math.Abs((kept.At-DateTime.UtcNow).TotalMinutes-10)<.5&&!Paused(),"later: Enter keeps it and does nothing yet ("+notice.Text+")");
            Check(await type("mejor en 20 minutos") is {IsBest:true} move&&move.Title.StartsWith("Cambiarlo a",StringComparison.Ordinal),"follow: it can be moved ("+seen()+")");
            await enter();
            Check(await until(()=>assistant.Reminders is [{} moved]&&Math.Abs((moved.At-DateTime.UtcNow).TotalMinutes-20)<.5),"follow: and there is only one");
            Check(window.TryWidgetOrder("Cancela lo programado.")&&await until(()=>assistant.Reminders.Count==0&&said("Cancelado: ya no se hará")),"later: it can be cancelled ("+notice.Text+")");
            Check(window.TryWidgetOrder("Deshazlo.")&&await until(()=>assistant.Reminders.Count==1),"follow: and undone without the button");
            var due=assistant.Reminders[0];assistant.Answer(due,DateTime.UtcNow);
            Check(await until(()=>Paused()&&assistant.Reminders.Count==0),"later: when its time comes, it is done");
            Check(window.TryWidgetOrder("Reanuda el índice.")&&await until(()=>!Paused()),"later: and goes on");
            // From long ago nobody expects it.
            assistant.Add(new Reminder(DateTime.UtcNow.AddHours(-1),"Pausa el índice",false,"pausa el índice"));
            Check(await until(()=>Capsule() is {} offer&&offer.Said.FindName("Action") is Button{Content:"Hacerlo"})&&!Paused(),"later: late, it is offered and not done");
            ((Button)Capsule()!.Said.FindName("Action")!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(await until(Paused),"later: and done when it is accepted");
            Check(window.TryWidgetOrder("Reanuda el índice.")&&await until(()=>!Paused()),"later: and goes on");
        }
        finally
        {
            assistant.Remove([..assistant.Reminders]);countdown.Clear();Capsule()?.Leave(atOnce:true);
            if(Paused())window.TryWidgetOrder("Reanuda el índice.");
            Call(window,"HideNotice");
        }
    }
}
