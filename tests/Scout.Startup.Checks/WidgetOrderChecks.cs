using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Scout;
using Scout.Core;
internal static partial class Program
{
    /// <summary>What the widgets and the music do, typed in the real window and sent with what Enter runs, among files with the same names.</summary>
    static async Task RunWidgetOrderChecks(MainWindow window,IndexStore store,string library)
    {
        var limit=TimeSpan.FromSeconds(30);
        if(!window.IsVisible)Call(window,"ShowScout");
        var box=(TextBox)Get(window,"QueryBox")!;var list=(ListBox)Get(window,"Results")!;var notice=(TextBlock)Get(window,"Toast")!;var host=(FrameworkElement)Get(window,"ToastHost")!;
        var settings=(ScoutSettings)Get(window,"settings")!;var pages=settings.EnabledWebWidgets;var own=settings.EnabledOwnWidgets;
        var windows=(Dictionary<string,WebWidgetWindow>)Get(window,"webWidgets")!;
        var countdown=(ScoutTimer)Get(window,"countdown")!;
        IReadOnlyList<ResultItem> Rows()=>((ResultPublisher<ResultItem>)Get(window,"results")!).Visible;
        string Seen()=>string.Join(", ",Rows().Take(6).Select(row=>row.Group+"/"+row.Title));
        bool Said(string text)=>host.Visibility==Visibility.Visible&&notice.Text==text;
        async Task<bool> Until(Func<bool> ready)
        {
            for(var end=DateTime.UtcNow+limit;!ready();await Task.Delay(50))if(DateTime.UtcNow>end)return false;
            return true;
        }
        async Task<ResultItem> Type(string text)
        {
            if((bool)Get(window,"internalPageOpen")!)Call(window,"CloseInternalPage",true);
            Call(window,"HideNotice");
            box.Text=text;box.CaretIndex=text.Length;
            // The search that typing starts would cut this one short.
            ((System.Windows.Threading.DispatcherTimer)Get(window,"searchTimer")!).Stop();
            await ((Task)Call(window,"RefreshResults",false)!).WaitAsync(limit);
            return (ResultItem?)list.SelectedItem??throw new InvalidOperationException("nothing is chosen for "+text+": "+Seen());
        }
        async Task Enter()
        {
            if(!await window.TryWrittenOrder())await ((Task)Call(window,"ExecuteSelected")!).WaitAsync(limit);
        }
        async Task ClosePanel()
        {
            (Get(window,"widgetsPanel") as WidgetsPanel)?.Leave(atOnce:true);
            Check(await Until(()=>Get(window,"widgetsPanel") is null),"orders: the widgets close");
        }
        try
        {
            // Code and documents with the same words, as on a computer where programs are written.
            foreach(string name in new[]{"widgets.cs","widgets.js","widget-panel.tsx","pausa.txt","siguiente.txt","whatsapp.cs"})File.WriteAllText(Path.Combine(library,name),"widgets pausa siguiente whatsapp temporizador");
            await store.IndexMetadataAsync([library],null,CancellationToken.None);while(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256,CancellationToken.None)>0){}
            settings.EnabledOwnWidgets=["reading","tasks","machine","timer","agenda",ScoutSettings.CopiedWidget];
            settings.EnabledWebWidgets=["whatsapp-web","spotify-web"];

            foreach(string text in new[]{"widgets","widget","abre los widgets","mis widgets"})
            {
                var row=await Type(text);
                Check(row is {IsBest:true,Title:"Widgets"},$"orders: «{text}» offers the widgets first ({Seen()})");
                if(text=="widgets"){Check(Rows().Any(one=>one.Hit.Kind==HitKinds.File&&one.Title=="widgets.cs"),"orders: and the files with that name are still there ("+Seen()+")");await Task.Delay(300);DrawRow(list,"order-widgets.png");}
                await Enter();
                Check(await Until(()=>Get(window,"widgetsPanel") is WidgetsPanel {IsOpen:true})&&box.Text.Length==0,$"orders: Enter opens them with «{text}»");
                await ClosePanel();
            }

            foreach(string text in new[]{"WhatsApp","abre WhatsApp"})
            {
                var row=await Type(text);
                Check(row is {IsBest:true,Title:"WhatsApp Web"},$"orders: «{text}» offers its page first ({Seen()})");
                if(text=="WhatsApp"){await Task.Delay(300);DrawRow(list,"order-whatsapp.png");}
                await Enter();
                Check(await Until(()=>windows.TryGetValue("whatsapp-web",out var open)&&open.IsVisible),$"orders: Enter opens the page with «{text}»");
                windows["whatsapp-web"].Finish();
            }
            settings.EnabledWebWidgets=["spotify-web"];
            Check(await Type("WhatsApp") is {IsBest:true} off&&off.Hit.Kind==HitKinds.File,"orders: with the page off, the file called that goes first ("+Seen()+")");
            Check(Rows().Any(row=>row.Title=="WhatsApp Web"&&row.Subtitle.Contains("Ajustes",StringComparison.Ordinal)),"orders: and below it says where to turn the page on");
            Check(!window.TryWidgetOrder("abre WhatsApp"),"orders: said with the page off, it goes on as an application");
            Check(window.TryWidgetOrder("Abre los widgets.")&&await Until(()=>Get(window,"widgetsPanel") is WidgetsPanel {IsOpen:true}),"orders: said, it does the same");
            await ClosePanel();

            Check(await Type("pausa el temporizador") is not {Command.Id:"scout.order:TimerPause"},"orders: with no timer there is nothing to pause");
            Check(window.StartCountdown(TimeSpan.FromMinutes(5),null)&&await Type("pausa el temporizador") is {IsBest:true,Title:"Pausar el temporizador"},"orders: with one running, it is offered");
            await Enter();Check(countdown.Paused&&Said("Temporizador en pausa"),"orders: and it stops");
            await Type("reanuda el temporizador");await Enter();Check(countdown is {Active:true,Paused:false},"orders: it goes on");
            await Type("cancela el temporizador");await Enter();Check(!countdown.Active&&Said("Temporizador quitado"),"orders: and it is removed");

            await Type("lo último que copié");await Enter();
            Check(await Until(()=>Get(window,"widgetsPanel") is WidgetsPanel {IsOpen:true}),"orders: what was copied opens in the widgets");await ClosePanel();
            await Type("seguir leyendo");await Enter();Check(Said("No hay ninguna lectura a medias"),"orders: with nothing half read, it is said");

            // What Scout already did, asked for as it is said. The delicate ones are only looked at: here they would really be done.
            foreach(var (text,title) in new[]{("toma una captura",UiText.Get(UiStrings.CommandScreenshotTitle)),("vacía la papelera",UiText.Get(UiStrings.CommandRecycleEmptyTitle)),("cierra la ventana",UiText.Get(UiStrings.CommandCloseActiveTitle)),("minimiza todo",UiText.Get(UiStrings.CommandDesktopTitle)),
                ("abre la carpeta Documentos",UiText.Get(UiStrings.CommandDocumentsTitle)),("¿qué hay de nuevo?",UiText.Get(UiStrings.SettingsWhatsNew)),("adelanta 30 segundos","Adelantar 30 segundos"),("¿qué canción es esta?","Qué canción suena"),("ver atajos","Atajos de teclado")})
            {
                var row=await Type(text);
                Check(row.IsBest&&row.Title==title&&Rows().Count(one=>one.Title==title)==1,$"commands: «{text}» offers it first, once ({Seen()})");
                if(text is "toma una captura" or "vacía la papelera"){await Task.Delay(300);DrawRow(list,text=="toma una captura"?"order-screenshot.png":"order-recycle.png");}
            }
            var sum=await Type("¿cuánto es 240 por 12?");
            Check(sum.Hit.Kind==HitKinds.Calculator&&sum.Title.Replace(",","")=="2880","commands: a sum that is said gives its result ("+Seen()+")");
            await Task.Delay(300);DrawRow(list,"order-sum.png");
            await Type("ver atajos");await Enter();
            Check(await Until(()=>(bool)Get(window,"internalPageOpen")!)&&box.Text.Length==0,"commands: Enter opens the shortcuts");
            Call(window,"CloseInternalPage",true);
            Check(window.TryWidgetOrder("Pausa el índice.")&&await Until(()=>(bool)Get(window,"paused")!&&Said("Índice en pausa")),"commands: said, the index stops");
            Check(window.TryWidgetOrder("Reanuda el índice.")&&await Until(()=>!(bool)Get(window,"paused")!),"commands: and goes on");
            await Type("adelanta 30 segundos");await Enter();
            Check(await Until(()=>Said(UiText.Get(UiStrings.VoiceNothingPlaying))),"commands: with nothing playing there is nothing to skip, and it is said");

            await RunMachineOrderChecks(window,Type,Enter,Until,Said,Seen);
            await RunMusicOrderChecks(window,windows,Type,Enter,Until,Said,Seen,limit);
        }
        finally
        {
            settings.EnabledWebWidgets=pages;settings.EnabledOwnWidgets=own;
            countdown.Clear();
            foreach(var open in windows.Values.ToArray())open.Finish();
            Call(window,"HideNotice");box.Clear();
        }
    }

    /// <summary>An application that really opens and closes, and a turning off that only says it was asked for.</summary>
    static async Task RunMachineOrderChecks(MainWindow window,Func<string,Task<ResultItem>> type,Func<Task> enter,Func<Func<bool>,Task<bool>> until,Func<string,bool> said,Func<string> seen)
    {
        Check(await type("cierra notepad") is not {Command.Id:var none}||none?.StartsWith("scout.order:",StringComparison.Ordinal)!=true,"machine: what is not open is not offered to close ("+seen()+")");
        // Installed and not open: it opens, already as it was asked for.
        var installed=Get(window,"apps")!;var there=System.Diagnostics.Process.GetProcessesByName("notepad").Select(one=>one.Id).ToHashSet();
        System.Diagnostics.Process[] Opened()=>[..System.Diagnostics.Process.GetProcessesByName("notepad").Where(one=>!there.Contains(one.Id))];
        try
        {
            Set(window,"apps",new List<Hit>{new("Notepad",Path.Combine(Environment.SystemDirectory,"notepad.exe"),"","","App")});
            Check(await type("maximiza notepad") is {IsBest:true,Title:"Abrir Notepad"} closed&&closed.Subtitle=="Todavía no está abierta. Se abre maximizada","arrange: what is not open is offered to open ("+seen()+")");
            await enter();
            Check(await until(()=>Opened() is [{} one,..]&&Native.AppWindows().Any(pad=>pad.ProcessId==one.Id&&PadZoomed(pad.Handle))),"arrange: and it opens maximized");
            foreach(var one in Opened()){one.Kill();one.WaitForExit(5000);one.Dispose();}
            Check(await until(()=>!Native.AppWindows().Any(pad=>pad.Title.Contains("Notepad",StringComparison.OrdinalIgnoreCase))),"place: it is closed again");
            // «Abre Chrome a la derecha», in one breath, from closed and with it already open.
            bool Side(bool left)=>Opened() is [{} one,..]&&Native.AppWindows().FirstOrDefault(pad=>pad.ProcessId==one.Id) is {} pad&&pad.Handle!=IntPtr.Zero&&GetWindowRect(pad.Handle,out ScreenArea at)&&System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea is var screen&&(left?at.Left<=screen.Left+20&&at.Right<=screen.Left+screen.Width/2+40:at.Right>=screen.Right-20&&at.Left>=screen.Left+screen.Width/2-40);
            if(!window.IsVisible)Call(window,"ShowScout");
            var beside=await type("Abre notepad a la derecha");
            Check(beside is {IsBest:true,Title:"Abrir Notepad",Subtitle:"Todavía no está abierta. Se abre a la derecha"},"place: opening it on one side is offered, and not a search ("+seen()+")");
            await enter();Check(await until(()=>Side(left:false)),"place: from closed, it opens on the right");
            Check(window.TryWidgetOrder("Abre notepad a la izquierda.")&&await until(()=>Side(left:true))&&Opened().Length==1,"place: already open, the same window goes to the left");
        }
        finally{Set(window,"apps",installed);foreach(var one in Opened()){one.Kill();one.WaitForExit(5000);one.Dispose();}}
        using var notepad=System.Diagnostics.Process.Start("notepad.exe")!;
        try
        {
            Check(await until(()=>Native.AppWindows().Any(one=>one.ProcessId==notepad.Id)),"machine: notepad opens");
            var row=await type("cierra notepad");
            Check(row is {IsBest:true}&&row.Title.StartsWith("Cerrar ",StringComparison.Ordinal),"machine: it is offered to close ("+seen()+")");
            await Task.Delay(300);DrawRow((ListBox)Get(window,"Results")!,"order-close.png");
            Check((await type("cambia a notepad")).Title.StartsWith("Ir a ",StringComparison.Ordinal),"machine: and to go to it ("+seen()+")");
            // Its window, asked for by the name of the application.
            var pad=Native.AppWindows().First(one=>one.ProcessId==notepad.Id);
            row=await type("Maximiza notepad");
            Check(row is {IsBest:true}&&row.Title.StartsWith("Maximizar ",StringComparison.Ordinal),"arrange: it is offered, and not files with that word ("+seen()+")");
            await Task.Delay(300);DrawRow((ListBox)Get(window,"Results")!,"order-maximize.png");
            await enter();
            Check(await until(()=>PadZoomed(pad.Handle))&&!window.IsVisible,"arrange: Enter maximizes it, and Scout gives way");
            Check(RunningApps.Activate(pad),"arrange: going to it");await Task.Delay(500);Check(PadZoomed(pad.Handle),"arrange: leaves it maximized");
            Check(window.TryWidgetOrder("Restaura notepad.")&&await until(()=>!PadZoomed(pad.Handle)),"arrange: said, it goes back");
            Check(window.TryWidgetOrder("Minimiza notepad.")&&await until(()=>Native.Minimized(pad.Handle)),"arrange: minimized");
            Check(window.TryWidgetOrder("Maximiza notepad.")&&await until(()=>PadZoomed(pad.Handle)&&!Native.Minimized(pad.Handle)),"arrange: maximized while it was minimized");
            Check(window.TryWidgetOrder("Minimiza notepad.")&&await until(()=>Native.Minimized(pad.Handle)),"arrange: and minimized again");
            Check(window.TryWidgetOrder("Pon notepad a la izquierda.")&&await until(()=>!Native.Minimized(pad.Handle)&&GetWindowRect(pad.Handle,out ScreenArea half)&&half.Left<=System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea.Left+20&&half.Right<=System.Windows.Forms.Screen.PrimaryScreen.WorkingArea.Width/2+40),"arrange: on the left half, from being minimized");
            // Without its name, the one that was in front; and with the side in other words.
            bool Half(bool left)=>!Native.Minimized(pad.Handle)&&GetWindowRect(pad.Handle,out ScreenArea at)&&System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea is var screen&&(left?at.Left<=screen.Left+20&&at.Right<=screen.Left+screen.Width/2+40:at.Right>=screen.Right-20&&at.Left>=screen.Left+screen.Width/2-40);
            Check(RunningApps.Activate(pad)&&await until(()=>Native.Capture().Handle==pad.Handle),"place: it is in front");
            Call(window,"ShowScout");await until(()=>window.IsVisible);
            Check(window.TryWidgetOrder("Ponlo a la derecha.")&&await until(()=>Half(left:false)),"place: «ponlo a la derecha» is the window that was in front");
            Check(window.TryWidgetOrder("Notepad del lado izquierdo")&&await until(()=>Half(left:true)),"place: with its name and no verb");
            Check(window.TryWidgetOrder("Cambia a notepad y mándalo a la derecha.")&&await until(()=>Half(left:false)),"place: in two orders, the second is about the first");
            Check(await until(()=>Get(window,"stepsSay") is null),"place: and both are over"); // Until then, what is said waits for the end.
            if(!window.IsVisible)Call(window,"ShowScout");
            Call(window,"HideNotice");
            Check(window.TryWidgetOrder("Pon Zanquilandia a la derecha.")&&said("No encuentro «zanquilandia» abierta"),"place: a name nobody has is said");
            Call(window,"HideNotice");
            Check(window.TryWidgetOrder("Maximiza Zanquilandia.")&&said("No encuentro «zanquilandia» abierta"),"arrange: a name nobody has is said");
            Call(window,"HideNotice");
            Check(window.TryWidgetOrder("Cierra Zanquilandia.")&&said("No encuentro «zanquilandia» abierta")&&!notepad.HasExited,"machine: said with a name nobody has, it says so and closes nothing");
            foreach(bool agree in new[]{false,true})
            {
                await type("cierra notepad");
                bool asked=false;
                var answer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
                answer.Tick+=(_,_)=>
                {
                    if(Application.Current.Windows.OfType<MaterialWindow>().FirstOrDefault(one=>one.Owner==window&&one.IsLoaded&&one.Title.StartsWith("¿Cerrar",StringComparison.Ordinal)) is not {} dialog)return;
                    asked=true;answer.Stop();dialog.DialogResult=agree;
                };
                answer.Start();
                try{await enter();}finally{answer.Stop();}
                Check(asked,"machine: it asks before closing");
                if(agree)Check(await until(()=>notepad.HasExited),"machine: with a yes, it closes");
                else{await Task.Delay(500);Check(!notepad.HasExited,"machine: with a no, it stays");}
            }
        }
        finally{if(!notepad.HasExited)notepad.Kill();}

        int turnedOff=0;var before=window.TurnOffNow;window.TurnOffNow=()=>{turnedOff++;return Task.CompletedTask;};
        var countdown=(ScoutTimer)Get(window,"countdown")!;
        try
        {
            Check(await type("apaga la compu en 30 minutos") is {IsBest:true,Title:"Apagar en 30 minutos"},"machine: turning off later is offered ("+seen()+")");
            await enter();
            Check(countdown is {Active:true,TurnsOff:true}&&await until(()=>Get(window,"timerCapsule") is not null)&&said("La computadora se apaga en 30 minutos"),"machine: it counts where it can be seen");
            Check(window.TryWidgetOrder("Cancela el apagado.")&&await until(()=>!countdown.Active&&said("La computadora ya no se apaga"))&&turnedOff==0,"machine: said, it is called off");
            Check(await type("cancela el apagado") is not {Command.Id:"scout.order:TurnOffCancel"},"machine: with nothing to call off, it is a search");
            window.StartCountdown(TimeSpan.FromSeconds(4),null,turnsOff:true);
            Check(await until(()=>Get(window,"countdownNotice") is not null)&&turnedOff==0,"machine: a minute before, a notice offers to cancel");
            Check(await until(()=>turnedOff>0)&&!countdown.Active,"machine: at the end it turns off");
            await Task.Delay(1500);Check(turnedOff==1,"machine: once");
        }
        finally{window.TurnOffNow=before;countdown.Clear();(Get(window,"countdownNotice") as NoticeWindow)?.Leave(atOnce:true);}

        var memory=await type("¿qué está usando la memoria?");
        Check(memory.IsBest&&await until(()=>memory.Subtitle.Contains(" MB",StringComparison.Ordinal)||memory.Subtitle.Contains(" GB",StringComparison.Ordinal)),"machine: what uses the memory is said in the row ("+memory.Subtitle+")");
        await Task.Delay(300);DrawRow((ListBox)Get(window,"Results")!,"order-memory.png");
        string downloads=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads"),arrived=Path.Combine(downloads,"scout-"+Guid.NewGuid().ToString("N")[..8]+".pdf"),made="Scout "+Guid.NewGuid().ToString("N")[..8];
        string parent=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        try
        {
            Directory.CreateDirectory(downloads);File.WriteAllText(arrived,"%PDF-1.4");
            var latest=await type("abre lo último que descargué");
            Check(latest is {IsBest:true,Title:"Lo último que descargaste"}&&await until(()=>latest.Subtitle.StartsWith(Path.GetFileName(arrived),StringComparison.Ordinal)),"files: the last download is named in the row ("+latest.Subtitle+")");
            await type("mis capturas");await enter();
            Check(await until(()=>Equals(Get(window,"mode"),SearchModes.Photos)&&((TextBox)Get(window,"QueryBox")!).Text is "captura" or "screenshot"),"files: the captures are seen among the photos");
            Call(window,"ChooseFilter",SearchModes.All);await Task.Delay(300);
            await type("crea una carpeta llamada "+made);
            var answer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};string? offered=null;
            answer.Tick+=(_,_)=>
            {
                if(Application.Current.Windows.OfType<MaterialWindow>().FirstOrDefault(one=>one.Owner==window&&one.IsLoaded&&one.Title=="Carpeta nueva") is not {} dialog)return;
                answer.Stop();offered=((StackPanel)dialog.Surface.Child!).Children.OfType<TextBox>().Single().Text;dialog.DialogResult=true;
            };
            answer.Start();
            try{await enter();}finally{answer.Stop();}
            Check(offered==made&&Directory.Exists(Path.Combine(parent,made))&&await until(()=>said($"«{made}» creada en Documentos")),"files: the folder is made with the name that was asked for ("+offered+")");
            ((Button)Get(window,"ToastButton")!).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(await until(()=>!Directory.Exists(Path.Combine(parent,made))),"files: and undoing takes it away");
        }
        finally{File.Delete(arrived);if(Directory.Exists(Path.Combine(parent,made)))Directory.Delete(Path.Combine(parent,made));}
        Check((await type("mueve la ventana a la otra pantalla")).Title=="Pasar a la otra pantalla","machine: the other screen ("+seen()+")");
        await RunAssistantOrderChecks(window,type,enter,until,said,seen);
        await RunPlanChecks(window,type,enter,until,said,seen);
    }

    static async Task RunAssistantOrderChecks(MainWindow window,Func<string,Task<ResultItem>> type,Func<Task> enter,Func<Func<bool>,Task<bool>> until,Func<string,bool> said,Func<string> seen)
    {
        var assistant=(AssistantList)Get(window,"assistant")!;var list=(ListBox)Get(window,"Results")!;var box=(TextBox)Get(window,"QueryBox")!;
        string kept=Path.Combine(ScoutSettings.DataDirectory,"assistant.bin");
        static string Hour(int hour)=>DateTime.Today.AddHours(hour).ToString("t",System.Globalization.CultureInfo.GetCultureInfo(UiText.Language));
        void Undo()=>((Button)Get(window,"ToastButton")!).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        async Task ClosePanel(){(Get(window,"widgetsPanel") as WidgetsPanel)?.Leave(atOnce:true);Check(await until(()=>Get(window,"widgetsPanel") is null),"assistant: the widgets close");}
        try
        {
            Check(await type("cancela la alarma") is not {Command.Id:"scout.order:RemindCancel:alarm"},"assistant: with nothing to cancel, it is a search");
            Check(await type("recuérdame mañana a las 9 pagar la luz") is {IsBest:true,Title:"Recordarme: Pagar la luz"} remind&&remind.Subtitle=="Mañana, "+Hour(9),"assistant: the row says the day and the hour ("+seen()+")");
            await Task.Delay(300);DrawRow(list,"order-remind.png");
            await enter();
            Check(assistant.Reminders is [{What:"Pagar la luz",Alarm:false} one]&&one.At.ToLocalTime()==DateTime.Today.AddDays(1).AddHours(9)&&said("Te lo recuerdo: mañana, "+Hour(9)+" · Pagar la luz"),"assistant: and Enter keeps it");
            Check(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(kept)).Contains("luz",StringComparison.Ordinal)&&AssistantFile.Read(kept) is {Reminders.Length:1},"assistant: it is kept encrypted");
            Undo();Check(await until(()=>assistant.Reminders.Count==0)&&box.Text=="recuérdame mañana a las 09:00 pagar la luz","assistant: undoing takes it away, and leaves the words to correct them ("+box.Text+")");

            Check(await type("recuérdame comprar leche") is {IsBest:true} open&&open.Subtitle.StartsWith("¿A qué hora?",StringComparison.Ordinal),"assistant: without an hour it asks for it ("+seen()+")");
            await enter();
            Check(box.Text=="recuérdame comprar leche a las "&&box.CaretIndex==box.Text.Length&&said("¿A qué hora?"),"assistant: and leaves the words ready for it");

            Check(window.TryWidgetOrder("Apunta comprar leche.")&&await until(()=>said("Apuntado: «Comprar leche»"))&&assistant.Notes.SequenceEqual(["Comprar leche"]),"assistant: a note that was said");
            Check(window.TryWidgetOrder("Pon una alarma mañana a las siete de la mañana.")&&await until(()=>assistant.Reminders is [{Alarm:true}])&&said("Alarma puesta: mañana, "+Hour(7)),"assistant: an alarm that was said");
            await type("mis notas");await enter();
            Check(await until(()=>Get(window,"widgetsPanel") is WidgetsPanel),"assistant: the notes open the widgets");
            var widgets=((WidgetsPanel)Get(window,"widgetsPanel")!).Widgets;
            Check(widgets.NotesSection.Visibility==Visibility.Visible&&widgets.NotesRows.Children.Count==2,"assistant: with the alarm and the note");
            var remove=((Grid)widgets.NotesRows.Children[1]).Children.OfType<Button>().Last();
            remove.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(assistant.Notes.Count==0&&widgets.NotesRows.Children.Count==1&&said("Nota quitada"),"assistant: the X removes one");
            Undo();Check(await until(()=>assistant.Notes.Count==1&&widgets.NotesRows.Children.Count==2),"assistant: and it can come back");
            await ClosePanel();
            Check(window.TryWidgetOrder("Cancela la alarma.")&&await until(()=>assistant.Reminders.Count==0),"assistant: the alarm is cancelled");

            Check(await type("¿cuántos días faltan para mañana?") is {IsBest:true,Title:"Falta 1 día"},"assistant: days are answered in the row ("+seen()+")");
            Check(await type("busca tacos al pastor en youtube") is {IsBest:true,Title:"Buscar «tacos al pastor» en YouTube"},"assistant: a search in YouTube ("+seen()+")");
            await Task.Delay(300);DrawRow(list,"order-youtube.png");
            Check(await type("notas") is not {Command.Id:"scout.order:Notes"},"assistant: a word alone is a search");

            // Its time comes.
            Reminder due=new(DateTime.UtcNow,"Llamar al doctor",false);
            assistant.Add(due);
            Check(await until(()=>Get(window,"reminderSaid") is Reminder{What:"Llamar al doctor"}&&Get(window,"ownNotice") is NoticeWindow),"assistant: it is said when its time comes");
            var notice=(NoticeWindow)Get(window,"ownNotice")!;
            await Task.Delay(8000);Check(ReferenceEquals(Get(window,"ownNotice"),notice)&&assistant.Reminders.Contains(due),"assistant: and it stays until it is answered");
            ((Button)notice.Said.FindName("Action")!).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(await until(()=>Get(window,"ownNotice") is null)&&assistant.Reminders is [{What:"Llamar al doctor"} again]&&again.At>DateTime.UtcNow.AddMinutes(4),"assistant: five more minutes");
            assistant.Remove([..assistant.Reminders]);
            assistant.Add(new Reminder(DateTime.UtcNow,"Otra",false));
            Check(await until(()=>Get(window,"ownNotice") is NoticeWindow),"assistant: another one");
            ((Button)((NoticeWindow)Get(window,"ownNotice")!).Said.FindName("Dismiss")!).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(await until(()=>assistant.Reminders.Count==0&&Get(window,"ownNotice") is null),"assistant: answered, it is over");
            await RunFirmReminderChecks(window,type,enter,until,said,seen,ClosePanel);
        }
        finally{assistant.Remove([..assistant.Reminders]);assistant.ClearNotes();}
    }

    /// <summary>«pausa» with nothing playing, and then with an invented page that really sounds and that Windows knows about.</summary>
    static async Task RunMusicOrderChecks(MainWindow window,Dictionary<string,WebWidgetWindow> windows,Func<string,Task<ResultItem>> type,Func<Task> enter,Func<Func<bool>,Task<bool>> until,Func<string,bool> said,Func<string> seen,TimeSpan limit)
    {
        var media=(SystemMediaWidgetService)Get(window,"mediaWidgetService")!;
        Check(await until(()=>!media.CurrentSnapshot.IsAvailable),"orders: no music at first");
        Check(await type("pausa") is {IsBest:true} file&&file.Title=="pausa.txt","orders: with nothing playing, the file called «pausa» goes first ("+seen()+")");
        Check(await type("pausar") is {IsBest:true,Title:"Pausar la música"},"orders: and «pausar» is the music, not the index ("+seen()+")");
        await enter();Check(said(UiText.Get(UiStrings.VoiceNothingPlaying)),"orders: it says that nothing is playing");
        Check(await type("Pon algo de música en YouTube Music") is {IsBest:true,Title:"Algo de tus favoritos",Subtitle:"Reproducir en YouTube Music"},"any music: it is the order, and not a search of videos ("+seen()+")");
        await Task.Delay(300);DrawRow((ListBox)Get(window,"Results")!,"order-any-music.png");
        Check(await type("pon música") is {IsBest:true,Title:"Algo de tus favoritos"},"any music: with nothing to go on with, something they like ("+seen()+")");

        var folder=Directory.CreateTempSubdirectory("scout-orders-");
        try
        {
            // The engine of the page takes what lasts under five seconds for a notice and does not tell Windows about it.
            WriteTone(folder.FullName,30);
            File.WriteAllText(Path.Combine(folder.FullName,"index.html"),"<title>Prueba</title><script>window.song=new Audio('tone.wav');song.loop=true;let skipped=0;navigator.mediaSession.metadata=new MediaMetadata({title:'Noche de verano',artist:'Los Faroles'});navigator.mediaSession.setActionHandler('nexttrack',()=>skipped++);navigator.mediaSession.setActionHandler('pause',()=>song.pause());navigator.mediaSession.setActionHandler('play',()=>song.play());</script>");
            const string host="open.spotify.com",address="https://open.spotify.com/index.html";
            await ((Task)Call(window,"OpenWebWindow",WebWidgetCatalog.FindById("spotify-web")!,address)!).WaitAsync(limit);
            var page=(WebWidgetPage)Get(windows["spotify-web"],"page")!;
            Check(await until(()=>page.Core is not null&&page.State is WebPageState.Offline or WebPageState.Failed),"orders: the page of the music opens");
            var core=page.Core!;
            core.SetVirtualHostNameToFolderMapping(host,folder.FullName,CoreWebView2HostResourceAccessKind.Allow);
            core.Navigate(address);
            for(var end=DateTime.UtcNow+limit;await core.ExecuteScriptAsync("window.song?.duration>0")!="true";await Task.Delay(50))if(DateTime.UtcNow>end)throw new TimeoutException("the song never loaded");
            await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate","{\"expression\":\"song.play()\",\"awaitPromise\":true,\"userGesture\":true}").WaitAsync(limit);
            bool known=await until(()=>media.CurrentSnapshot is {IsPlaying:true,Title:"Noche de verano"});
            string heard=await core.ExecuteScriptAsync("[song.paused,song.currentTime,song.duration,document.visibilityState,navigator.mediaSession.playbackState].join(' ')");
            var sessions=(await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync()).GetSessions().Select(one=>one.SourceAppUserModelId+" "+one.GetPlaybackInfo()?.PlaybackStatus);
            Check(known,$"orders: Windows knows what is playing ({media.CurrentSnapshot.Title}, {media.CurrentSnapshot.PlaybackState}; page {heard}; Windows: {string.Join(", ",sessions)})");

            Check(await type("pausa") is {IsBest:true,Title:"Pausar la música"} pause&&pause.Subtitle.Contains("Noche de verano",StringComparison.Ordinal),"orders: with music, «pausa» is the first and says what it pauses ("+seen()+")");
            await Task.Delay(300);DrawRow((ListBox)Get(window,"Results")!,"order-pause.png");
            await enter();
            Check(await Paused(true),"orders: Enter pauses it");
            Check(await until(()=>!media.CurrentSnapshot.IsPlaying),"orders: and Windows knows");
            Check(await type("pon algo de música") is {IsBest:true,Title:"Reanudar la música"},"any music: with a song paused, it goes on ("+seen()+")");
            await type("reanudar");await enter();
            Check(await Paused(false),"orders: «reanudar» plays it again");
            Check(await until(()=>media.CurrentSnapshot.IsPlaying),"orders: it plays");
            await type("siguiente");await enter();
            for(var end=DateTime.UtcNow+limit;await core.ExecuteScriptAsync("skipped")=="0"&&DateTime.UtcNow<end;)await Task.Delay(50);
            Check(await core.ExecuteScriptAsync("skipped")=="1","orders: «siguiente» asks for the next song, once");
            Check(window.TryWidgetOrder("Pausa.")&&await Paused(true),"orders: said, it does the same");

            await core.ExecuteScriptAsync("song.loop=true;song.currentTime=2;navigator.mediaSession.setActionHandler('seekto',at=>{song.currentTime=at.seekTime;tell()});function tell(){navigator.mediaSession.setPositionState({duration:song.duration,position:song.currentTime,playbackRate:1})}tell()");
            Check(await until(()=>media.CurrentSnapshot is {CanSeek:true}&&media.CurrentSnapshot.Position is {TotalSeconds:>=2 and <5}),$"commands: the song can be moved ({media.CurrentSnapshot.CanSeek}, {media.CurrentSnapshot.Position})");
            Check(await type("adelanta 10 segundos") is {IsBest:true} ahead&&ahead.Subtitle.Contains("Noche de verano",StringComparison.Ordinal),"commands: the row says what it moves ("+seen()+")");
            await enter();
            double at=0;
            for(var end=DateTime.UtcNow+limit;(at=double.Parse(await core.ExecuteScriptAsync("song.currentTime"),System.Globalization.CultureInfo.InvariantCulture))<10&&DateTime.UtcNow<end;)await Task.Delay(50);
            Check(at is >=11 and <16&&await until(()=>said("10 segundos adelante")),$"commands: the song is ten seconds further ({at})");
            Check(await type("¿qué canción es esta?") is {IsBest:true,Title:"Noche de verano",Subtitle:"Los Faroles"},"commands: the row already says which song it is ("+seen()+")");
            Check(window.TryWidgetOrder("¿Qué canción es esta?")&&await until(()=>said("Noche de verano · Los Faroles")),"commands: said, the notice says it");
            await RunPlaybackChecks(window,windows["spotify-web"],core,media,type,enter);

            async Task<bool> Paused(bool wanted)
            {
                for(var end=DateTime.UtcNow+limit;await core.ExecuteScriptAsync("song.paused")!=(wanted?"true":"false");await Task.Delay(50))if(DateTime.UtcNow>end)return false;
                return true;
            }
        }
        finally
        {
            if(windows.TryGetValue("spotify-web",out var open))open.Finish();
            try{folder.Delete(true);}catch(IOException){}
        }
    }

    /// <summary>Every way there is to pause and go on, looked at in what sounds: with pages that do what Windows asks, that leave it
    /// without answer, that say one thing and do another, with their window hidden and asleep.</summary>
    static async Task RunPlaybackChecks(MainWindow window,WebWidgetWindow small,CoreWebView2 core,SystemMediaWidgetService media,Func<string,Task<ResultItem>> type,Func<Task> enter)
    {
        async Task<string> State()=>await core.ExecuteScriptAsync("song.paused+' '+navigator.mediaSession.playbackState")+", Windows "+media.CurrentSnapshot.PlaybackState;
        async Task Script(string text)=>await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",System.Text.Json.JsonSerializer.Serialize(new{expression=text,awaitPromise=true,userGesture=true})).WaitAsync(TimeSpan.FromSeconds(10));
        async Task<bool> Reaches(Func<Task<bool>> ready){for(var end=DateTime.UtcNow.AddSeconds(6);!await ready();await Task.Delay(50))if(DateTime.UtcNow>end)return false;return true;}
        async Task<bool> Paused()=>await core.ExecuteScriptAsync("song.paused")=="true";
        const string normal="navigator.mediaSession.playbackState='none';navigator.mediaSession.setActionHandler('pause',()=>song.pause());navigator.mediaSession.setActionHandler('play',()=>song.play());";
        const string deaf="navigator.mediaSession.setActionHandler('pause',()=>{});navigator.mediaSession.setActionHandler('play',()=>{});",plain="navigator.mediaSession.setActionHandler('pause',null);navigator.mediaSession.setActionHandler('play',null);";
        async Task Try(string name,bool playing,string page,Func<Task> act)
        {
            // The order before this one is over: what is said is not waited for, and it would answer to this song.
            Check(await Reaches(()=>Task.FromResult(((System.Threading.SemaphoreSlim)Get(window,"playbackTurn")!).CurrentCount==1)),"playback: nothing pending before "+name);
            if(core.IsSuspended)core.Resume();
            await Script(normal);await Script(playing?"song.play()":"song.pause()");
            Check(await Reaches(()=>Task.FromResult(media.CurrentSnapshot.IsPlaying==playing)),"playback: ready for "+name);
            if(page.Length>0){await Script(page);await Task.Delay(400);}
            if(!window.IsVisible)Call(window,"ShowScout");
            string before=await State();
            await act();
            bool done=await Reaches(async()=>!core.IsSuspended&&await Paused()==playing);
            // And it stays so: nobody else answers the same order late.
            await Task.Delay(700);
            Check(done&&await Paused()==playing,$"playback: {name} (before {before}; after {await State()})");
        }
        async Task Row(string text){await type(text);await enter();}
        Task Island(){Call(window.FindName("NowPlayingStrip")!,"OnPlayPauseClick",window,new RoutedEventArgs());return Task.CompletedTask;}
        async Task Asleep(Func<Task> act){((WebWidgetPage)Get(small,"page")!).Hide(sleep:true);small.Hide();await Task.Delay(300);Check(await core.TrySuspendAsync(),"playback: the page falls asleep");await act();}
        foreach(bool playing in new[]{true,false})
        {
            string what=playing?"pauses":"goes on",word=playing?"pausa":"reanudar",lie=$"navigator.mediaSession.playbackState='{(playing?"paused":"playing")}'";
            await Try(what+" with the usual command",playing,"",()=>Row("reproduc"));
            await Try(what+" with the order",playing,"",()=>Row(word));
            await Try(what+" with the island",playing,"",Island);
            foreach(var (how,page) in new[]{("a page that ignores Windows",deaf),("a page that leaves it to the browser",plain),("a page that says the opposite",lie)})
            {
                await Try(what+" with the order, "+how,playing,page,()=>Row(word));
                await Try(what+" with the island, "+how,playing,page,Island);
            }
            await Try(what+" with the usual command, its window hidden",playing,"",()=>{small.Hide();return Row("reproduc");});
            await Try(what+" said, its window hidden",playing,"",()=>{small.Hide();Check(window.TryWidgetOrder(playing?"Pausa la música.":"Reanuda la música."),"playback: said, it is understood");return Task.CompletedTask;});
        }
        // A page with a player in sight that is stopped, and the song in another one that it keeps to itself.
        await Script("new Promise(ready=>{const still=document.createElement('audio');still.id='still';still.src='tone.wav';still.onloadedmetadata=ready;document.body.append(still);})");
        await Try("pauses with the order, another player stopped in sight",true,"",()=>Row("pausa"));
        await Try("pauses with the island, another player stopped in sight",true,"",Island);
        await Script("document.getElementById('still').remove()");
        // Asked to pause what is already paused, nothing starts.
        await Script("song.pause()");await Reaches(()=>Task.FromResult(!media.CurrentSnapshot.IsPlaying));
        foreach(string left in new[]{normal,plain})
        {
            await Script(left);
            var said=await window.SetPlayback(false);await Task.Delay(700);
            Check(said==MainWindow.PlaybackAnswer.Nothing&&await Paused(),$"playback: «pausa» with the song already stopped leaves it so ({said}, {await State()})");
        }
        await Script(normal);
        // Another application starts while Windows goes on naming the page, which is stopped: a browser of its own, with a film.
        string other=Directory.CreateTempSubdirectory("scout-other-").FullName;
        WriteTone(other,30);
        File.WriteAllText(Path.Combine(other,"film.html"),"<title>Otra cosa</title><script>const film=new Audio('tone.wav');film.loop=true;navigator.mediaSession.metadata=new MediaMetadata({title:'Otra cosa'});film.play()</script>");
        var manager=await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        bool Sounding()=>manager.GetSessions().Any(one=>one.GetPlaybackInfo()?.PlaybackStatus==Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);
        string Sessions()=>string.Join(", ",manager.GetSessions().Select(one=>one.SourceAppUserModelId+" "+one.GetPlaybackInfo()?.PlaybackStatus))+"; Windows names "+manager.GetCurrentSession()?.SourceAppUserModelId+"; Scout knew "+media.CurrentSnapshot.SourceAppId+" "+media.CurrentSnapshot.PlaybackState;
        Check(await Reaches(()=>Task.FromResult(!Sounding())),"playback: nothing plays before the other application ("+Sessions()+")");
        var start=new System.Diagnostics.ProcessStartInfo("msedge.exe"){UseShellExecute=true};
        foreach(string one in new[]{"--user-data-dir="+Path.Combine(other,"profile"),"--autoplay-policy=no-user-gesture-required","--no-first-run","--no-default-browser-check","--new-window",new Uri(Path.Combine(other,"film.html")).AbsoluteUri})start.ArgumentList.Add(one);
        using(var browser=System.Diagnostics.Process.Start(start)!)
        try
        {
            bool began=false;for(var end=DateTime.UtcNow.AddSeconds(30);!(began=Sounding())&&DateTime.UtcNow<end;)await Task.Delay(50);
            Check(began,"playback: another application plays ("+Sessions()+")");
            await Task.Delay(1500);
            string before=Sessions();Console.WriteLine("INFO playback: "+before);
            var said=await window.SetPlayback(false);
            Check(await Reaches(()=>Task.FromResult(!Sounding()))&&said==MainWindow.PlaybackAnswer.Paused,$"playback: «pausa» stops the other application ({said}; before {before}; after {Sessions()})");
        }
        finally
        {
            try{browser.Kill(entireProcessTree:true);browser.WaitForExit(5000);}catch(InvalidOperationException){}
            await Task.Delay(500);try{Directory.Delete(other,true);}catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
        }
        // The page is again the one that Windows knows of.
        Check(await Reaches(()=>Task.FromResult(media.CurrentSnapshot.Title=="Noche de verano")),"playback: the other one is gone ("+Sessions()+")");
        await Try("half a word is enough",true,"",async()=>{Check(await type("paus") is {IsBest:true,Title:"Pausar la música"},"playback: «paus» already offers to pause");await enter();});
        await Try("two presses in a row are two orders",true,"",async()=>{await Island();await Island();await Task.Delay(1500);Check(!await Paused(),"playback: paused and on again");await Island();});
        await Try("goes on with the usual command, asleep",false,"",()=>Asleep(()=>Row("reproduc")));
        await Try("goes on with the order, asleep",false,"",()=>Asleep(()=>Row("reanudar")));
        await Try("goes on with the island, asleep",false,"",()=>Asleep(Island));
    }
}
internal static partial class Program
{
    [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="IsZoomed")][return:System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]static extern bool PadZoomed(IntPtr window);
}
