using Scout;
using Scout.Core;

/// <summary>What is said while thinking: corrections, doubts and repetitions. As the live engine writes them, almost without commas, and as the larger one does.</summary>
static class RepairChecks
{
    static readonly string[] Apps=["Spotify","WhatsApp","Bloc de notas","Word","Excel","Visual Studio Code","Google Chrome","Antigravity","Outlook"];

    static readonly (string Said,string Meant)[] Mended=
    [
        ("Pon a Molotov, no, mejor a Caifanes en Spotify","Pon a Caifanes en Spotify"),("Pon a Molotov no mejor a Caifanes en Spotify","Pon a Caifanes en Spotify"),("Pon a Molotov en Spotify, no, a Caifanes","Pon a Caifanes en Spotify"),
        ("Pon a Molotov en Spotify no en Apple Music","Pon a Molotov en Apple Music"),("Pon a Molotov no a Caifanes no a Zoé en Spotify","Pon a Zoé en Spotify"),("Reproduce Afuera, no, mejor Viento en Spotify","Reproduce Viento en Spotify"),
        ("Sube el volumen al cincuenta, perdón, al setenta","Sube el volumen al setenta"),("Sube el volumen al cincuenta perdón al setenta","Sube el volumen al setenta"),("Sube el volumen al 50, no, al 70.","Sube el volumen al 70"),
        ("Sube el volumen al cincuenta no setenta","Sube el volumen al setenta"),("Baja el brillo, digo, el volumen al treinta","Baja el volumen al treinta"),("Baja el brillo digo el volumen al treinta","Baja el volumen al treinta"),
        ("Abre Word, no, abre Excel","abre Excel"),("Abre Word no abre Excel","abre Excel"),("Abre Word, no, mejor Excel","Abre Excel"),("Abre Word, digo, Excel","Abre Excel"),("Abre Word no espera abre Outlook","abre Outlook"),
        ("Recuérdame a las cinco, no, a las seis llamar a mi mamá","Recuérdame a las seis llamar a mi mamá"),("Recuérdame a las cinco no a las seis llamar a mi mamá","Recuérdame a las seis llamar a mi mamá"),
        ("Recuérdame a las cinco llamar a mi mamá, no, a las seis","Recuérdame a las seis llamar a mi mamá"),("Recuérdame en diez minutos, digo, en veinte minutos sacar la ropa","Recuérdame en veinte minutos sacar la ropa"),
        ("Pon una alarma a las seis, perdón, a las siete y media","Pon una alarma a las siete y media"),
        ("Recuérdame mañana a las tres, perdón, a las cuatro ir al banco","Recuérdame mañana a las cuatro ir al banco"),("Recuérdame el lunes a las tres no a las cuatro ir al banco","Recuérdame el lunes a las cuatro ir al banco"),("Recuérdame hoy a las tres, no, mañana a las cuatro ir al banco","Recuérdame mañana a las cuatro ir al banco"),
        ("Recuérdame el lunes no el martes pagar la renta","Recuérdame el martes pagar la renta"),
        ("Sube el volumen al ochenta, no, mejor bájalo al veinte","baja el volumen al veinte"),("Siguiente canción, no, la anterior","la anterior"),("Adelanta treinta segundos, digo, cuarenta","Adelanta cuarenta segundos"),("Pues, eh, pon, este, pon pausa","pon pausa"),
        ("Cierra Chrome, no, Word","Cierra Word"),("Abre la carpeta de documentos, no, de descargas","Abre la carpeta de descargas"),
        ("Pon un temporizador de diez, digo, de quince minutos","Pon un temporizador de quince minutos"),("Pon un temporizador de diez minutos, digo, quince","Pon un temporizador de quince minutos"),("Pon un temporizador de diez segundos no quince","Pon un temporizador de quince segundos"),
        ("Busca fotos de la playa, no, de la boda","Busca fotos de la boda"),("Busca fotos de la playa no de la boda","Busca fotos de la boda"),
        ("Eh, este, abre el, abre el Excel","abre el Excel"),("E este abre el abre el Excel","abre el Excel"),("E este abre él abre el Excel","abre el Excel"),("Este abre el abre el Excel","abre el Excel"),("Abre abre WhatsApp","abre WhatsApp"),("Eh sube el el volumen al veinte","sube el volumen al veinte"),
        ("Oye, me puedes poner, este, música de Shakira en Spotify","Oye, me puedes poner, música de Shakira en Spotify"),("Oye me puedes poner este música de Shakira en Spotify","Oye me puedes poner música de Shakira en Spotify"),("Oye, ¿puedes poner este música de Shakira en Spotify?","Oye, ¿puedes poner música de Shakira en Spotify?"),
    ];

