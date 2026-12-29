using System;
using System.Linq;
using Scout;

/// <summary>What is offered when the words are no order, and above all what is left alone.</summary>
internal static class GuessChecks
{
    static readonly string[] Names=["Google Chrome","Word","Excel","Visual Studio Code","Spotify","WhatsApp"];
    static readonly OrderPlan Plan=new(name=>Names.Any(one=>one.Contains(name,StringComparison.OrdinalIgnoreCase)));
    static readonly OrderGuess Guess=new(text=>Plan.Known(text)&&(WidgetOrders.NamesApplication(text) is not {} named||Names.Any(one=>one.Contains(named,StringComparison.OrdinalIgnoreCase))));

    internal static void Run(Action<bool,string> check)
    {
        foreach(var (heard,meant) in new[]
        {
            ("Masivisa crom.","maximiza Google Chrome"),("Maximisa el crom","maximiza Google Chrome"),("Masimiza Chrome","maximiza Chrome"),("Minimisa guord","minimiza Word"),("Minimice Exel","minimiza Excel"),
            ("Zube el volumen","sube el volumen"),("Baja el briyo","baja el brillo"),("Suve el bolumen al 30","sube el volumen al 30"),
            ("Bacía la papelera","vacía la papelera"),("Vacía la papalera","vacía la papelera"),("Pausa la múzica","pausa la música"),("Actíba el bluetooth","activa el bluetooth"),("Siguente canción","siguiente canción"),
            ("Toma una kaptura","toma una captura"),("Pon crom a la izkierda","pon Google Chrome a la izquierda"),("Cansela el temporisador","cancela el temporizador")
        })
            check(Guess.Of(heard,Names)==meant,$"guess: «{heard}» is «{meant}» ({Guess.Of(heard,Names)})");
        check(OrderGuess.Asked("maximiza Google Chrome")=="Maximizar Google Chrome"&&OrderGuess.Asked("sube el volumen al 30")=="Subir el volumen al 30"&&OrderGuess.Asked("vacía la papelera")=="Vaciar la papelera","guess: it is asked back as a question would be");
        check(OrderGuess.Answer("Sí.")==GuessAnswer.Yes&&OrderGuess.Answer("Sí, por favor.")==GuessAnswer.Yes&&OrderGuess.Answer("No, gracias.")==GuessAnswer.No&&OrderGuess.Answer("Búscalo.")==GuessAnswer.Search&&OrderGuess.Answer("abre Word") is null&&OrderGuess.Answer("") is null,"guess: the answers by voice");
        foreach(string text in new[]
        {
            "presupuesto 2026","fotos de la playa","contrato de arrendamiento","cierre de mes","pausas activas","notas de clase","bajas por maternidad","manual de usuario","baja california","subida de precios","abril 2026","abrigo rojo","sobre chrome",
            "reporte de ventas chrome","minutas de la junta","minuta marzo","apagón en monterrey","cambios de turno","musica para dormir","pan de muerto receta","ponencia final","por que llueve","para mama","anteriores ventas","tomate verde",
            "activos fijos","libertad de prensa","reinado de carlos","suspensión de labores","recuerdos de familia","informe.docx final","C:\\Temp\\sube","maximiza","quijote de la mancha","mueble de cocina","mudanza a la derecha","menos volumen de ventas",
            "cancelación de contrato","reproductor de música","puente a la izquierda","con música","maximiza Chrome","sube el volumen","cerrajero en puebla","vacuna covid","vacaciones en la playa","muestras de tela","mandado del lunes","actual indice de precios"
        })
            check(Guess.Of(text,Names) is null,$"guess: «{text}» is left alone ({Guess.Of(text,Names)})");
    }
}
