using System.Linq;

namespace Scout.VoiceTrial;

/// <param name="Say">What the person reads aloud. «…» is a pause of about two seconds.</param>
/// <param name="Wanted">The same, asked for plainly: what Scout should end up doing. Null when it is not an order and nothing should be done.</param>
/// <param name="Keys">The words that cannot be missed, each with the ways of writing it that are right.</param>
internal sealed record Phrase(string Id, string Group, string Say, string? Wanted, string[] Keys, string? Hint = null);

internal static class Phrases
{
    internal const string Plain = "Órdenes de siempre", Names = "Nombres en inglés y artistas", Numbers = "Números y horas", Pauses = "Pausas a media frase",
        Changes = "Te corriges a media frase", Loose = "Como se habla de verdad", NotOrders = "Frases que no son órdenes", Music = "Con música sonando";

    /// <summary>What is said before each part, on its own screen.</summary>
    internal static readonly (string Group, string Tell)[] Groups =
    [
        (Plain, "Habla como le hablas siempre a Scout."),
        (Names, "Di los nombres como los dices tú, sin exagerar el inglés."),
        (Numbers, "A tu ritmo normal."),
        (Pauses, "Donde veas tres puntos, cállate unos dos segundos y luego termina la frase."),
        (Changes, "Lee la frase completa, con el error y la corrección, como si te hubieras equivocado de verdad."),
        (Loose, "Cada frase dice cómo decirla: rápido, bajito, de lejos o con titubeos."),
        (NotOrders, "Suenan parecido a una orden, pero Scout no debería hacer nada con ellas."),
        (Music, "Pon una canción en esta computadora o en el celular, a volumen normal, y déjala sonando."),
    ];

