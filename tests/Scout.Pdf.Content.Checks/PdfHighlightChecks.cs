using Scout.Core;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

/// <summary>Highlights must cover what was matched and nothing else. Boxes used to
/// span from the first to the last selected glyph of each line, so two matches on a line
/// painted every word between them; glyphs drawn twice (simulated bold, an OCR layer over
/// text) produced stacked boxes; and a semantic hit painted every occurrence of every
/// query word on the page.</summary>
static class PdfHighlightChecks
{
    public static void Run(string root, Action<bool, string> check)
    {
        var builder = new PdfDocumentBuilder(); var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(PageSize.A4);
        // Two matches on one line with unrelated words between them.
        page.AddText("presupuesto", 12, new PdfPoint(50, 780), font);
        page.AddText("nada", 12, new PdfPoint(200, 780), font); page.AddText("relacionado", 12, new PdfPoint(240, 780), font);
        page.AddText("presupuesto", 12, new PdfPoint(400, 780), font);
        // The passage that actually discusses the query, lower on the page.
        page.AddText("el", 12, new PdfPoint(50, 400), font); page.AddText("presupuesto", 12, new PdfPoint(70, 400), font);
        page.AddText("anual", 12, new PdfPoint(150, 400), font); page.AddText("del", 12, new PdfPoint(190, 400), font);
        page.AddText("proyecto", 12, new PdfPoint(215, 400), font);
        var doubled = builder.AddPage(PageSize.A4);
        // Simulated bold: every glyph is drawn twice at almost the same position.
        foreach (double shift in new[] { 0, .3 })
        {
            doubled.AddText("un", 12, new PdfPoint(50 + shift, 700), font); doubled.AddText("error", 12, new PdfPoint(80 + shift, 700), font);
            doubled.AddText("visible", 12, new PdfPoint(125 + shift, 700), font);
        }
        string file = Path.Combine(root, "highlights.pdf"); File.WriteAllBytes(file, builder.Build());

        var words = PdfEvidence.Locate(file, "", "presupuesto anual", CancellationToken.None, 1);
        double LineY(double baseline) => 842 - baseline;
        check(words.Boxes.Count > 0 && words.Boxes.All(b => Math.Abs(b.Y + b.Height - LineY(400)) < 6),
            "a semantic hit highlights the passage where the query words gather, not every occurrence on the page");

        var line = PdfEvidence.Locate(file, "", "relacionado presupuesto", CancellationToken.None, 1);
        var top = line.Boxes.Where(b => Math.Abs(b.Y + b.Height - LineY(780)) < 6).ToArray();
        bool Covers(EvidenceBox b, double x) => b.X < x && b.X + b.Width > x;
        check(top.Length == 2 && !top.Any(b => Covers(b, 215) || Covers(b, 350)),
            "two matches on one line are separate boxes that never cover the words between them");

        var phrase = PdfEvidence.Locate(file, "un error visible", "un error", CancellationToken.None, 2);
        bool Overlap(EvidenceBox a, EvidenceBox b) => Math.Min(a.X + a.Width, b.X + b.Width) > Math.Max(a.X, b.X) && Math.Min(a.Y + a.Height, b.Y + b.Height) > Math.Max(a.Y, b.Y);
        check(phrase.Label.StartsWith("Fragmento del resultado", StringComparison.Ordinal) && phrase.Boxes.Count == 1
            && !phrase.Boxes.SelectMany((a, i) => phrase.Boxes.Skip(i + 1).Select(b => (a, b))).Any(p => Overlap(p.a, p.b)),
            "glyphs drawn twice are matched once and produce one box per line, never stacked boxes");
    }
}
