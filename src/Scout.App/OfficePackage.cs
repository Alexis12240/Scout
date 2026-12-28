using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using static Scout.OfficeXml;

namespace Scout;

internal readonly record struct Ink(byte A, byte R, byte G, byte B);

/// <summary>The parts of an Office file and what joins them. A part that is not there, is too large or is damaged is null.</summary>
internal sealed class OfficePackage(ZipArchive zip)
{
    const long MostXml = 24 * 1024 * 1024;
    readonly Dictionary<string, XElement?> parts = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Dictionary<string, (string Type, string Target)>> links = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Lets go of a large part that will not be read again.</summary>
    public void Forget(string path) => parts.Remove(path);

    public bool Has(string path) => zip.GetEntry(path) is not null;

    /// <summary>The bytes of a picture of the presentation, or null if it is not there or is too large.</summary>
    public static byte[]? ReadPart(string path, string part, long most = 64 * 1024 * 1024)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        if (zip.GetEntry(part) is not { } entry || entry.Length > most) return null;
        using var from = entry.Open();
        using var bytes = new MemoryStream((int)Math.Min(entry.Length, 1 << 20));
        var buffer = new byte[81920];
        for (int read; (read = from.Read(buffer)) > 0;)
        {
            if (bytes.Length + read > most) return null;
            bytes.Write(buffer, 0, read);
        }
        return bytes.ToArray();
    }

    public XElement? Part(string path)
    {
        if (parts.TryGetValue(path, out var known)) return known;
        XElement? root = null;
        if (zip.GetEntry(path) is { } entry && entry.Length <= MostXml)
            try
            {
                using var stream = entry.Open();
                using var xml = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MostXml, IgnoreComments = true, IgnoreProcessingInstructions = true });
                root = XDocument.Load(xml).Root;
            }
            catch (XmlException) { }
        return parts[path] = root;
    }

    public Dictionary<string, (string Type, string Target)> Links(string path)
    {
        if (links.TryGetValue(path, out var known)) return known;
        var found = new Dictionary<string, (string, string)>();
        int slash = path.LastIndexOf('/');
        string folder = slash < 0 ? "" : path[..slash];
        foreach (var link in Part($"{folder}/_rels/{path[(slash + 1)..]}.rels".TrimStart('/'))?.Elements() ?? [])
            if (link.Attribute("TargetMode")?.Value != "External" && link.Attribute("Id")?.Value is { } id && link.Attribute("Target")?.Value is { } target)
                found[id] = (link.Attribute("Type")?.Value ?? "", Whole(folder, target));
        return links[path] = found;

        static string Whole(string folder, string target)
        {
            if (target.StartsWith('/')) return target[1..];
            var steps = new List<string>(folder.Split('/', StringSplitOptions.RemoveEmptyEntries));
            foreach (string step in target.Split('/', StringSplitOptions.RemoveEmptyEntries))
                if (step == "..") { if (steps.Count > 0) steps.RemoveAt(steps.Count - 1); }
                else if (step != ".") steps.Add(step);
            return string.Join('/', steps);
        }
    }

    public string? Link(string path, string? id) => id is not null && Links(path).TryGetValue(id, out var link) ? link.Target : null;
    public string? LinkOf(string path, string type) => Links(path).Values.Where(l => l.Type.EndsWith(type, StringComparison.Ordinal)).Select(l => l.Target).FirstOrDefault();
    public static string? Relation(XElement e, string name) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == name && a.Name.NamespaceName.Length > 0)?.Value;
}

/// <summary>The colours, fonts and styles of a theme, seen through the colour map of its master.</summary>
internal sealed class OfficeLook
{
    readonly Dictionary<string, Ink> scheme = new();
    readonly XElement? map, styles, fonts;
    public string Path { get; }
    public XElement? TextDefault { get; }

    public OfficeLook(XElement? theme, string path, XElement? map)
    {
        Path = path;
        this.map = map;
        var elements = theme?.Child("themeElements");
        styles = elements?.Child("fmtScheme");
        fonts = elements?.Child("fontScheme");
        TextDefault = theme?.Child("objectDefaults")?.Child("txDef")?.Child("lstStyle");
        foreach (var color in elements?.Child("clrScheme")?.Elements() ?? [])
            if (Color(color) is { } ink) scheme[color.Name.LocalName] = ink;
    }

    public Ink? Scheme(string name)
    {
        string real = map?.Attribute(name)?.Value ?? name switch { "bg1" => "lt1", "tx1" => "dk1", "bg2" => "lt2", "tx2" => "dk2", _ => name };
        return scheme.TryGetValue(real, out var color) ? color : null;
    }

