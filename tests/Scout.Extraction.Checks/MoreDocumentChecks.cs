using System.IO.Compression;
using System.Text;
using Microsoft.Data.Sqlite;
using Scout.Core;

/// <summary>The kinds of document read since 0.14.0. The old Office samples were saved by an office suite in the real formats.</summary>
static class MoreDocumentChecks
{
    const string Word = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";

    public static async Task Run(string parent, Action<bool, string> check)
    {
        string root = Path.Combine(parent, "more-documents"); Directory.CreateDirectory(root);
        string At(string name) => Path.Combine(root, name);
        string Fixture(string name)
        {
            for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
                if (Path.Combine(folder.FullName, "tests", "fixtures", name) is var found && File.Exists(found)) return found;
            throw new FileNotFoundException(name);
        }
        string Text(string name, string content) { File.WriteAllText(At(name), content); return At(name); }
        string Zip(string name, params (string Path, string Content)[] entries)
        {
            using var zip = ZipFile.Open(At(name), ZipArchiveMode.Create);
            foreach (var (path, content) in entries) { using var writer = new StreamWriter(zip.CreateEntry(path).Open()); writer.Write(content); }
            return At(name);
        }
        string Paragraph(string text) => $"<w:p><w:r><w:t>{text}</w:t></w:r></w:p>";

        var word = ContentReader.ReadDetailed(Fixture("antiguo.doc"));
        check(word is { Coverage: ExtractionCoverage.Complete, ExtractorProfile: "office-binary-v1", BodyVersion: 1 }
            && word.Text.Contains("El inquilino pagará 1,250 pesos en Mérida — año nuevo «acordado» €5.") && word.Text.Contains("Enero\t900") && word.Text.Contains("Última cláusula"),
            "Word 97-2003: accents, dashes and tables");
        var sheet = ContentReader.ReadDetailed(Fixture("antiguo.xls"));
        check(sheet.Text == "[Hoja: hoja]\nMes\tRenta\tNotas\nEnero\t900.5\tPagado en ñandú\nFebrero\t1200\tPendiente" && sheet.Units is [{ Kind: "xlsx_sheet", Page: 1 }],
            "Excel 97-2003: rows, numbers and the name of the sheet");
        using (var packed = new GZipStream(File.OpenRead(Fixture("antiguo.ppt.gz")), CompressionMode.Decompress))
        using (var plain = File.Create(At("antiguo.ppt"))) packed.CopyTo(plain);
        var deck = ContentReader.ReadDetailed(At("antiguo.ppt"));
        check(deck is { TotalPages: 2, Units.Count: 2 } && deck.Text.StartsWith("[Diapositiva 1]\nPlan de otoño\nPrimera idea del equipo") && deck.Text.Contains("[Notas]\nDecir gracias a Sofía\n[Diapositiva 2]")
            && deck.Text.Contains("Total 45,000 pesos") && ContentEvidence.ForRange(deck, deck.Text.IndexOf("45,000", StringComparison.Ordinal), 6).Single().Page == 2,
            "PowerPoint 97-2003: each slide with its number and its notes");

        byte[] locked = File.ReadAllBytes(Fixture("antiguo.doc"));
        int fib = locked.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xEC, 0xA5]);
        locked[fib + 11] |= 1;
        File.WriteAllBytes(At("clave.doc"), locked);
        check(ContentReader.ReadDetailed(At("clave.doc")) is { Coverage: ExtractionCoverage.Skipped, Reason: "document_encrypted", Text: "" }, "a document with a password is said to have one, not read as garbage");
        File.WriteAllBytes(At("roto.doc"), File.ReadAllBytes(Fixture("antiguo.doc"))[..3000]);
        bool refused = false;
        try { ContentReader.ReadDetailed(At("roto.doc")); } catch (InvalidDataException) { refused = true; }
        check(refused, "a file cut short is malformed, and nothing else breaks");

        check(ContentReader.Read(Text("carta.rtf", @"{\rtf1\ansi\ansicpg1252{\fonttbl{\f0 Arial;}}{\info{\author Secreto}}\f0 Se\'f1or L\u243?pez:\par Pago \b urgente\b0\tab 900\par{\field{\*\fldinst HYPERLINK ""x""}{\fldrslt enlace}}}"))
            == "Señor López:\nPago urgente\t900\nenlace", "rich text without its fonts, its author or its fields");
        check(ContentReader.Read(Text("carta.doc", @"{\rtf1 Guardado como Word}")) == "Guardado como Word", "rich text saved with the name of Word");

        string mail = Text("junta.eml", "From: =?UTF-8?Q?Sof=C3=ADa?= <s@example.com>\r\nSubject: =?UTF-8?B?UmV1bmnDs24=?=\r\n =?UTF-8?Q?_del_jueves?=\r\nMIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=\"AA\"\r\n\r\n"
            + "--AA\r\nContent-Type: multipart/alternative; boundary=\"BB\"\r\n\r\n--BB\r\nContent-Type: text/plain; charset=iso-8859-1\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\nLa minuta est=E1 li=\r\nsta.\r\n"
            + "--BB\r\nContent-Type: text/html\r\n\r\n<p>repetida</p>\r\n--BB--\r\n--AA\r\nContent-Type: application/pdf\r\nContent-Disposition: attachment; filename=\"factura.pdf\"\r\nContent-Transfer-Encoding: base64\r\n\r\nJVBERi0xLjQK\r\n--AA--\r\n");
        check(ContentReader.Read(mail).TrimEnd() == "Reunión del jueves\nSofía <s@example.com>\nLa minuta está lista.\nfactura.pdf", "a saved message: subject, who, its text once and the names of its files");

        File.WriteAllBytes(At("junta.msg"), Compound(("__substg1.0_0037001F", "Asunto de Outlook"), ("__substg1.0_1000001F", "Cuerpo con eñe\r\nsegunda línea")));
        check(ContentReader.Read(At("junta.msg")) == "Asunto de Outlook\nCuerpo con eñe\nsegunda línea", "a message saved from Outlook");

        Zip("libro.epub", ("META-INF/container.xml", "<container><rootfiles><rootfile full-path=\"OEBPS/libro.opf\"/></rootfiles></container>"),
            ("OEBPS/libro.opf", "<package><manifest><item id=\"b\" href=\"a.xhtml\"/><item id=\"a\" href=\"textos/z.xhtml\"/></manifest><spine><itemref idref=\"a\"/><itemref idref=\"b\"/></spine></package>"),
            ("OEBPS/a.xhtml", "<html><body><p>Capítulo dos</p></body></html>"), ("OEBPS/textos/z.xhtml", "<html><body><p>Capítulo uno</p></body></html>"));
        check(ContentReader.Read(At("libro.epub")).Replace("\n\n", "\n").Trim() == "Capítulo uno\nCapítulo dos", "a book in the order in which it is read, not in the one of its files");

        const string Open = "xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\" xmlns:table=\"urn:oasis:names:tc:opendocument:xmlns:table:1.0\" xmlns:draw=\"urn:oasis:names:tc:opendocument:xmlns:drawing:1.0\"";
        Zip("hoja.ods", ("content.xml", $"<office:document-content {Open}><table:table><table:table-row><table:table-cell><text:p>Luz</text:p></table:table-cell><table:table-cell><text:p>450</text:p></table:table-cell></table:table-row></table:table></office:document-content>"));
        Zip("charla.odp", ("content.xml", $"<office:document-content {Open}><draw:page><draw:frame><draw:text-box><text:p>Idea central</text:p></draw:text-box></draw:frame></draw:page></office:document-content>"));
        check(ContentReader.Read(At("hoja.ods")) == "Luz\t450" && ContentReader.Read(At("charla.odp")) == "Idea central", "sheets and presentations of LibreOffice");

        (string, string)[] parts = [("word/document.xml", $"<w:document {Word}><w:body>{Paragraph("Contrato de renta")}</w:body></w:document>"),
            ("word/header1.xml", $"<w:hdr {Word}>{Paragraph("Folio 778")}</w:hdr>"), ("word/header2.xml", $"<w:hdr {Word}>{Paragraph("Folio 778")}</w:hdr>"),
            ("word/footnotes.xml", $"<w:footnotes {Word}><w:footnote>{Paragraph("Nota al pie")}</w:footnote></w:footnotes>"),
            ("word/comments.xml", $"<w:comments {Word}><w:comment>{Paragraph("Revisar monto")}</w:comment></w:comments>")];
        foreach (string name in new[] { "contrato.docx", "contrato.docm", "contrato.dotx" })
            check(ContentReader.Read(Zip(name, parts)) == "Contrato de renta\nNota al pie\nRevisar monto\nFolio 778", "Word with its notes, its comments and its header once: " + name);
        check(ContentReader.CurrentVersion("a.docm") == 2 && ContentReader.CurrentVersion("a.pptm") == 1 && ContentReader.CurrentVersion("a.srt") == 1 && ContentReader.CurrentVersion("a.md") == 0,
            "what is read for the first time asks for it, and the rest is not read again");
        check(ContentReader.Read(Text("pelicula.srt", "1\n00:00:01,000 --> 00:00:02,000\nHola\n")).Contains("Hola"), "subtitles");

        await LargeAlreadyIndexed(parent, check);
    }

    /// <summary>A large presentation that an earlier version left out for its size is read once, and nothing else is read again.</summary>
    static async Task LargeAlreadyIndexed(string parent, Action<bool, string> check)
    {
        string root = Path.Combine(parent, "large-office"), database = Path.Combine(parent, "large-office.sqlite"); Directory.CreateDirectory(root);
        string big = Path.Combine(root, "grande.pptx"), small = Path.Combine(root, "nota.txt");
        using (var zip = ZipFile.Open(big, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("ppt/slides/slide1.xml").Open()))
                writer.Write("<p:sld xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><p:sp><a:p><a:r><a:t>Presentacionenorme</a:t></a:r></a:p></p:sp></p:sld>");
            using var image = zip.CreateEntry("ppt/media/image1.png", CompressionLevel.NoCompression).Open();
            image.Write(new byte[ContentReader.MaxFileBytes + 1]);
        }
        File.WriteAllText(small, "vecina");
        var store = new IndexStore(database); store.ConfigureAccess([root]);
        await store.IndexMetadataAsync([root], null, default);
        check(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 8) == 2 && store.DocumentBody(big)!.Contains("Presentacionenorme"), "a presentation over 25 MB is read when its words fit");

        SqliteConnection.ClearAllPools();
        using (var db = new SqliteConnection("Data Source=" + database))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "UPDATE files SET body='' WHERE name='grande.pptx'; UPDATE catalog_extraction SET coverage='Skipped',reason='file_limit',units_json='[]' WHERE path LIKE '%grande.pptx'; PRAGMA user_version=14001;";
            command.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        store = new IndexStore(database); store.ConfigureAccess([root]);
        check(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 8) == 1 && store.DocumentBody(big)!.Contains("Presentacionenorme"), "one left out by an earlier version is read after updating, and only that one");
        SqliteConnection.ClearAllPools();
        store = new IndexStore(database); store.ConfigureAccess([root]);
        check(await store.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 8) == 0, "opening again asks for nothing else");
    }

    /// <summary>A container with a few short streams, laid out as Outlook does: header, FAT, directory, small FAT and small stream.</summary>
    static byte[] Compound(params (string Name, string Text)[] streams)
    {
        const int Sector = 512, End = -2;
        var file = new MemoryStream(); var output = new BinaryWriter(file);
        var bodies = streams.Select(stream => Encoding.Unicode.GetBytes(stream.Text)).ToArray();
        int[] starts = new int[streams.Length]; int small = 0;
        for (int i = 0; i < bodies.Length; i++) { starts[i] = small; small += (bodies[i].Length + 63) / 64; }
        if (small > 8 || streams.Length > 3) throw new ArgumentException("fixture");
        output.Write([0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]); output.Write(new byte[16]);
        output.Write((ushort)0x3E); output.Write((ushort)3); output.Write((ushort)0xFFFE); output.Write((ushort)9); output.Write((ushort)6); output.Write(new byte[10]);
        output.Write(1); output.Write(1); output.Write(0); output.Write(4096); output.Write(2); output.Write(1); output.Write(End); output.Write(0);
        output.Write(0); for (int i = 1; i < 109; i++) output.Write(-1);
        int[] fat = [-3, End, End, End]; foreach (int next in fat) output.Write(next); for (int i = fat.Length; i < Sector / 4; i++) output.Write(-1);
        void Entry(string name, byte kind, int right, int child, int start, int size)
        {
            byte[] letters = Encoding.Unicode.GetBytes(name); output.Write(letters); output.Write(new byte[64 - letters.Length]);
            output.Write((ushort)(letters.Length + 2)); output.Write(kind); output.Write((byte)1); output.Write(-1); output.Write(right); output.Write(child); output.Write(new byte[36]); output.Write(start); output.Write((long)size);
        }
        Entry("Root Entry", 5, -1, 1, 3, small * 64);
        for (int i = 0; i < streams.Length; i++) Entry(streams[i].Name, 2, i + 1 < streams.Length ? i + 2 : -1, -1, starts[i], bodies[i].Length);
        while (file.Length < Sector * 3) output.Write((byte)0);
        for (int i = 0; i < bodies.Length; i++) for (int n = 0, count = (bodies[i].Length + 63) / 64; n < count; n++) output.Write(n + 1 < count ? starts[i] + n + 1 : End);
        while (file.Length < Sector * 4) output.Write(-1);
        foreach (byte[] body in bodies) { output.Write(body); output.Write(new byte[(64 - body.Length % 64) % 64]); }
        while (file.Length < Sector * 5) output.Write((byte)0);
        return file.ToArray();
    }
}
