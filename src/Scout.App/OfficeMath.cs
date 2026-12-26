using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace Scout;

/// <summary>
/// A formula of Word written in one line, with its powers above and its subscripts below. It knows nothing of the screen.
/// A fraction is a/b, a root carries its sign and a matrix goes between brackets, so what is copied can still be read.
/// </summary>
internal static class OfficeMath
{
    /// <param name="Raised">1 above the line, -1 below it.</param>
    internal readonly record struct Piece(string Text, int Raised, bool Italic);

    public static IReadOnlyList<Piece> Pieces(XElement math)
    {
        var found = new List<Piece>();
        Walk(math, found, 0, false);
        return found;
    }

    static void Walk(XElement? holder, List<Piece> into, int raised, bool upright, int depth = 0)
    {
        if (holder is null || depth > 40) return;
        void Go(XElement? inner, int at, bool plain = false) => Walk(inner, into, at, upright || plain, depth + 1);
        void Say(string text) => Add(into, text, raised, true);
        void Raise(XElement? inner, int way)
        {
            string flat = Flat(inner);
            if (flat.Length == 0) return;
            if (raised == 0) { Go(inner, way); return; }
            // Only one step up or down can be seen; the next one is written.
            Say(way > 0 ? "^" : "_");
            Group(inner);
        }
        void Group(XElement? inner)
        {
            bool alone = Flat(inner) is var flat && (flat.Length <= 1 || flat.All(char.IsDigit));
            if (!alone) Say("(");
            Go(inner, raised);
            if (!alone) Say(")");
        }

        foreach (var item in holder.Elements())
        {
            string? Mark(string name) => item.Child(item.Name.LocalName + "Pr")?.Child(name)?.Attributes().FirstOrDefault(a => a.Name.LocalName == "val")?.Value;
            bool Is(string name) => item.Child(item.Name.LocalName + "Pr")?.Child(name) is not null && Mark(name) is not ("0" or "off" or "false");
            switch (item.Name.LocalName)
            {
                case "r":
                {
                    bool plain = upright || item.Child("rPr")?.Child("nor") is not null || item.Child("rPr")?.Child("sty")?.Attributes().Any(a => a.Name.LocalName == "val" && a.Value is "p" or "b") == true;
                    Add(into, string.Concat(item.Elements().Where(e => e.Name.LocalName == "t").Select(e => e.Value)), raised, plain);
                    break;
                }
                case "f" when Mark("type") == "noBar": Say("("); Go(item.Child("num"), raised); Say(" "); Go(item.Child("den"), raised); Say(")"); break;
                case "f": Group(item.Child("num")); Say("/"); Group(item.Child("den")); break;
                case "sSup": Go(item.Child("e"), raised); Raise(item.Child("sup"), 1); break;
                case "sSub": Go(item.Child("e"), raised); Raise(item.Child("sub"), -1); break;
                case "sSubSup": Go(item.Child("e"), raised); Raise(item.Child("sub"), -1); Raise(item.Child("sup"), 1); break;
                case "sPre": Raise(item.Child("sub"), -1); Raise(item.Child("sup"), 1); Go(item.Child("e"), raised); break;
                case "rad": if (!Is("degHide")) Raise(item.Child("deg"), 1); Say("√"); Group(item.Child("e")); break;
                case "nary":
                    if (into.Count > 0) Say("\u2009");
                    Say(Mark("chr") ?? "∫");
                    if (!Is("subHide")) Raise(item.Child("sub"), -1);
                    if (!Is("supHide")) Raise(item.Child("sup"), 1);
                    Say("\u2009");
                    Go(item.Child("e"), raised);
                    break;
                case "d":
                {
                    Say(Mark("begChr") ?? "(");
                    bool first = true;
                    foreach (var part in item.Elements().Where(e => e.Name.LocalName == "e")) { if (!first) Say(Mark("sepChr") ?? "|"); first = false; Go(part, raised); }
                    Say(Mark("endChr") ?? ")");
                    break;
                }
                case "func": Go(item.Child("fName"), raised, true); if (!Flat(item.Child("e")).StartsWith('(')) Say("\u2009"); Go(item.Child("e"), raised); break;
                case "limLow": Go(item.Child("e"), raised); Raise(item.Child("lim"), -1); break;
                case "limUpp": Go(item.Child("e"), raised); Raise(item.Child("lim"), 1); break;
                case "acc": Go(item.Child("e"), raised); Say(Mark("chr") ?? "\u0302"); break;
                case "bar": Go(item.Child("e"), raised); Say(Mark("pos") == "top" ? "\u0305" : "\u0332"); break;
                case "m":
                {
                    int row = 0;
                    Say("[");
                    foreach (var line in item.Elements().Where(e => e.Name.LocalName == "mr"))
                    {
                        if (row++ > 0) Say("; ");
                        int column = 0;
                        foreach (var cell in line.Elements().Where(e => e.Name.LocalName == "e")) { if (column++ > 0) Say(", "); Go(cell, raised); }
                    }
                    Say("]");
                    break;
                }
                case "eqArr": { int line = 0; foreach (var part in item.Elements().Where(e => e.Name.LocalName == "e")) { if (line++ > 0) Say("\n"); Go(part, raised); } break; }
                case "oMath" when into.Count > 0 && holder.Name.LocalName == "oMathPara": Say("\n"); Go(item, raised); break;
                default: if (!item.Name.LocalName.EndsWith("Pr", System.StringComparison.Ordinal)) Go(item, raised); break;
            }
        }
    }

    static string Flat(XElement? e) => e is null ? "" : string.Concat(e.Descendants().Where(t => t.Name.LocalName == "t").Select(t => t.Value));

    // The letters lean, as in any book; numbers and signs do not.
    static void Add(List<Piece> into, string text, int raised, bool upright)
    {
        var run = new StringBuilder();
        bool leans = false;
        foreach (char c in text)
        {
            bool now = !upright && char.IsLetter(c);
            if (run.Length > 0 && now != leans) { Push(); run.Clear(); }
            leans = now;
            run.Append(c);
        }
        if (run.Length > 0) Push();

        void Push()
        {
            if (into.Count > 0 && into[^1] is var last && last.Raised == raised && last.Italic == leans) into[^1] = last with { Text = last.Text + run };
            else into.Add(new(run.ToString(), raised, leans));
        }
    }
}
