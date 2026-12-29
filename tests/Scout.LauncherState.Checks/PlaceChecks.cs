using System;
using System.Linq;
using Scout;

/// <summary>Where a window goes, in the ways people say it and in the ways the dictation hears it.</summary>
internal static class PlaceChecks
{
    internal static void Run(Action<bool,string> check)
    {
        foreach(var (command,said) in new (string,string[])[]
        {
            ("window-snap-right",["ponlo a la derecha","Ponla a la derecha.","mándalo a la derecha","muévelo a la derecha","muévela hacia la derecha","pásalo a la derecha","llévalo al lado derecho","ponlo del lado derecho","ponlo en el lado derecho de la pantalla","ponlo en la mitad derecha","ponlo a mano derecha",
                "acomódalo a la derecha","déjalo a la derecha","hazlo a la derecha","ábrelo a la derecha","ponlo aquí a la derecha","ponlo más a la derecha","ahora ponlo a la derecha","mejor a ver ponlo a la derecha","¿puedes ponerlo a la derecha?","¿me lo puedes poner a la derecha?","¿lo puedes mover a la derecha?","quiero que lo pongas a la derecha",
                "necesito que lo mandes a la derecha","oye Scout, ponlo a la derecha por favor","ponme esta ventana a la derecha","pon la ventana del lado derecho","esta ventana a la derecha","la ventana a la derecha","pon esto a la derecha","mueve a la derecha","pon la pantalla a la derecha","pon la ventana que tengo abierta a la derecha","no, ponlo a la derecha","move it to the right","put this on the right side",
                // As the dictation hears it.
                "pon lo a la derecha","con lo a la derecha","por lo a la derecha","ponlos a la derecha","ponle a la derecha","ponlo a la de hecha","ponlo a la derrecha","ponlo a la derecho","ponlo derecha","nuévelo a la derecha","mueble a la derecha","mandado a la derecha","mándala a la derecha","polo a la derecha"]),
            ("window-snap-left",["ponlo a la izquierda","mándala al lado izquierdo","muévelo a la mitad izquierda","quiero que la pongas del lado izquierdo","ponlo a la isquierda","ponlo a la es quierda","ponlo a la y quierda","ponlo a mano izquierda"]),
            ("window-maximize",["maximízalo","maximízala","ponlo en pantalla completa","ponla en grande","hazla más grande","agrándala"]),("window-minimize",["minimízalo","minimízala","escóndela"]),("window-restore",["restáurala"])
        })
            foreach(string text in said)check(WidgetOrders.Parse(text) is {Order:WidgetOrder.Command,Whole:true} asked&&asked.Value==command,$"place: «{text}» is {command} ({WidgetOrders.Parse(text)})");
        foreach(string text in new[]{"pásalo a la otra pantalla","ponlo en la otra pantalla","mándala al otro monitor"})check(WidgetOrders.Parse(text)?.Order==WidgetOrder.OtherScreen,$"place: «{text}» is the other screen ({WidgetOrders.Parse(text)})");
        foreach(var (value,said) in new (string,string[])[]
        {
            ("right|chrome",["Chrome a la derecha","Chrome del lado derecho","Chrome en la mitad derecha","pon Chrome del lado derecho","ponme Chrome a la derecha","¿puedes poner Chrome a la derecha?","¿me puedes poner el Chrome a la derecha?","quiero que pongas Chrome a la derecha","que Chrome a la derecha","pon a la derecha Chrome","manda a la derecha la ventana de Chrome",
                "abre Chrome a la derecha","ábreme Chrome del lado derecho","pon Chrome derecha","pon Chrome a mano derecha","pon Chrome en el lado derecho de la pantalla","mueve Chrome hacia la derecha","ahora manda Chrome para la derecha","con Chrome a la derecha","una Chrome a la derecha","nueve Chrome a la derecha","pon Chrome a la de hecha","la ventana de Chrome a la derecha","Abre Chrome a la derecha.","ábreme el Chrome a la derecha","abre a la derecha Chrome","inicia Chrome a la derecha","ejecuta Chrome a la derecha","lanza Chrome a la derecha","quiero que abras Chrome a la derecha","¿puedes abrir Chrome a la derecha?","muéstrame Chrome a la derecha","trae Chrome a la derecha","abren Chrome a la derecha","hable Chrome a la derecha","open Chrome on the right","put Chrome on the right"]),
            ("left|visual studio code",["Visual Studio Code a la izquierda","acomoda Visual Studio Code en la mitad izquierda","pon Visual Studio Code a la isquierda"]),
            ("maximize|chrome",["pon Chrome en grande","abre Chrome en pantalla completa","pon en pantalla completa Chrome","quiero que pongas Chrome en pantalla completa"]),("other|word",["ponme Word en la otra pantalla","abre Word en la otra pantalla","abre Word en el otro monitor","abre Word en la segunda pantalla","abre en la otra pantalla Word","inicia Word en la otra pantalla","Word en la otra pantalla","open Word on the other screen"])
        })
            foreach(string text in said)check(WidgetOrders.Parse(text) is {Order:WidgetOrder.Arrange,Whole:true} asked&&asked.Value==value,$"place: «{text}» is {value} ({WidgetOrders.Parse(text)})");
        // They stay searches, or what they were.
        foreach(string text in new[]{"a la derecha","derecha","derecho","mitad del libro","libro de derecho","apuntes de derecho penal","ponlo","pon de hecho Chrome","no lo pongas a la derecha","derechos humanos","mano derecha.jpg","lado derecho","ponlo a las 9","pon música","pon a Shakira","pasa la canción","giro a la derecha.docx","lo de la derecha","abre el contrato","abre la derecha","muestra de tela","inicia sesión"})
            check(WidgetOrders.Parse(text) is not {} other||other.Order!=WidgetOrder.Arrange&&other.Value is not ("window-snap-left" or "window-snap-right"),$"place: «{text}» moves nothing ({WidgetOrders.Parse(text)})");

        string[] names=["Google Chrome","Word","Excel"];
        var plan=new OrderPlan(name=>names.Any(one=>one.Contains(name,StringComparison.OrdinalIgnoreCase)));
        foreach(var (text,steps) in new (string,string)[]
        {
            ("abre Chrome y ponlo a la derecha","abre Chrome|pon chrome a la derecha"),("Abre Word y luego maximízalo","Abre Word|maximiza word"),("pon Chrome a la izquierda y Word a la derecha","pon Chrome a la izquierda|Word a la derecha"),
            ("Chrome a la izquierda y Word a la derecha","Chrome a la izquierda|Word a la derecha"),("cambia a Word y mándalo a la izquierda","cambia a Word|pon word a la izquierda"),("abre Chrome y Word a la derecha","abre Chrome|Word a la derecha"),("abre Chrome a la izquierda y Word a la derecha","abre Chrome a la izquierda|Word a la derecha"),("abre Word y pon la ventana a la derecha","abre Word|pon la ventana a la derecha"),("sube el volumen y ponlo a la derecha","sube el volumen|ponlo a la derecha")
        })
            check(plan.Parse(text,DateTime.Now) is {} asked&&string.Equals(string.Join('|',asked.Steps),steps,StringComparison.OrdinalIgnoreCase),$"place: «{text}» is {steps} ({(plan.Parse(text,DateTime.Now) is {} got?string.Join('|',got.Steps):"none")})");
        foreach(string text in new[]{"puente a la izquierda","mudanza a la derecha","giro a la derecha"})check(!plan.Known(text),$"place: «{text}», with nothing called that, is a search");
        check(plan.Known("Chrome a la derecha")&&WidgetOrders.NamesApplication("pon crum a la derecha")=="crum"&&WidgetOrders.NamesApplication("puente a la derecha") is null,"place: with a verb it can only be a window; without it, only when there is one");
        string longest="quiero que me pongas la ventana de presupuesto anual y contrato de la oficina, a la d";
        plan.Parse(longest,DateTime.Now);
        var clock=System.Diagnostics.Stopwatch.StartNew();
        for(int time=0;time<50;time++)plan.Parse(longest,DateTime.Now);
        double each=clock.Elapsed.TotalMilliseconds/50;
        check(each<40,$"place: a long sentence is read between two keys ({each:0.0} ms)");
        check(WidgetOrders.MayGoOn("pon Chrome")&&WidgetOrders.MayGoOn("Quiero que pongas Word")&&!WidgetOrders.MayGoOn("abre Chrome"),"place: after «pon Chrome» the side may still come");
    }
}
