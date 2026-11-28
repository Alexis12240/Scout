using System.IO.Compression;
using System.Text;
using Scout.Core;

static class OfficeAndSyntaxChecks
{
    public static void Run(string root, Action<bool, string> check)
    {
        string dir = Path.Combine(root, "office-syntax");
        Directory.CreateDirectory(dir);

        VerifyFormatVersions(check);
        VerifyDocxLeakAndStructure(dir, check);
        VerifyOdtLeakAndStructure(dir, check);
        VerifyPptxOrderingNotesAndTables(dir, check);
        VerifyXlsxSharedStringsSheetsAndFormulas(dir, check);
        VerifyMalformedOfficeXml(dir, check);
        VerifyCodeSyntaxHighlighter(check);
    }

    static MemoryStream BuildZip(params (string Name, string Content)[] entries)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = zip.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }
        ms.Position = 0;
        return ms;
    }

    static string WriteZip(string path, params (string Name, string Content)[] entries)
    {
        using var ms = BuildZip(entries);
        using var fs = File.Create(path);
        ms.CopyTo(fs);
        return path;
    }

    static void VerifyFormatVersions(Action<bool, string> check)
    {
        check(
            ContentReader.CurrentVersion("doc.docx") == 1
            && ContentReader.CurrentVersion("doc.odt") == 1
            && ContentReader.CurrentVersion("deck.pptx") == 1
            && ContentReader.CurrentVersion("sheet.xlsx") == 1,
            "Office formats (.docx/.odt/.pptx/.xlsx) advance selectively to version 1");
        check(
            ContentReader.CurrentVersion("note.txt") == 0
            && ContentReader.CurrentVersion("readme.md") == 0
            && ContentReader.CurrentVersion("code.cs") == 0
            && ContentReader.CurrentVersion("doc.pdf") == 1
            && ContentReader.CurrentVersion("page.html") == 2,
            "non-Office format versions (.txt/.md/.cs/.pdf/.html) remain unchanged");
    }

    static void VerifyDocxLeakAndStructure(string dir, Action<bool, string> check)
    {
        const string stylesXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <w:styles xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
              <w:style w:type="paragraph" w:styleId="Heading1">
                <w:name w:val="heading 1"/>
                <w:pPr><w:outlineLvl w:val="0"/></w:pPr>
                <w:rPr><w:b/></w:rPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="Heading2">
                <w:name w:val="heading 2"/>
              </w:style>
              <w:style w:type="character" w:styleId="CodeChar">
                <w:rPr><w:rFonts w:ascii="Consolas"/></w:rPr>
              </w:style>
            </w:styles>
            """;

        const string numberingXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <w:numbering xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
              <w:abstractNum w:abstractNumId="10">
                <w:lvl w:ilvl="0"><w:numFmt w:val="bullet"/></w:lvl>
              </w:abstractNum>
              <w:abstractNum w:abstractNumId="20">
                <w:lvl w:ilvl="0"><w:numFmt w:val="decimal"/></w:lvl>
              </w:abstractNum>
              <w:num w:numId="1"><w:abstractNumId w:val="10"/></w:num>
              <w:num w:numId="2"><w:abstractNumId w:val="20"/></w:num>
            </w:numbering>
            """;

        const string documentXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <w:document
              xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"
              xmlns:wp="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing"
              xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"
              xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
              xmlns:v="urn:schemas-microsoft-com:vml">
              <w:body>
                <w:p>
                  <w:pPr><w:pStyle w:val="Heading1"/></w:pPr>
                  <w:r><w:t>Arquitectura </w:t></w:r>
                  <w:r><w:t>Scout</w:t></w:r>
                </w:p>
                <w:p>
                  <w:r>
                    <w:drawing>
                      <wp:anchor>
                        <wp:positionH relativeFrom="column"><wp:posOffset>-900429522</wp:posOffset></wp:positionH>
                        <wp:positionV relativeFrom="paragraph"><wp:posOffset>145800</wp:posOffset></wp:positionV>
                        <wp:extent cx="914400" cy="457200"/>
                      </wp:anchor>
                    </w:drawing>
                  </w:r>
                </w:p>
                <w:p>
                  <w:r><w:t xml:space="preserve">Texto </w:t></w:r>
                  <w:r><w:rPr><w:b/></w:rPr><w:t>negrita</w:t></w:r>
                  <w:r><w:t xml:space="preserve"> y </w:t></w:r>
                  <w:r><w:rPr><w:i/><w:u w:val="single"/></w:rPr><w:t>cursiva</w:t></w:r>
                  <w:r><w:rPr><w:rStyle w:val="CodeChar"/></w:rPr><w:t> CodeRun</w:t></w:r>
                  <w:r><w:fldData>BASE64_NOISE_TOKEN</w:fldData></w:r>
                  <w:r><w:instrText>MERGEFIELD HiddenField</w:instrText></w:r>
                  <w:del><w:r><w:delText>texto_borrado</w:delText></w:r></w:del>
                  <mc:AlternateContent>
                    <mc:Choice Requires="wps">
                      <w:drawing><wp:posOffset>-900429522</wp:posOffset></w:drawing>
                    </mc:Choice>
                    <mc:Fallback>
                      <w:pict><v:shape>FALLBACK_DUPLICATE_999</v:shape></w:pict>
                    </mc:Fallback>
                  </mc:AlternateContent>
                </w:p>
                <w:p>
                  <w:pPr><w:pStyle w:val="Heading2"/></w:pPr>
                  <w:r><w:t>Lista y tabla</w:t></w:r>
                </w:p>
                <w:p>
                  <w:pPr><w:numPr><w:ilvl w:val="0"/><w:numId w:val="1"/></w:numPr></w:pPr>
                  <w:r><w:t>Elemento con viñeta</w:t></w:r>
                </w:p>
                <w:p>
                  <w:pPr><w:numPr><w:ilvl w:val="0"/><w:numId w:val="2"/></w:numPr></w:pPr>
                  <w:r><w:t>Paso numerado</w:t></w:r>
                </w:p>
                <w:tbl>
                  <w:tr>
                    <w:tc><w:p><w:r><w:t>Módulo</w:t></w:r></w:p></w:tc>
                    <w:tc><w:p><w:r><w:t>Estado</w:t></w:r></w:p></w:tc>
                  </w:tr>
                  <w:tr>
                    <w:tc><w:p><w:r><w:t>Parser</w:t></w:r></w:p></w:tc>
                    <w:tc><w:p><w:r><w:t>Verificado</w:t></w:r></w:p></w:tc>
                  </w:tr>
                </w:tbl>
              </w:body>
            </w:document>
            """;

        string docxPath = WriteZip(Path.Combine(dir, "trap.docx"),
            ("word/styles.xml", stylesXml),
            ("word/numbering.xml", numberingXml),
            ("word/document.xml", documentXml));

        var extraction = ContentReader.ReadDetailed(docxPath);
        check(
            extraction.Coverage == ExtractionCoverage.Complete
            && extraction.BodyVersion == 1
            && extraction.ExtractorProfile == "office-xml-v1",
            "DOCX extraction reports complete office-xml-v1 metadata");
        check(
            !extraction.Text.Contains("-900429522", StringComparison.Ordinal)
            && !extraction.Text.Contains("145800", StringComparison.Ordinal)
            && !extraction.Text.Contains("914400", StringComparison.Ordinal)
            && !extraction.Text.Contains("BASE64_NOISE_TOKEN", StringComparison.Ordinal)
            && !extraction.Text.Contains("HiddenField", StringComparison.Ordinal)
            && !extraction.Text.Contains("texto_borrado", StringComparison.Ordinal)
            && !extraction.Text.Contains("FALLBACK_DUPLICATE_999", StringComparison.Ordinal),
            "DOCX extraction eliminates -900429522 drawing/coordinate/fldData/delText/Fallback leaks");
        check(
            extraction.Text.Contains("Arquitectura Scout", StringComparison.Ordinal)
            && extraction.Text.Contains("Texto negrita y cursiva CodeRun", StringComparison.Ordinal)
            && extraction.Text.Contains("Módulo\tEstado", StringComparison.Ordinal)
            && extraction.Text.Contains("Parser\tVerificado", StringComparison.Ordinal),
            "DOCX extraction preserves visible headings, paragraphs and table cell boundaries");

        var model = WordDocumentModel.Parse(docxPath);
        check(!model.Truncated && model.Blocks.Count == 6,
            $"WordDocumentModel.Parse(.docx) recovers 6 structured blocks without empty drawing paragraphs (got {model.Blocks.Count})");
        check(
            model.Blocks[0] is WordBlock.Heading { Level: 1 } h1
            && h1.Runs.Count == 1 && h1.Runs[0] is { Text: "Arquitectura Scout", Bold: true },
            "DOCX heading level 1 coalesces adjacent same-style runs and inherits bold from styles.xml");
        check(
            model.Blocks[1] is WordBlock.Paragraph p
            && p.Runs.Any(r => r.Text == "negrita" && r.Bold)
            && p.Runs.Any(r => r.Text == "cursiva" && r.Italic && r.Underline)
            && p.Runs.Any(r => r.Text.Contains("CodeRun") && r.Code)
            && !p.GetPlainText().Contains("-900429522", StringComparison.Ordinal),
            "DOCX rich runs preserve bold, italic, underline, monospace code and exclude leaked XML tags");
        check(
            model.Blocks[2] is WordBlock.Heading { Level: 2 } h2 && h2.GetPlainText() == "Lista y tabla"
            && model.Blocks[3] is WordBlock.ListItem { Level: 0, Numbered: false } bItem && bItem.GetPlainText() == "Elemento con viñeta"
            && model.Blocks[4] is WordBlock.ListItem { Level: 0, Numbered: true } nItem && nItem.GetPlainText() == "Paso numerado",
            "DOCX distinguishes bullet vs numbered list items from word/numbering.xml");
        check(
            model.Blocks[5] is WordBlock.Table tbl
            && tbl.Rows.Count == 2 && tbl.Rows[0].Count == 2 && tbl.Rows[1].Count == 2
            && WordDocumentModel.JoinRuns(tbl.Rows[1][1]) == "Verificado",
            "DOCX table structure preserves rows and cells");
        check(
            model.FindMatchingSection("Verificado") == "Lista y tabla",
            "WordDocumentModel.FindMatchingSection locates nearest heading for matched content");

        using var inMem = BuildZip(("word/styles.xml", stylesXml), ("word/numbering.xml", numberingXml), ("word/document.xml", documentXml));
        var bounded = WordDocumentModel.ParseDocx(inMem, maxBlocks: 2);
        check(bounded.Truncated && bounded.Blocks.Count == 2, "WordDocumentModel.ParseDocx enforces maxBlocks bound cleanly");
    }

    static void VerifyOdtLeakAndStructure(string dir, Action<bool, string> check)
    {
        const string contentXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <office:document-content
              xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
              xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"
              xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0"
              xmlns:fo="urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0"
              xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0"
              xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0"
              xmlns:svg="urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0"
              xmlns:dc="http://purl.org/dc/elements/1.1/"
              xmlns:custom="urn:test:noise">
              <office:automatic-styles>
                <style:style style:name="T_Bold" style:family="text">
                  <style:text-properties fo:font-weight="bold"/>
                </style:style>
                <style:style style:name="T_Italic" style:family="text">
                  <style:text-properties fo:font-style="italic"/>
                </style:style>
                <text:list-style style:name="L_Num">
                  <text:list-level-style-number text:level="1"/>
                </text:list-style>
              </office:automatic-styles>
              <office:body>
                <office:text>
                  <text:tracked-changes><text:changed-region><text:deletion><text:p>borrado_tracked</text:p></text:deletion></text:changed-region></text:tracked-changes>
                  <text:h text:outline-level="1">Resumen ODT</text:h>
                  <text:p>Inicio <text:span text:style-name="T_Bold">fuerte</text:span><text:s text:c="2"/><text:a>enlace</text:a><custom:noise>424242</custom:noise><draw:frame><svg:desc>-900429522</svg:desc></draw:frame><office:annotation><dc:creator>oculto</dc:creator><text:p>nota_anotacion</text:p></office:annotation></text:p>
                  <text:list text:style-name="L_Num">
                    <text:list-item><text:p>Primero <text:span text:style-name="T_Italic">cursivo</text:span></text:p></text:list-item>
                  </text:list>
                  <table:table>
                    <table:table-row>
                      <table:table-cell><text:p>Clave</text:p></table:table-cell>
                      <table:table-cell><text:p>Valor</text:p></table:table-cell>
                    </table:table-row>
                  </table:table>
                </office:text>
              </office:body>
            </office:document-content>
            """;

        string odtPath = WriteZip(Path.Combine(dir, "sample.odt"), ("content.xml", contentXml));
        var extraction = ContentReader.ReadDetailed(odtPath);
        check(
            extraction.Coverage == ExtractionCoverage.Complete
            && extraction.Text.Contains("Resumen ODT", StringComparison.Ordinal)
            && extraction.Text.Contains("Inicio fuerte  enlace", StringComparison.Ordinal)
            && extraction.Text.Contains("Clave\tValor", StringComparison.Ordinal)
            && !extraction.Text.Contains("-900429522", StringComparison.Ordinal)
            && !extraction.Text.Contains("424242", StringComparison.Ordinal)
            && !extraction.Text.Contains("borrado_tracked", StringComparison.Ordinal)
            && !extraction.Text.Contains("nota_anotacion", StringComparison.Ordinal),
            "ODT extraction reads strictly from text:p/h/span/a and strips frames, annotations, deletions and custom tags");

        var model = WordDocumentModel.Parse(odtPath);
        check(
            !model.Truncated && model.Blocks.Count == 4
            && model.Blocks[0] is WordBlock.Heading { Level: 1 }
            && model.Blocks[1] is WordBlock.Paragraph op && op.Runs.Any(r => r.Text == "fuerte" && r.Bold)
            && model.Blocks[2] is WordBlock.ListItem { Numbered: true } ol && ol.Runs.Any(r => r.Text == "cursivo" && r.Italic)
            && model.Blocks[3] is WordBlock.Table ot && ot.Rows.Count == 1 && ot.Rows[0].Count == 2,
            "WordDocumentModel.Parse(.odt) preserves headings, bold/italic spans, numbered lists and tables");
    }

    static void VerifyPptxOrderingNotesAndTables(string dir, Action<bool, string> check)
    {
        const string slide1Xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <p:sld xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"
                   xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"
                   xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006">
              <p:cSld><p:spTree>
                <p:sp>
                  <p:nvSpPr><p:cNvPr id="2" name="Title 1"/><p:nvPr><p:ph type="title"/></p:nvPr></p:nvSpPr>
                  <p:txBody><a:p><a:r><a:t>Introducción</a:t></a:r></a:p></p:txBody>
                </p:sp>
                <p:sp>
                  <p:nvSpPr><p:cNvPr id="3" name="Content 2"/><p:nvPr><p:ph type="body"/></p:nvPr></p:nvSpPr>
                  <p:txBody>
                    <a:p><a:r><a:t>Búsqueda híbrida local</a:t></a:r></a:p>
                    <a:p><a:r><a:t>Privacidad total</a:t></a:r></a:p>
                  </p:txBody>
                </p:sp>
                <p:sp>
                  <p:nvSpPr><p:cNvPr id="4" name="Slide Number"/><p:nvPr><p:ph type="sldNum"/></p:nvPr></p:nvSpPr>
                  <p:txBody><a:p><a:r><a:t>1</a:t></a:r></a:p></p:txBody>
                </p:sp>
                <mc:AlternateContent>
                  <mc:Choice><p:sp><p:txBody><a:p><a:r><a:t>Elegido</a:t></a:r></a:p></p:txBody></p:sp></mc:Choice>
                  <mc:Fallback><p:sp><p:txBody><a:p><a:r><a:t>DUPLICADO_FALLBACK</a:t></a:r></a:p></p:txBody></p:sp></mc:Fallback>
                </mc:AlternateContent>
              </p:spTree></p:cSld>
            </p:sld>
            """;

        const string slide1Rels = """
            <?xml version="1.0" encoding="utf-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/notesSlide" Target="../notesSlides/notesSlide9.xml"/>
            </Relationships>
            """;

        const string notesSlide9Xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <p:notes xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"
                     xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">
              <p:cSld><p:spTree>
                <p:sp>
                  <p:nvSpPr><p:cNvPr id="1" name="Notes"/><p:nvPr><p:ph type="body"/></p:nvPr></p:nvSpPr>
                  <p:txBody><a:p><a:r><a:t>Recordar mencionar latencia p95</a:t></a:r></a:p></p:txBody>
                </p:sp>
                <p:sp>
                  <p:nvSpPr><p:cNvPr id="2" name="SlideNum"/><p:nvPr><p:ph type="sldNum"/></p:nvPr></p:nvSpPr>
                  <p:txBody><a:p><a:r><a:t>1</a:t></a:r></a:p></p:txBody>
                </p:sp>
              </p:spTree></p:cSld>
            </p:notes>
            """;

        const string slide2Xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <p:sld xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"
                   xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">
              <p:cSld><p:spTree>
                <p:sp>
                  <p:nvSpPr><p:cNvPr id="2" name="Title"/><p:nvPr><p:ph type="ctrTitle"/></p:nvPr></p:nvSpPr>
                  <p:txBody><a:p><a:r><a:t>Métricas</a:t></a:r></a:p></p:txBody>
                </p:sp>
                <p:graphicFrame>
                  <a:graphic><a:graphicData>
                    <a:tbl>
                      <a:tr>
                        <a:tc><a:txBody><a:p><a:r><a:t>Etapa</a:t></a:r></a:p></a:txBody></a:tc>
                        <a:tc><a:txBody><a:p><a:r><a:t>Tiempo</a:t></a:r></a:p></a:txBody></a:tc>
                      </a:tr>
                      <a:tr>
                        <a:tc><a:txBody><a:p><a:r><a:t>Scoring</a:t></a:r></a:p></a:txBody></a:tc>
                        <a:tc><a:txBody><a:p><a:r><a:t>12ms</a:t></a:r></a:p></a:txBody></a:tc>
                      </a:tr>
                    </a:tbl>
                  </a:graphicData></a:graphic>
                </p:graphicFrame>
              </p:spTree></p:cSld>
            </p:sld>
            """;

        const string slide10Xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <p:sld xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main"
                   xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">
              <p:cSld><p:spTree>
                <p:sp>
                  <p:nvSpPr><p:cNvPr id="2" name="Title"/><p:nvPr><p:ph type="title"/></p:nvPr></p:nvSpPr>
                  <p:txBody><a:p><a:r><a:t>Conclusiones finales</a:t></a:r></a:p></p:txBody>
                </p:sp>
              </p:spTree></p:cSld>
            </p:sld>
            """;

        // Intentionally insert slide10 before slide2 in the ZIP to verify numeric ordering.
        string pptxPath = WriteZip(Path.Combine(dir, "deck.pptx"),
            ("ppt/slides/slide10.xml", slide10Xml),
            ("ppt/slides/slide1.xml", slide1Xml),
            ("ppt/slides/_rels/slide1.xml.rels", slide1Rels),
            ("ppt/notesSlides/notesSlide9.xml", notesSlide9Xml),
            ("ppt/slides/slide2.xml", slide2Xml));

        var extraction = ContentReader.ReadDetailed(pptxPath);
        check(
            extraction.Coverage == ExtractionCoverage.Complete
            && extraction.BodyVersion == 1
            && extraction.TotalPages == 3 && extraction.ProcessedPages == 3
            && extraction.Units.Select(u => u.Page).SequenceEqual(new int?[] { 1, 2, 10 }),
            "PPTX extraction orders slides numerically (1, 2, 10) with per-slide ExtractionUnits");
        int idx2 = extraction.Text.IndexOf("Métricas", StringComparison.Ordinal);
        int idx10 = extraction.Text.IndexOf("Conclusiones finales", StringComparison.Ordinal);
        check(
            idx2 > 0 && idx10 > idx2
            && extraction.Text.Contains("Recordar mencionar latencia p95", StringComparison.Ordinal)
            && extraction.Text.Contains("Scoring\t12ms", StringComparison.Ordinal)
            && !extraction.Text.Contains("DUPLICADO_FALLBACK", StringComparison.Ordinal),
            "PPTX extraction includes rels-linked speaker notes, tables, numeric order and omits mc:Fallback");

        var model = PresentationModel.Parse(pptxPath);
        check(
            !model.Truncated && model.Slides.Count == 3
            && model.Slides[0] is { Number: 1, Title: "Introducción", Notes: "Recordar mencionar latencia p95" }
            && model.Slides[0].Bullets.SequenceEqual(["Búsqueda híbrida local", "Privacidad total", "Elegido"])
            && model.Slides[1] is { Number: 2, Title: "Métricas" }
            && model.Slides[1].Tables.Count == 2 && model.Slides[1].Tables[1][1] == "12ms"
            && model.Slides[2] is { Number: 10, Title: "Conclusiones finales" },
            "PresentationModel.Parse(.pptx) structures slide numbers, titles, bullets, tables and notes");
        check(
            model.FindMatchingSlide("latencia p95")?.Number == 1
            && model.FindMatchingSlide("12ms")?.Number == 2,
            "PresentationModel.FindMatchingSlide locates matched slide across notes and table cells");
    }

    static void VerifyXlsxSharedStringsSheetsAndFormulas(string dir, Action<bool, string> check)
    {
        const string workbookXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"
                      xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets>
                <sheet name="Resumen" sheetId="1" r:id="rIdResumen"/>
                <sheet name="Datos" sheetId="2" r:id="rIdDatos"/>
              </sheets>
            </workbook>
            """;

        const string workbookRels = """
            <?xml version="1.0" encoding="utf-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rIdResumen" Target="worksheets/sheet2.xml"/>
              <Relationship Id="rIdDatos" Target="/xl/worksheets/sheet1.xml"/>
            </Relationships>
            """;

        const string sharedStringsXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <sst xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" count="3" uniqueCount="3">
              <si><t>Producto</t><rPh sb="0" eb="1"><t>PHONETIC_TRAP</t></rPh></si>
              <si><r><t>Total </t></r><r><t>Anual</t></r></si>
              <si><t>Licencia</t></si>
            </sst>
            """;

        const string sheet2Xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData>
                <row r="1">
                  <c r="A1" t="s"><v>0</v></c>
                  <c r="B1" t="s"><v>1</v></c>
                  <c r="D1" t="inlineStr"><is><t>Activo</t></is></c>
                </row>
                <row r="2">
                  <c r="A2" t="s"><v>2</v></c>
                  <c r="B2"><f>SUM(C1:C10)</f><v>1250</v></c>
                  <c r="D2" t="b"><v>1</v></c>
                </row>
              </sheetData>
            </worksheet>
            """;

        const string sheet1Xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData>
                <row r="1">
                  <c r="A1" t="inlineStr"><is><t>Detalle trimestral</t></is></c>
                  <c r="B1"><v>99.5</v></c>
                </row>
              </sheetData>
            </worksheet>
            """;

        string xlsxPath = WriteZip(Path.Combine(dir, "budget.xlsx"),
            ("xl/workbook.xml", workbookXml),
            ("xl/_rels/workbook.xml.rels", workbookRels),
            ("xl/sharedStrings.xml", sharedStringsXml),
            ("xl/worksheets/sheet1.xml", sheet1Xml),
            ("xl/worksheets/sheet2.xml", sheet2Xml));

        var extraction = ContentReader.ReadDetailed(xlsxPath);
        int idxResumen = extraction.Text.IndexOf("[Hoja: Resumen]", StringComparison.Ordinal);
        int idxDatos = extraction.Text.IndexOf("[Hoja: Datos]", StringComparison.Ordinal);
        check(
            extraction.Coverage == ExtractionCoverage.Complete
            && extraction.BodyVersion == 1
            && extraction.TotalPages == 2 && extraction.ProcessedPages == 2
            && idxResumen >= 0 && idxDatos > idxResumen
            && extraction.Text.Contains("Producto\tTotal Anual\tActivo", StringComparison.Ordinal)
            && extraction.Text.Contains("Licencia\t1250\tTRUE", StringComparison.Ordinal)
            && !extraction.Text.Contains("PHONETIC_TRAP", StringComparison.Ordinal)
            && !extraction.Text.Contains("SUM(C1:C10)", StringComparison.Ordinal),
            "XLSX extraction follows workbook.xml order, resolves sharedStrings/inlineStr/booleans and excludes phonetic/formula text");

        var wb = WorkbookModel.Parse(xlsxPath);
        check(
            !wb.Truncated && wb.Sheets.Count == 2
            && wb.Sheets[0].Name == "Resumen" && wb.Sheets[1].Name == "Datos"
            && wb.Sheets[0].Rows.Count == 2
            && wb.Sheets[0].Rows[0].SequenceEqual(["Producto", "Total Anual", "", "Activo"])
            && wb.Sheets[0].Rows[1].SequenceEqual(["Licencia", "1250", "", "TRUE"]),
            "WorkbookModel.Parse(.xlsx) preserves sheet names, sparse column alignment and formatted cell values");
        var match = wb.FindMatchingRow("trimestral");
        check(match is { Sheet.Name: "Datos", RowIndex: 1 }, "WorkbookModel.FindMatchingRow locates matching sheet and 1-based row");
    }

    static void VerifyMalformedOfficeXml(string dir, Action<bool, string> check)
    {
        string badPptx = WriteZip(Path.Combine(dir, "bad.pptx"), ("ppt/slides/slide1.xml", "<p:sld><a:t>broken"));
        bool pptxThrew = false;
        try { ContentReader.ReadDetailed(badPptx); } catch (InvalidDataException) { pptxThrew = true; }
        check(pptxThrew, "malformed PPTX XML translates XmlException to InvalidDataException");

        string badXlsx = WriteZip(Path.Combine(dir, "bad.xlsx"), ("xl/worksheets/sheet1.xml", "<worksheet><sheetData><row><c><v>1"));
        bool xlsxThrew = false;
        try { ContentReader.ReadDetailed(badXlsx); } catch (InvalidDataException) { xlsxThrew = true; }
        check(xlsxThrew, "malformed XLSX XML translates XmlException to InvalidDataException");
    }

    static void VerifyCodeSyntaxHighlighter(Action<bool, string> check)
    {
        void VerifyPartition(string[] lines, SyntaxLanguage lang, out IReadOnlyList<IReadOnlyList<SyntaxSpan>> allSpans)
        {
            var reused = new List<SyntaxSpan>(32);
            var list = new List<IReadOnlyList<SyntaxSpan>>(lines.Length);
            var state = SyntaxLineState.Normal;
            for (int li = 0; li < lines.Length; li++)
            {
                string line = lines[li];
                state = CodeSyntaxHighlighter.TokenizeLine(line.AsSpan(), lang, state, reused);
                int pos = 0;
                foreach (var span in reused)
                {
                    if (span.Length <= 0 || span.Start != pos)
                    {
                        throw new Exception($"Non-contiguous span in {lang} line {li + 1}: expected start {pos}, got {span}");
                    }
                    pos += span.Length;
                }
                if (pos != line.Length)
                {
                    throw new Exception($"Incomplete span coverage in {lang} line {li + 1}: covered {pos} of {line.Length}");
                }
                list.Add(reused.ToArray());
            }
            allSpans = list;
        }

        static bool HasToken(string line, IReadOnlyList<SyntaxSpan> spans, string text, SyntaxKind kind)
            => spans.Any(s => s.Kind == kind && line.AsSpan(s.Start, s.Length).Equals(text.AsSpan(), StringComparison.Ordinal));

        // 1. C# multi-line block comment across blank line, verbatim string, preprocessor, attribute, keyword, type, number
        string[] csLines =
        [
            "#if DEBUG",
            "[GeneratedRegex(\"abc\")]",
            "/* block start",
            "",
            "   block end */ public sealed class Sample : List<string>",
            "{",
            "    const string Multi = @\"line one",
            "    line \"\"two\"\" end\"; // trailing",
            "    int count = 0x2A + 42;",
            "}"
        ];
        VerifyPartition(csLines, CodeSyntaxHighlighter.DetectLanguage("Sample.cs"), out var csSpans);
        check(
            HasToken(csLines[0], csSpans[0], "#if DEBUG", SyntaxKind.Preprocessor)
            && HasToken(csLines[1], csSpans[1], "[GeneratedRegex", SyntaxKind.Attribute)
            && csSpans[2].Single().Kind == SyntaxKind.Comment
            && csSpans[3].Count == 0
            && HasToken(csLines[4], csSpans[4], "   block end */", SyntaxKind.Comment)
            && HasToken(csLines[4], csSpans[4], "public", SyntaxKind.Keyword)
            && HasToken(csLines[4], csSpans[4], "Sample", SyntaxKind.TypeName)
            && HasToken(csLines[4], csSpans[4], "string", SyntaxKind.TypeName)
            && HasToken(csLines[6], csSpans[6], "@\"line one", SyntaxKind.String)
            && HasToken(csLines[7], csSpans[7], "    line \"\"two\"\" end\"", SyntaxKind.String)
            && HasToken(csLines[7], csSpans[7], "// trailing", SyntaxKind.Comment)
            && HasToken(csLines[8], csSpans[8], "0x2A", SyntaxKind.Number)
            && HasToken(csLines[8], csSpans[8], "42", SyntaxKind.Number),
            "CodeSyntaxHighlighter handles C# multi-line comments (across blank lines), verbatim strings, attributes, preprocessor, types and numbers");

        // 2. Python triple-quoted multi-line string + decorator + keywords + comment
        string[] pyLines =
        [
            "@dataclass",
            "def compute(x: int) -> str:",
            "    \"\"\"doc start",
            "    doc end\"\"\" # comment",
            "    return f'{x}'"
        ];
        VerifyPartition(pyLines, CodeSyntaxHighlighter.DetectLanguage("script.py"), out var pySpans);
        check(
            HasToken(pyLines[0], pySpans[0], "@dataclass", SyntaxKind.Attribute)
            && HasToken(pyLines[1], pySpans[1], "def", SyntaxKind.Keyword)
            && HasToken(pyLines[1], pySpans[1], "int", SyntaxKind.TypeName)
            && HasToken(pyLines[2], pySpans[2], "\"\"\"doc start", SyntaxKind.String)
            && HasToken(pyLines[3], pySpans[3], "    doc end\"\"\"", SyntaxKind.String)
            && HasToken(pyLines[3], pySpans[3], "# comment", SyntaxKind.Comment)
            && HasToken(pyLines[4], pySpans[4], "f'{x}'", SyntaxKind.String),
            "CodeSyntaxHighlighter handles Python decorators, triple-quoted multi-line strings and f-strings");

        // 3. Rust nested block comment, raw string, attribute, lifetime, macro
        string[] rsLines =
        [
            "#[derive(Debug)]",
            "/* outer /* inner */",
            "still comment */ pub fn run<'a>(x: &'a str) {",
            "    let s = r#\"raw \"quoted\"",
            "    line2\"#;",
            "    println!(\"{}\", s);",
            "}"
        ];
        VerifyPartition(rsLines, CodeSyntaxHighlighter.DetectLanguage("lib.rs"), out var rsSpans);
        check(
            HasToken(rsLines[0], rsSpans[0], "#[derive(Debug)]", SyntaxKind.Attribute)
            && rsSpans[1].Single().Kind == SyntaxKind.Comment
            && HasToken(rsLines[2], rsSpans[2], "still comment */", SyntaxKind.Comment)
            && HasToken(rsLines[2], rsSpans[2], "pub", SyntaxKind.Keyword)
            && HasToken(rsLines[2], rsSpans[2], "'a", SyntaxKind.Attribute)
            && HasToken(rsLines[3], rsSpans[3], "r#\"raw \"quoted\"", SyntaxKind.String)
            && HasToken(rsLines[4], rsSpans[4], "    line2\"#", SyntaxKind.String)
            && HasToken(rsLines[5], rsSpans[5], "println!", SyntaxKind.Preprocessor),
            "CodeSyntaxHighlighter handles Rust nested comments, raw multi-line strings, attributes, lifetimes and macros");

        // 4. Remaining language families (C++/Arduino, JS/TS, Go, Java, Kotlin, Swift, JSON, XML/XAML, CSS, PowerShell, Bash, SQL, Markdown)
        var samples = new (string Ext, string[] Lines, int LineIdx, string Token, SyntaxKind Kind)[]
        {
            (".ino", ["#include <Arduino.h>", "void setup() { pinMode(13, OUTPUT); }"], 0, "<Arduino.h>", SyntaxKind.String),
            (".tsx", ["const msg = `hello", "world`; export interface Props { id: number }"], 1, "world`", SyntaxKind.String),
            (".go", ["func main() { raw := `a", "b`; var n int = 7 }"], 1, "b`", SyntaxKind.String),
            (".java", ["@Override public String toString() { return \"ok\"; }"], 0, "@Override", SyntaxKind.Attribute),
            (".kt", ["data class Item(val count: Int = 3)"], 0, "data", SyntaxKind.Keyword),
            (".swift", ["@MainActor struct AppView { let x: Double = 1.5 }"], 0, "@MainActor", SyntaxKind.Attribute),
            (".json", ["{ \"name\": \"Scout\", \"ok\": true, \"n\": -42 }"], 0, "\"name\"", SyntaxKind.Attribute),
            (".xaml", ["<!-- multi", "comment --> <Button x:Name=\"Go\" Content=\"Run\"/>"], 1, "x:Name", SyntaxKind.Attribute),
            (".css", [".card { background-color: #1e293b; padding: 12px; }"], 0, "#1e293b", SyntaxKind.Number),
            (".ps1", ["<# block", "comment #> $path = [string]\"C:\\Scout\""], 1, "$path", SyntaxKind.Attribute),
            (".sh", ["#!/usr/bin/env bash", "if [ -n \"$HOME\" ]; then echo 42; fi"], 0, "#!/usr/bin/env bash", SyntaxKind.Preprocessor),
            (".sql", ["SELECT id, 'multi", "line' AS note FROM docs -- end"], 1, "line'", SyntaxKind.String),
            (".md", ["# Title", "```cs", "public int X = 1;", "```"], 2, "public", SyntaxKind.Keyword)
        };

        foreach (var (ext, lines, lineIdx, token, kind) in samples)
        {
            var lang = CodeSyntaxHighlighter.DetectLanguage("file" + ext);
            check(lang != SyntaxLanguage.Plain, $"DetectLanguage recognizes {ext} as {lang}");
            VerifyPartition(lines, lang, out var spans);
            check(HasToken(lines[lineIdx], spans[lineIdx], token, kind),
                $"CodeSyntaxHighlighter tokenizes {ext} ({token} -> {kind})");
        }
    }
}