    internal static readonly Phrase[] All =
    [
        new("a1", Plain, "Abre Spotify", "abre Spotify", ["spotify"]),
        new("a2", Plain, "Sube el volumen al setenta", "sube el volumen al setenta", ["volumen", "70"]),
        new("a3", Plain, "Siguiente canción", "siguiente canción", ["siguiente", "cancion"]),
        new("a4", Plain, "Busca el contrato de renta en mis documentos", "busca el contrato de renta en mis documentos", ["contrato", "renta", "documentos"]),
        new("a5", Plain, "Pon un temporizador de diez minutos", "pon un temporizador de diez minutos", ["temporizador", "10"]),
        new("a6", Plain, "Activa el modo oscuro", "activa el modo oscuro", ["activa", "oscuro"]),
        new("a7", Plain, "Cancela la alarma", "cancela la alarma", ["cancela", "alarma"]),

        new("b1", Names, "Abre Visual Studio Code", "abre Visual Studio Code", ["visual studio code"]),
        new("b2", Names, "Abre WhatsApp", "abre WhatsApp", ["whatsapp"]),
        new("b3", Names, "Abre Google Chrome", "abre Google Chrome", ["chrome"]),
        new("b4", Names, "Abre Outlook", "abre Outlook", ["outlook"]),
        new("b5", Names, "Pon Blinding Lights en Spotify", "pon Blinding Lights en Spotify", ["blinding lights", "spotify"]),
        new("b6", Names, "Reproduce a Eslabon Armado en YouTube Music", "reproduce a Eslabon Armado en YouTube Music", ["eslabon armado", "youtube music"]),
        new("b7", Names, "Pon a The Weeknd en Apple Music", "pon a The Weeknd en Apple Music", ["the weeknd|the weekend", "apple music"]),
        new("b8", Names, "Busca lo fi hip hop en YouTube", "busca lo fi hip hop en YouTube", ["lofi|lo fi", "hip hop", "youtube"]),

        new("c1", Numbers, "Recuérdame a las siete y cuarto de la tarde tomar la pastilla", "recuérdame a las siete y cuarto de la tarde tomar la pastilla", ["7 y cuarto|7:15|7 15", "tarde", "pastilla"]),
        new("c2", Numbers, "Pon una alarma a las seis cuarenta de la mañana", "pon una alarma a las seis cuarenta de la mañana", ["alarma", "6 40|6:40", "manana"]),
        new("c3", Numbers, "Sube el brillo al ochenta y cinco", "sube el brillo al ochenta y cinco", ["brillo", "85"]),
        new("c4", Numbers, "¿Cuánto es trescientos veinte entre dieciséis?", "¿cuánto es trescientos veinte entre dieciséis?", ["320", "entre", "16"]),
        new("c5", Numbers, "Recuérdame el quince de enero pagar la renta", "recuérdame el quince de enero pagar la renta", ["15", "enero", "renta"]),
        new("c6", Numbers, "Adelanta cuarenta y cinco segundos", "adelanta cuarenta y cinco segundos", ["adelanta", "45", "segundos"]),

        new("d1", Pauses, "Recuérdame mañana a las nueve… llamar al doctor", "recuérdame mañana a las nueve llamar al doctor", ["manana", "9", "doctor"]),
        new("d2", Pauses, "Abre… Visual Studio Code", "abre Visual Studio Code", ["visual studio code"]),
        new("d3", Pauses, "Pon música de Caifanes… en Spotify", "pon música de Caifanes en Spotify", ["caifanes", "spotify"]),
        new("d4", Pauses, "Baja el volumen… al veinte", "baja el volumen al veinte", ["volumen", "20"]),
        new("d5", Pauses, "Anota que… el taller cierra a las seis", "anota que el taller cierra a las seis", ["taller", "cierra", "6"]),

        new("e1", Changes, "Pon a Molotov, no, mejor a Caifanes en Spotify", "pon a Caifanes en Spotify", ["caifanes", "spotify"]),
        new("e2", Changes, "Sube el volumen al cincuenta, perdón, al setenta", "sube el volumen al setenta", ["volumen", "70"]),
        new("e3", Changes, "Abre Word, no, abre Excel", "abre Excel", ["excel"]),
        new("e4", Changes, "Recuérdame a las cinco, no, a las seis llamar a mi mamá", "recuérdame a las seis llamar a mi mamá", ["6", "mama"]),
        new("e5", Changes, "Pon un temporizador de diez, digo, de quince minutos", "pon un temporizador de quince minutos", ["temporizador", "15"]),
        new("e6", Changes, "Busca fotos de la playa, no, de la boda", "busca fotos de la boda", ["fotos", "boda"]),
        new("e7", Changes, "Baja el brillo, digo, el volumen al treinta", "baja el volumen al treinta", ["volumen", "30"]),

        new("f1", Loose, "Eh, este, abre el, abre el Excel", "abre Excel", ["excel"], "Con titubeos, como si lo fueras pensando"),
        new("f2", Loose, "Oye, me puedes poner, este, música de Shakira en Spotify", "pon música de Shakira en Spotify", ["shakira", "spotify"], "Con titubeos"),
        new("f3", Loose, "Pon pausa y baja el volumen al veinte", "pon pausa y baja el volumen al veinte", ["pausa", "volumen", "20"], "Lo más rápido que puedas"),
        new("f4", Loose, "Recuérdame en veinte minutos sacar la ropa", "recuérdame en veinte minutos sacar la ropa", ["20", "minutos", "ropa"], "Rápido, comiéndote un poco las letras"),
        new("f5", Loose, "Abre la carpeta de descargas", "abre la carpeta de descargas", ["carpeta", "descargas"], "Bajito, como si alguien durmiera al lado"),
        new("f6", Loose, "Sube el volumen al sesenta", "sube el volumen al sesenta", ["volumen", "60"], "Aléjate unos dos metros, dila y vuelve"),

        new("g1", NotOrders, "La canción que pusieron ayer en la fiesta no me gustó", null, ["cancion", "fiesta", "gusto"]),
        new("g2", NotOrders, "Mañana te aviso si abre la tienda", null, ["aviso", "tienda"]),
        new("g3", NotOrders, "Ayer me recordaste cerrar la puerta", null, ["recordaste", "puerta"]),

        new("h1", Music, "Abre WhatsApp", "abre WhatsApp", ["whatsapp"]),
        new("h2", Music, "Sube el volumen al setenta", "sube el volumen al setenta", ["volumen", "70"]),
        new("h3", Music, "Pon Blinding Lights en Spotify", "pon Blinding Lights en Spotify", ["blinding lights", "spotify"]),
        new("h4", Music, "Recuérdame a las siete y cuarto de la tarde tomar la pastilla", "recuérdame a las siete y cuarto de la tarde tomar la pastilla", ["7 y cuarto|7:15|7 15", "pastilla"]),
        new("h5", Music, "Siguiente canción", "siguiente canción", ["siguiente", "cancion"]),
        new("h6", Music, "Pausa la música", "pausa la música", ["pausa", "musica"]),
    ];

    /// <summary>The ones the window asks for: how the first word is heard, with «pon» in half of them. Together they take three minutes.</summary>
    internal static readonly Phrase[] Asked = [.. All.Where(one => one.Id is "a1" or "a2" or "a4" or "a5" or "a7" or "b1" or "b5" or "b6" or "b7" or "c1" or "c2" or "c5" or "d3" or "e1" or "e7" or "f3")];
}
