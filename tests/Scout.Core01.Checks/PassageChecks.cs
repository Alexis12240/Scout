using Scout.Core;

/// <summary>The excerpt of a result is found in its document although both were read in different ways.</summary>
internal static class PassageChecks
{
    public static void Run(Action<bool, string> check)
    {
        string[] lines = ["El sensor llega el lunes.", .. Enumerable.Repeat("Sin novedad en el turno de la mañana.", 40), "Para calibrar el sensor", "se espera a que el agua", "esté quieta un minuto.", .. Enumerable.Repeat("Sin novedad en el turno de la tarde.", 40)];
        var words = PassageLocator.Find(lines, " … turno de la mañana. Para [calibrar] el [sensor]\nse espera a que el agua … ", "calibrar sensor");
        check(words is { Piece: 41, Asked: true } && lines[41].Substring(words.Start, words.Length) == "calibrar", "A result found by its words leads to them, and not to the first time one of them is written");
        var meaning = PassageLocator.Find(lines, "se espera a que el agua ESTE quieta un minuto", "ajustar manómetro");
        check(meaning is { Piece: 42, Start: 0, Asked: false, First: 42, Last: 43 }, "A result found by its meaning leads to where its text starts, although no word of the search is there");
        check(PassageLocator.Find(["Precios", "el agua se paga en enero", "la luz se paga en marzo"], "[Diapositiva 3]\nla luz se paga en marzo", "luz")?.Piece == 2, "What the index writes between the parts of a document is not looked for in it");
        check(PassageLocator.Find(["uno dos izquierda tres", "cuatro izquierda cinco seis"], "uno dos tres cuatro cinco seis", "seis") is { Piece: 1, Asked: true }, "The text of another column between the lines does not hide the passage");
        check(PassageLocator.Find(lines, "una frase que no está escrita en ningún lado", "frase") is null, "A text that is not there has no place, instead of a false one");
        check(PassageLocator.Find(lines, "", "sensor") is null && PassageLocator.Find([], "algo", "algo") is null, "Without an excerpt or a document there is nothing to find");
    }
}
