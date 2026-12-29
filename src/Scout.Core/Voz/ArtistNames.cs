namespace Scout.Core;

/// <summary>Names of artists that are asked for often. The dictation writes a name by ear, «la bon armado», «cafeta Cuba»,
/// and with that spelling the music pages find something else. It is only a correction: any other name is looked for as it was heard.</summary>
public static class ArtistNames
{
    static readonly string[] Known = """
        Eslabon Armado|Peso Pluma|Junior H|Fuerza Regida|Natanael Cano|Grupo Frontera|Carin León|Christian Nodal|Iván Cornejo|Tito Double P|Xavi|Luis R Conriquez|Gabito Ballesteros|Ángela Aguilar|Pepe Aguilar
        Banda MS|Banda El Recodo|La Arrolladora Banda El Limón|Calibre 50|Grupo Firme|Los Tigres del Norte|Los Tucanes de Tijuana|Ramón Ayala|Intocable|Los Ángeles Azules|Los Ángeles Negros|Los Bukis|Marco Antonio Solís|Los Temerarios|Bronco|Los Dos Carnales|Los Alegres del Barranco|El Fantasma|Julión Álvarez|Gerardo Ortiz|Ariel Camacho|T3R Elemento|DannyLux|Yahritza y su Esencia|Oscar Maydon|Neton Vega
        Vicente Fernández|Alejandro Fernández|José Alfredo Jiménez|Pedro Infante|Javier Solís|Antonio Aguilar|Joan Sebastian|Juan Gabriel|José José|Rocío Dúrcal|Ana Gabriel|Luis Miguel|Selena|Paquita la del Barrio|Jenni Rivera|Lola Beltrán|Chavela Vargas|Natalia Lafourcade|Julieta Venegas|Carla Morrison|Mon Laferte|Silvana Estrada
        Bad Bunny|Karol G|J Balvin|Rauw Alejandro|Feid|Ozuna|Maluma|Anuel AA|Daddy Yankee|Don Omar|Wisin y Yandel|Nicky Jam|Arcángel|Myke Towers|Young Miko|Farruko|Sebastián Yatra|Camilo|Camila|Shakira|Becky G|Rosalía|Bizarrap|Quevedo|Duki|Nathy Peluso|Tokischa|Residente|Calle 13|El Alfa|Romeo Santos|Aventura|Prince Royce|Juan Luis Guerra|Marc Anthony|Celia Cruz|Héctor Lavoe|Rubén Blades|Willie Colón|Carlos Vives|Kevin Kaarl|Humbe|Latin Mafia|Milo J|Kali Uchis|Omar Apollo|Cuco
        Maná|Café Tacvba|Caifanes|Jaguares|Molotov|Zoé|Soda Stereo|Gustavo Cerati|Enanitos Verdes|Los Fabulosos Cadillacs|Hombres G|Héroes del Silencio|Enjambre|Panteón Rococó|El Tri|Division Minúscula|Allison|Porter|Siddhartha|Kinky|Plastilina Mosh|Control Machete|Cartel de Santa|Santa Fe Klan|Alemán|C-Kan|Babasónicos|Andrés Calamaro|Fito Páez|Charly García|Juanes|Aterciopelados|Belanova|Moderatto|Panda|Jesse y Joy|Reik|Sin Bandera|Ha-Ash|Morat|Piso 21|Río Roma|Matisse|Carlos Rivera|Ricardo Arjona|Ricardo Montaner|Chayanne|Ricky Martin|Enrique Iglesias|Julio Iglesias|Alejandro Sanz|Joaquín Sabina|Joan Manuel Serrat|Miguel Bosé|Mecano|La Oreja de Van Gogh|Pablo Alborán|Gloria Trevi|Thalía|Paulina Rubio|Belinda|Danna Paola|RBD|Timbiriche|Kenia OS
        Taylor Swift|Billie Eilish|The Weeknd|Bruno Mars|Coldplay|Ed Sheeran|Adele|Ariana Grande|Dua Lipa|Olivia Rodrigo|Sabrina Carpenter|Harry Styles|Justin Bieber|Lady Gaga|Katy Perry|Rihanna|Beyoncé|Drake|Kendrick Lamar|Travis Scott|Eminem|Kanye West|Post Malone|Tyler, the Creator|Frank Ocean|Mac Miller|SZA|Doja Cat|Lana Del Rey|Imagine Dragons|Maroon 5|OneRepublic|Twenty One Pilots|Arctic Monkeys|The Strokes|Tame Impala|Gorillaz|Radiohead|Muse|The Killers|Paramore|Green Day|Blink-182|My Chemical Romance|Linkin Park|Evanescence|System of a Down|Slipknot|Metallica|Iron Maiden|AC/DC|Guns N' Roses|Nirvana|Pearl Jam|Foo Fighters|Red Hot Chili Peppers|Queen|The Beatles|The Rolling Stones|Pink Floyd|Led Zeppelin|The Doors|Black Sabbath|The Police|The Cure|Depeche Mode|New Order|U2|Bon Jovi|Aerosmith|Scorpions|Journey|Toto|ABBA|Bee Gees|Elton John|David Bowie|Michael Jackson|Madonna|Whitney Houston|Stevie Wonder|Frank Sinatra|Elvis Presley|Bob Marley|Bob Dylan|Fleetwood Mac|Daft Punk|Calvin Harris|David Guetta|Avicii|Skrillex|Deadmau5|Marshmello|The Chainsmokers|Fred again|Laufey|Cigarettes After Sex|The Neighbourhood|TV Girl|Mitski|Hozier|Sam Smith|Shawn Mendes|Selena Gomez|Miley Cyrus|BTS|BLACKPINK|Stray Kids|TWICE|NewJeans|Hans Zimmer|Ludovico Einaudi
        """.Split(['|', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // Said in English or letter by letter, the name written by ear has little to do with its letters.
    static readonly Dictionary<string, string[]> Misheard = new(StringComparer.Ordinal)
    {
        ["Junior H"] = ["juniorhatch", "juniorhutch", "juniorhacha", "juniorhache", "juniorhatchen", "juniorhuts", "juniorhats"], ["Karol G"] = ["caroldi", "karoldi", "carolli", "carolge", "karolge", "caroli", "karolsi", "carollee", "karollee", "carolyi"],
        ["Bad Bunny"] = ["badbani", "batbani", "badban", "barbani", "padbunny", "batmany"], ["Coldplay"] = ["colple", "golple", "colplei", "colplay"], ["Daft Punk"] = ["dafpan", "dapan", "dafpank", "dapunk"], ["Queen"] = ["cuin", "kuin", "quin"],
        ["The Weeknd"] = ["deweekend", "theweekend", "weekend", "elweekend", "dewiken", "deuiken"], ["Café Tacvba"] = ["cafetacuba", "cafetacubana", "cafeatacuba", "cafetaacuba"], ["Rauw Alejandro"] = ["raualejandro", "raulalejandro", "rawalejandro"],
        ["Billie Eilish"] = ["billyeilis", "billyiris", "billyailis", "biliailis"], ["Tito Double P"] = ["titodoblepi", "titodoblep", "titodoblepe", "titodobepi"], ["Xavi"] = ["chavi", "javi", "yavi"], ["Feid"] = ["feit", "ferxxo"]
    };

    static readonly (string Name, string Letters, string Sound)[] Ready = [.. Known.Select(name => (name, DictationText.Letters(name), DictationText.Sound(DictationText.Letters(name))))];

    /// <summary>The artist that was meant, or null when the words are not close enough to any.</summary>
    /// <param name="lostStart">When the verb took the first sound of the name with it, as in «reproduces la bon armado».</param>
    public static string? Meant(string heard, bool lostStart = false)
    {
        string letters = DictationText.Letters(heard);
        if (letters.Length < 2 || letters.Length > 40) return null;
        if (lostStart && (Closest("es" + letters) ?? Closest("s" + letters)) is { } whole) return whole;
        if (Closest(letters) is { } same) return same;
        // «Pon la cafeta Cuba»: what was heard between the verb and the name is not part of it.
        int space = heard.IndexOf(' ');
        return space > 0 && DictationText.Letters(heard[..space]) is "a" or "al" or "el" or "la" or "de" ? Closest(DictationText.Letters(heard[space..])) : null;
    }

    static string? Closest(string letters)
    {
        foreach (var one in Ready)
            if (one.Letters == letters || Misheard.TryGetValue(one.Name, out var wrong) && wrong.Contains(letters)) return one.Name;
        string sound = DictationText.Sound(letters);
        string? best = null;
        int least = int.MaxValue;
        foreach (var one in Ready)
        {
            // A short name is one letter away from too many words, so it has to sound the same.
            int allowed = Math.Min(one.Letters.Length, letters.Length) switch { < 4 => -1, < 8 => 0, < 12 => 2, _ => 3 };
            if (allowed < 0 || Math.Abs(one.Letters.Length - letters.Length) > allowed + 1) continue;
            int distance = Math.Min(DictationText.EditDistance(sound, one.Sound), DictationText.EditDistance(letters, one.Letters));
            if (distance <= allowed && distance < least) (least, best) = (distance, one.Name);
        }

        return best;
    }
}