    public string? Font(string face)
    {
        if (!face.StartsWith('+')) return face;
        string? real = fonts?.Child(face.StartsWith("+mj", StringComparison.Ordinal) ? "majorFont" : "minorFont")?.Child("latin")?.Attribute("typeface")?.Value;
        return string.IsNullOrEmpty(real) ? null : real;
    }

    public SlidePaint? StyleFill(int index, Ink? color, Func<XElement, Ink?, SlidePaint?> read)
    {
        var fill = index >= 1001 ? styles?.Child("bgFillStyleLst")?.Elements().ElementAtOrDefault(index - 1001) : index >= 1 ? styles?.Child("fillStyleLst")?.Elements().ElementAtOrDefault(index - 1) : null;
        return fill is null ? null : read(fill, color);
    }

    public XElement? StyleEffects(int index) => index < 1 ? null : styles?.Child("effectStyleLst")?.Elements().ElementAtOrDefault(index - 1)?.Child("effectLst");
    public XElement? StyleLine(int index) => index < 1 ? null : styles?.Child("lnStyleLst")?.Elements().ElementAtOrDefault(index - 1);

    /// <param name="style">What the shape gives where the theme leaves the colour open.</param>
    public Ink? Color(XElement? holder, Ink? style = null)
    {
        foreach (var color in holder?.Elements() ?? [])
        {
            string? value = color.Attribute("val")?.Value;
            Ink? ink = color.Name.LocalName switch
            {
                "srgbClr" => Hex(value),
                "sysClr" => Hex(color.Attribute("lastClr")?.Value) ?? (value == "window" ? new Ink(255, 255, 255, 255) : new Ink(255, 0, 0, 0)),
                "schemeClr" => value == "phClr" ? style : value is null ? null : Scheme(value),
                "scrgbClr" => new Ink(255, Linear(Number(color, "r", 0) / 100000), Linear(Number(color, "g", 0) / 100000), Linear(Number(color, "b", 0) / 100000)),
                "hslClr" => FromHsl(Number(color, "hue", 0) / 21600000, Number(color, "sat", 0) / 100000, Number(color, "lum", 0) / 100000, 255),
                "prstClr" => Named(value),
                _ => null
            };
            if (ink is { } plain) return Changed(plain, color);
        }
        return null;
    }

    static Ink Changed(Ink ink, XElement color)
    {
        foreach (var change in color.Elements())
        {
            double by = Number(change, "val", 100000) / 100000;
            switch (change.Name.LocalName)
            {
                case "alpha": ink = ink with { A = Byte(by * 255) }; break;
                case "alphaMod": ink = ink with { A = Byte(ink.A * by) }; break;
                // White and black are mixed in linear light, as the format asks.
                case "tint": ink = new(ink.A, Linear(1 - (1 - Light(ink.R)) * by), Linear(1 - (1 - Light(ink.G)) * by), Linear(1 - (1 - Light(ink.B)) * by)); break;
                case "shade": ink = new(ink.A, Linear(Light(ink.R) * by), Linear(Light(ink.G) * by), Linear(Light(ink.B) * by)); break;
                case "lumMod" or "lumOff" or "satMod" or "satOff" or "hueMod" or "hueOff":
                {
                    var (h, s, l) = ToHsl(ink);
                    switch (change.Name.LocalName)
                    {
                        case "lumMod": l *= by; break;
                        case "lumOff": l += by; break;
                        case "satMod": s *= by; break;
                        case "satOff": s += by; break;
                        case "hueMod": h *= by; break;
                        default: h += Number(change, "val", 0) / 21600000; break;
                    }
                    ink = FromHsl(h, Math.Clamp(s, 0, 1), Math.Clamp(l, 0, 1), ink.A);
                    break;
                }
                case "gray": { byte g = Byte(0.299 * ink.R + 0.587 * ink.G + 0.114 * ink.B); ink = new(ink.A, g, g, g); break; }
                case "inv": ink = new(ink.A, (byte)(255 - ink.R), (byte)(255 - ink.G), (byte)(255 - ink.B)); break;
            }
        }
        return ink;
    }

    /// <summary>Lighter with a positive number and darker with a negative one, as Excel keeps the shades of a colour.</summary>
    public static Ink Tinted(Ink ink, double tint)
    {
        if (tint == 0) return ink;
        var (h, s, l) = ToHsl(ink);
        return FromHsl(h, s, Math.Clamp(tint < 0 ? l * (1 + tint) : l * (1 - tint) + tint, 0, 1), ink.A);
    }