    /// <summary>They have the same words, and nothing was corrected.</summary>
    static readonly string[] Left=
    [
        "Pon No me doy por vencido en Spotify","Pon La que no me gusta en Spotify","Reproduce Perdón de Camilo Sesto en Spotify","Pon lo mejor de Queen en Spotify","Reproduce Te digo adiós en Spotify","Pon Pido perdón en Spotify","Pon Bla bla bla en Spotify","Pon La la la de Shakira en Spotify",
        "Pon la canción No te apartes de mí en Spotify","Pon Ya no sé qué hacer conmigo en Spotify","Reproduce Mejor que a ti me va en Spotify","Pon Eres mi bien, no me dejes en Spotify",
        "Anota que Juan no viene, mejor Pedro","Anota comprar pan, no, mejor tortillas","Recuérdame a las cinco decirle a Ana que no voy","Recuérdame a las cinco decirle a Ana que no a las seis","Recuérdame mañana pedir perdón a Luis","Recuérdame comprar leche no de la light",
        "Busca por qué no abre Excel","Reproduce El amor no el dolor en Spotify","Reproduce Ella no es tuya en Spotify","Pon Digo lo que pienso de Calle 13 en Spotify","Vacía la papelera no","Abre este archivo","Abre WhatsApp","Sube el volumen al setenta","Busca el mejor contrato","Busca el documento que no terminé","Pon pausa y baja el volumen al veinte","No abras nada","Mañana no, mejor el jueves","La canción que pusieron ayer no me gustó","Por qué no abre Word","Cierra Chrome",
        "A ver WhatsApp","Mejor a las 9","No, mejor que diga pagar la luz","No, ponlo a la derecha","No","No, búscalo","Sí","Pon Perdón de Maná en Spotify",
        "Recuérdame a las siete y cuarto de la tarde tomar la pastilla","Abre","Sube el volumen al cincuenta no",""
    ];

    internal static void Run(Action<bool,string> check)
    {
        foreach(var (said,meant) in Mended){string got=SpokenRepair.Clean(said,Apps);check(got.TrimEnd('.')==meant,$"repair: «{said}» → «{got}»");}
        foreach(string said in Left){string got=SpokenRepair.Clean(said,Apps);check(got==said,$"repair: «{said}» is left alone → «{got}»");}
        // The larger model opens the question after the call.
        var now=new DateTime(2026,12,29,12,0,0);
        check(MusicOrder.Parse("Oye, ¿me puedes poner música de Shakira en Spotify?")==MusicOrder.Parse("Oye, me puedes poner música de Shakira en Spotify"),"question after the call: music");
        check(ReminderText.Parse("Oye, ¿me puedes recordar a las siete tomar la pastilla?",now) is {What:"Tomar la pastilla",At:not null},$"question after the call: reminder ({ReminderText.Parse("Oye, ¿me puedes recordar a las siete tomar la pastilla?",now)})");
        check(WidgetOrders.Parse("Oye, ¿puedes buscar en internet recetas de mole?")==WidgetOrders.Parse("Oye, puedes buscar en internet recetas de mole?"),"question after the call: search");
        Console.WriteLine($"repairs: {Mended.Length} mended, {Left.Length} left alone");
    }
}
