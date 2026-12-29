using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace Scout;

/// <summary>A font of Windows, as the pages of Word need it: its measures and its letters.</summary>
internal sealed class PageFont(GlyphTypeface glyphs, double ascent, double line) : IPageFont
{
    readonly Dictionary<int, double> known = [];

    public GlyphTypeface Glyphs => glyphs;
    public double Ascent => ascent;
    public double Line => line;

    public ushort? Glyph(int letter)
    {
        var map = glyphs.CharacterToGlyphMap;
        if (map.TryGetValue(letter, out ushort glyph)) return glyph;
        // The fonts made of symbols keep theirs in a part of their own.
        if (glyphs.Symbol && letter < 256 && map.TryGetValue(0xF000 + letter, out glyph)) return glyph;
        return letter switch { 0xA0 or 0x2002 or 0x2003 or 0x2009 or 0x202F when map.TryGetValue(' ', out glyph) => glyph, 0x2011 when map.TryGetValue('-', out glyph) => glyph, _ => null };
    }

    public double Advance(int letter)
    {
        // The pages are laid out by one thread at a time, but what is drawn asks too.
        lock (known)
        {
            if (!known.TryGetValue(letter, out double wide)) known[letter] = wide = Glyph(letter) is { } glyph ? glyphs.AdvanceWidths[glyph] : -1;
            return wide;
        }
    }
}

/// <summary>The fonts of a document. One that is not in this computer gives way to the one that Scout uses for the rest.</summary>
internal sealed class PageFonts : IPageFonts
{
    // Between them they have the symbols and most of the scripts that are written from left to right.
    static readonly string[] Helpers = ["Segoe UI", "Segoe UI Symbol", "Cambria Math", "Segoe UI Emoji", "Microsoft YaHei", "Yu Gothic", "Malgun Gothic", "Arial Unicode MS", "Arial"];
    readonly Dictionary<(string, bool, bool), PageFont?> faces = [];

    public IPageFont Face(string? name, bool bold, bool italic) =>
        Find(Known(name), bold, italic) ?? Find("Segoe UI", bold, italic) ?? Find("Arial", bold, italic) ?? throw new NotSupportedException("There is no font to draw with.");

    public IPageFont Other(int letter, bool bold, bool italic)
    {
        foreach (string helper in Helpers)
            if (Find(helper, bold, italic) is { } font && font.Advance(letter) >= 0) return font;
        return Face(null, bold, italic);
    }

    static string Known(string? name) => name switch
    {
        null or "" => "Segoe UI",
        "Helvetica" or "Arial MT" or "ArialMT" => "Arial",
        "Times" => "Times New Roman",
        "Courier" => "Courier New",
        _ => name.IndexOfAny(['#', '/', '\\', ':', '%', ',']) >= 0 ? "Segoe UI" : name
    };

    PageFont? Find(string name, bool bold, bool italic)
    {
        if (faces.TryGetValue((name, bold, italic), out var known)) return known;
        // A family that is not there would leave its measures to another one, and its letters too.
        var family = new FontFamily(name + ", Segoe UI");
        var face = new Typeface(family, italic ? FontStyles.Italic : FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        return faces[(name, bold, italic)] = face.TryGetGlyphTypeface(out var glyphs) ? new(glyphs, family.Baseline, family.LineSpacing) : null;
    }
}