    static byte Byte(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);
    static double Light(byte value) => value / 255.0 is var c && c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    static byte Linear(double value) => Byte(255 * (value <= 0.0031308 ? value * 12.92 : 1.055 * Math.Pow(value, 1 / 2.4) - 0.055));
    static Ink? Hex(string? text) => text is { Length: 6 } && int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb) ? new Ink(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb) : null;

    static Ink? Named(string? name) => name switch
    {
        "black" => Hex("000000"), "white" => Hex("FFFFFF"), "red" => Hex("FF0000"), "green" => Hex("008000"), "blue" => Hex("0000FF"), "yellow" => Hex("FFFF00"), "orange" => Hex("FFA500"),
        "gray" or "grey" => Hex("808080"), "ltGray" or "lightGray" => Hex("D3D3D3"), "dkGray" or "darkGray" => Hex("A9A9A9"), "purple" => Hex("800080"), "cyan" => Hex("00FFFF"), "magenta" => Hex("FF00FF"),
        "navy" => Hex("000080"), "teal" => Hex("008080"), "maroon" => Hex("800000"), "silver" => Hex("C0C0C0"), "gold" => Hex("FFD700"), "pink" => Hex("FFC0CB"), "brown" => Hex("A52A2A"), _ => null
    };

    static (double H, double S, double L) ToHsl(Ink ink)
    {
        double r = ink.R / 255.0, g = ink.G / 255.0, b = ink.B / 255.0, most = Math.Max(r, Math.Max(g, b)), least = Math.Min(r, Math.Min(g, b)), l = (most + least) / 2, d = most - least;
        if (d == 0) return (0, 0, l);
        double h = most == r ? (g - b) / d + (g < b ? 6 : 0) : most == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h / 6, l > 0.5 ? d / (2 - most - least) : d / (most + least), l);
    }

    static Ink FromHsl(double h, double s, double l, byte alpha)
    {
        h -= Math.Floor(h);
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
        return new(alpha, Third(h + 1 / 3.0), Third(h), Third(h - 1 / 3.0));
        byte Third(double t)
        {
            t -= Math.Floor(t);
            return Byte(255 * (t < 1 / 6.0 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2 / 3.0 ? p + (q - p) * (2 / 3.0 - t) * 6 : p));
        }
    }
}

internal static class OfficeXml
{
    public static double Number(XElement? e, string name, double usual) =>
        double.TryParse(e?.Attribute(name)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : usual;

    /// <summary>The first child of that name, whatever its namespace: a diagram and a strict file use their own.</summary>
    public static XElement? Child(this XElement e, string name) => e.Elements().FirstOrDefault(c => c.Name.LocalName == name);
}

/// <summary>What goes before the paragraphs of a list.</summary>
internal static class OfficeMarks
{
    /// <summary>The marks of the symbol fonts, as letters that any font has.</summary>
    public static (string, string?) Symbol(char mark, string font)
    {
        char low = (char)(mark >= 0xF000 ? mark - 0xF000 : mark);
        if (font.StartsWith("Wingdings", StringComparison.OrdinalIgnoreCase)) return (low switch { '§' => "▪", 'Ø' => "➢", 'ü' => "✓", 'v' => "❖", 'q' => "❑", 'n' => "■", 'l' => "●", 'à' => "→", 'û' => "✗", 'o' => "□", _ => "•" }, null);
        if (font.StartsWith("Symbol", StringComparison.OrdinalIgnoreCase)) return (low is '·' ? "•" : low is '-' ? "−" : low.ToString(), null);
        return (mark.ToString(), font.StartsWith('+') ? null : font);
    }

    public static string Number(string kind, int number) => kind switch
    {
        "lowerLetter" => Letters(number).ToLowerInvariant(),
        "upperLetter" => Letters(number),
        "lowerRoman" => Roman(number).ToLowerInvariant(),
        "upperRoman" => Roman(number),
        "decimalZero" => number.ToString("00", CultureInfo.InvariantCulture),
        "ordinal" => number.ToString(CultureInfo.InvariantCulture) + "º",
        _ => number.ToString(CultureInfo.InvariantCulture)
    };

    static string Letters(int n) { string s = ""; for (; n > 0; n = (n - 1) / 26) s = (char)('A' + (n - 1) % 26) + s; return s; }
    static string Roman(int n)
    {
        string s = "";
        foreach (var (value, sign) in new[] { (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I") })
            for (; n >= value && s.Length < 32; n -= value) s += sign;
        return s;
    }
}
