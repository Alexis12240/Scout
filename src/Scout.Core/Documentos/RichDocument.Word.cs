using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Scout.Core;

/// <summary>Formatted inline run inside a structured Word/ODT block.</summary>
public sealed record RichRun(
    string Text,
    bool Bold = false,
    bool Italic = false,
    bool Underline = false,
    bool Code = false);

/// <summary>Structured block extracted from a .docx or .odt document (pure domain, no UI dependencies).</summary>
public abstract record WordBlock
{
    public sealed record Heading(int Level, IReadOnlyList<RichRun> Runs) : WordBlock;
    public sealed record Paragraph(IReadOnlyList<RichRun> Runs) : WordBlock;
    public sealed record ListItem(int Level, bool Numbered, IReadOnlyList<RichRun> Runs) : WordBlock;
    public sealed record Table(IReadOnlyList<IReadOnlyList<IReadOnlyList<RichRun>>> Rows) : WordBlock;

    public string GetPlainText() => this switch
    {
        Heading h => WordDocumentModel.JoinRuns(h.Runs),
        Paragraph p => WordDocumentModel.JoinRuns(p.Runs),
        ListItem l => WordDocumentModel.JoinRuns(l.Runs),
        Table t => string.Join("\n", t.Rows.Select(r => string.Join("\t", r.Select(WordDocumentModel.JoinRuns)))),
        _ => ""
    };
}

/// <summary>Bounded rich structure of a .docx or .odt document for dedicated preview rendering.</summary>
public sealed record WordDocumentModel(
    IReadOnlyList<WordBlock> Blocks,
    bool Truncated)
{
    public static WordDocumentModel Empty { get; } = new([], false);

    public static string JoinRuns(IReadOnlyList<RichRun> runs)
    {
        if (runs.Count == 0) return "";
        if (runs.Count == 1) return runs[0].Text;
        int len = 0;
        for (int i = 0; i < runs.Count; i++) len += runs[i].Text.Length;
        var sb = new StringBuilder(len);
        for (int i = 0; i < runs.Count; i++) sb.Append(runs[i].Text);
        return sb.ToString();
    }

    /// <summary>Finds the nearest preceding heading text for the first block matching any term in <paramref name="queryOrExcerpt"/>.</summary>
    public string? FindMatchingSection(string? queryOrExcerpt)
    {
        var terms = OfficeXmlHelpers.ExtractMatchTerms(queryOrExcerpt);
        if (terms.Length == 0 || Blocks.Count == 0) return null;

        string? currentHeading = null;
        foreach (var block in Blocks)
        {
            string text = block.GetPlainText();
            if (block is WordBlock.Heading)
            {
                currentHeading = text.Trim();
            }
            if (OfficeXmlHelpers.ContainsAnyTerm(text, terms))
            {
                return currentHeading;
            }
        }
        return null;
    }

    public static WordDocumentModel Parse(
        string path,
        int maxBlocks = 2500,
        int maxChars = 260_000,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        token.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > DocumentKinds.MaxContainerBytes)
        {
            return new([], info.Exists && info.Length > DocumentKinds.MaxContainerBytes);
        }
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        string ext = DocumentKinds.Usual(Path.GetExtension(path));
        if (ext.Equals(".odt", StringComparison.OrdinalIgnoreCase))
        {
            return ParseOdt(stream, maxBlocks, maxChars, token);
        }
        return ParseDocx(stream, maxBlocks, maxChars, token);
    }

    public static WordDocumentModel ParseDocx(
        Stream zipStream,
        int maxBlocks = 2500,
        int maxChars = 260_000,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(zipStream);
        maxBlocks = Math.Clamp(maxBlocks, 1, 50_000);
        maxChars = Math.Clamp(maxChars, 1, ContentReader.MaxTextChars);

        using var zip = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        var docEntry = OfficeXmlHelpers.FindEntry(zip, "word/document.xml");
        if (docEntry is null) return Empty;
        if (docEntry.Length > OfficeXmlHelpers.MaxDocumentXmlBytes) return new([], true);

        var styles = ParseDocxStyles(zip, token);
        var numbering = ParseDocxNumbering(zip, token);
        return ParseDocxDocument(docEntry, styles, numbering, maxBlocks, maxChars, token);
    }

    public static WordDocumentModel ParseOdt(
        Stream zipStream,
        int maxBlocks = 2500,
        int maxChars = 260_000,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(zipStream);
        maxBlocks = Math.Clamp(maxBlocks, 1, 50_000);
        maxChars = Math.Clamp(maxChars, 1, ContentReader.MaxTextChars);

        using var zip = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        var contentEntry = OfficeXmlHelpers.FindEntry(zip, "content.xml");
        if (contentEntry is null) return Empty;
        if (contentEntry.Length > OfficeXmlHelpers.MaxDocumentXmlBytes) return new([], true);

        var styles = new Dictionary<string, OdtStyleInfo>(StringComparer.Ordinal);
        var listNumbered = new Dictionary<string, bool>(StringComparer.Ordinal);
        var stylesEntry = OfficeXmlHelpers.FindEntry(zip, "styles.xml");
        if (stylesEntry is not null && stylesEntry.Length <= OfficeXmlHelpers.MaxAuxXmlBytes)
        {
            ParseOdtStyles(stylesEntry, styles, listNumbered, token);
        }
        ParseOdtStyles(contentEntry, styles, listNumbered, token);
        return ParseOdtContent(contentEntry, styles, listNumbered, maxBlocks, maxChars, token);
    }

    sealed class DocxStyleDef
    {
        public string? BasedOn;
        public string? Name;
        public int? OutlineLevel;
        public bool? Bold;
        public bool? Italic;
        public bool? Underline;
        public bool? Code;
        public int? NumId;
        public int? ListLevel;
    }

    readonly record struct ResolvedDocxStyle(int HeadingLevel, bool Bold, bool Italic, bool Underline, bool Code, int? NumId, int ListLevel);

    static Dictionary<string, ResolvedDocxStyle> ParseDocxStyles(ZipArchive zip, CancellationToken token)
    {
        var result = new Dictionary<string, ResolvedDocxStyle>(StringComparer.OrdinalIgnoreCase);
        var entry = OfficeXmlHelpers.FindEntry(zip, "word/styles.xml");
        if (entry is null || entry.Length > OfficeXmlHelpers.MaxAuxXmlBytes) return result;

        var raw = new Dictionary<string, DocxStyleDef>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var stream = entry.Open();
            using var xml = XmlReader.Create(stream, OfficeXmlHelpers.CreateXmlSettings(OfficeXmlHelpers.MaxAuxXmlBytes));
            DocxStyleDef? current = null;
            string? currentId = null;
            int pPrDepth = 0, rPrDepth = 0, numPrDepth = 0;
            while (xml.Read())
            {
                token.ThrowIfCancellationRequested();
                switch (xml.NodeType)
                {
                    case XmlNodeType.Element:
                        if (xml.LocalName == "style")
                        {
                            currentId = OfficeXmlHelpers.GetAttr(xml, "styleId");
                            if (!string.IsNullOrWhiteSpace(currentId) && !xml.IsEmptyElement)
                            {
                                current = new DocxStyleDef();
                                raw[currentId] = current;
                            }
                            break;
                        }
                        if (current is null) break;
                        switch (xml.LocalName)
                        {
                            case "name":
                                current.Name = OfficeXmlHelpers.GetAttr(xml, "val");
                                break;
                            case "basedOn":
                                current.BasedOn = OfficeXmlHelpers.GetAttr(xml, "val");
                                break;
                            case "pPr":
                                if (!xml.IsEmptyElement) pPrDepth++;
                                break;
                            case "rPr":
                                if (!xml.IsEmptyElement) rPrDepth++;
                                break;
                            case "numPr":
                                if (pPrDepth > 0 && !xml.IsEmptyElement) numPrDepth++;
                                break;
                            case "outlineLvl":
                                if (pPrDepth > 0 && int.TryParse(OfficeXmlHelpers.GetAttr(xml, "val"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int lvl) && lvl is >= 0 and <= 8)
                                {
                                    current.OutlineLevel = Math.Clamp(lvl + 1, 1, 6);
                                }
                                break;
                            case "numId":
                                if (numPrDepth > 0 && int.TryParse(OfficeXmlHelpers.GetAttr(xml, "val"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int nid))
                                {
                                    current.NumId = nid;
                                }
                                break;
                            case "ilvl":
                                if (numPrDepth > 0 && int.TryParse(OfficeXmlHelpers.GetAttr(xml, "val"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ilvl))
                                {
                                    current.ListLevel = Math.Clamp(ilvl, 0, 8);
                                }
                                break;
                            case "b":
                                if (rPrDepth > 0) current.Bold = OfficeXmlHelpers.ParseWordBool(OfficeXmlHelpers.GetAttr(xml, "val"), defaultTrue: true);
                                break;
                            case "i":
                                if (rPrDepth > 0) current.Italic = OfficeXmlHelpers.ParseWordBool(OfficeXmlHelpers.GetAttr(xml, "val"), defaultTrue: true);
                                break;
                            case "u":
                                if (rPrDepth > 0)
                                {
                                    string? uVal = OfficeXmlHelpers.GetAttr(xml, "val");
                                    current.Underline = !string.Equals(uVal, "none", StringComparison.OrdinalIgnoreCase) && !string.Equals(uVal, "0", StringComparison.OrdinalIgnoreCase);
                                }
                                break;
                            case "rFonts":
                                if (rPrDepth > 0)
                                {
                                    string? font = OfficeXmlHelpers.GetAttr(xml, "ascii") ?? OfficeXmlHelpers.GetAttr(xml, "hAnsi") ?? OfficeXmlHelpers.GetAttr(xml, "cs");
                                    if (OfficeXmlHelpers.IsMonospaceFont(font)) current.Code = true;
                                }
                                break;
                        }
                        break;
                    case XmlNodeType.EndElement:
                        if (xml.LocalName == "style")
                        {
                            current = null;
                            currentId = null;
                            pPrDepth = rPrDepth = numPrDepth = 0;
                        }
                        else if (xml.LocalName == "pPr" && pPrDepth > 0) pPrDepth--;
                        else if (xml.LocalName == "rPr" && rPrDepth > 0) rPrDepth--;
                        else if (xml.LocalName == "numPr" && numPrDepth > 0) numPrDepth--;
                        break;
                }
            }
        }
        catch (XmlException)
        {
            return result;
        }

        foreach (var id in raw.Keys)
        {
            int heading = 0;
            bool? bold = null, italic = null, underline = null, code = null;
            int? numId = null;
            int listLevel = 0;
            string? cursor = id;
            for (int depth = 0; depth < 8 && cursor is not null && raw.TryGetValue(cursor, out var def); depth++)
            {
                if (heading == 0)
                {
                    heading = def.OutlineLevel ?? InferHeadingLevel(cursor, def.Name);
                }
                bold ??= def.Bold;
                italic ??= def.Italic;
                underline ??= def.Underline;
                code ??= def.Code;
                if (numId is null && def.NumId is not null)
                {
                    numId = def.NumId;
                    listLevel = def.ListLevel ?? 0;
                }
                cursor = def.BasedOn;
            }
            result[id] = new(heading, bold ?? false, italic ?? false, underline ?? false, code ?? false, numId, listLevel);
        }

        return result;
    }

    static int InferHeadingLevel(string? styleId, string? styleName)
    {
        static int Check(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return 0;
            var s = value.Trim();
            if (s.Equals("Title", StringComparison.OrdinalIgnoreCase) || s.Equals("Título", StringComparison.OrdinalIgnoreCase) || s.Equals("Titulo", StringComparison.OrdinalIgnoreCase))
            {
                return 1;
            }
            if (s.Equals("Subtitle", StringComparison.OrdinalIgnoreCase) || s.Equals("Subtítulo", StringComparison.OrdinalIgnoreCase) || s.Equals("Subtitulo", StringComparison.OrdinalIgnoreCase))
            {
                return 2;
            }
            foreach (var prefix in new[] { "heading", "título", "titulo", "encabezado" })
            {
                if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    var tail = s.AsSpan(prefix.Length).Trim();
                    if (tail.Length > 0 && int.TryParse(tail, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n is >= 1 and <= 9)
                    {
                        return Math.Clamp(n, 1, 6);
                    }
                }
            }
            return 0;
        }
        int fromName = Check(styleName);
        return fromName > 0 ? fromName : Check(styleId);
    }

    static Dictionary<(int NumId, int Level), bool> ParseDocxNumbering(ZipArchive zip, CancellationToken token)
    {
        var result = new Dictionary<(int, int), bool>();
        var entry = OfficeXmlHelpers.FindEntry(zip, "word/numbering.xml");
        if (entry is null || entry.Length > OfficeXmlHelpers.MaxAuxXmlBytes) return result;

        var abstractFormats = new Dictionary<(int AbstractId, int Level), bool>();
        var numToAbstract = new Dictionary<int, int>();
        try
        {
            using var stream = entry.Open();
            using var xml = XmlReader.Create(stream, OfficeXmlHelpers.CreateXmlSettings(OfficeXmlHelpers.MaxAuxXmlBytes));
            int? currentAbstract = null;
            int? currentLevel = null;
            int? currentNum = null;
            while (xml.Read())
            {
                token.ThrowIfCancellationRequested();
                switch (xml.NodeType)
                {
                    case XmlNodeType.Element:
                        if (xml.LocalName == "abstractNum" && int.TryParse(OfficeXmlHelpers.GetAttr(xml, "abstractNumId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int aid))
                        {
                            if (!xml.IsEmptyElement) currentAbstract = aid;
                        }
                        else if (currentAbstract.HasValue && xml.LocalName == "lvl" && int.TryParse(OfficeXmlHelpers.GetAttr(xml, "ilvl"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ilvl))
                        {
                            if (!xml.IsEmptyElement) currentLevel = ilvl;
                        }
                        else if (currentAbstract.HasValue && currentLevel.HasValue && xml.LocalName == "numFmt")
                        {
                            string? fmt = OfficeXmlHelpers.GetAttr(xml, "val");
                            bool numbered = !string.IsNullOrEmpty(fmt)
                                && !fmt.Equals("bullet", StringComparison.OrdinalIgnoreCase)
                                && !fmt.Equals("none", StringComparison.OrdinalIgnoreCase);
                            abstractFormats[(currentAbstract.Value, currentLevel.Value)] = numbered;
                        }
                        else if (xml.LocalName == "num" && int.TryParse(OfficeXmlHelpers.GetAttr(xml, "numId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int nid))
                        {
                            if (!xml.IsEmptyElement) currentNum = nid;
                        }
                        else if (currentNum.HasValue && xml.LocalName == "abstractNumId" && int.TryParse(OfficeXmlHelpers.GetAttr(xml, "val"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int mappedAbstract))
                        {
                            numToAbstract[currentNum.Value] = mappedAbstract;
                        }
                        break;
                    case XmlNodeType.EndElement:
                        if (xml.LocalName == "abstractNum") { currentAbstract = null; currentLevel = null; }
                        else if (xml.LocalName == "lvl") currentLevel = null;
                        else if (xml.LocalName == "num") currentNum = null;
                        break;
                }
            }
        }
        catch (XmlException)
        {
            return result;
        }

        foreach (var (numId, abstractId) in numToAbstract)
        {
            for (int lvl = 0; lvl <= 8; lvl++)
            {
                if (abstractFormats.TryGetValue((abstractId, lvl), out bool numbered))
                {
                    result[(numId, lvl)] = numbered;
                }
            }
        }
        return result;
    }

    static WordDocumentModel ParseDocxDocument(
        ZipArchiveEntry docEntry,
        Dictionary<string, ResolvedDocxStyle> styles,
        Dictionary<(int NumId, int Level), bool> numbering,
        int maxBlocks,
        int maxChars,
        CancellationToken token)
    {
        const int MaxTableRows = 250;
        const int MaxTableCols = 32;

        var blocks = new List<WordBlock>(64);
        int totalChars = 0;
        bool truncated = false;

        using var stream = docEntry.Open();
        using var xml = XmlReader.Create(stream, OfficeXmlHelpers.CreateXmlSettings(OfficeXmlHelpers.MaxDocumentXmlBytes));

        int skipDepth = 0;
        int tableDepth = 0;
        int paragraphDepth = 0;
        int pPrDepth = 0;
        int numPrDepth = 0;
        int runDepth = 0;
        int rPrDepth = 0;
        int textElementDepth = 0;

        // Current paragraph state
        var runs = new List<RichRun>(8);
        string? pStyleId = null;
        int? pOutlineLevel = null;
        int? pNumId = null;
        int pListLevel = 0;
        bool pBold = false, pItalic = false, pUnderline = false, pCode = false;

        // Current run state
        bool? rBold = null, rItalic = null, rUnderline = null, rCode = null;
        string? rStyleId = null;

        // Current top-level table state
        List<IReadOnlyList<IReadOnlyList<RichRun>>>? currentTable = null;
        List<IReadOnlyList<RichRun>>? currentRow = null;
        List<RichRun>? currentCell = null;
        bool cellHasPriorParagraph = false;

        void ResetParagraph()
        {
            runs.Clear();
            pStyleId = null;
            pOutlineLevel = null;
            pNumId = null;
            pListLevel = 0;
            pBold = pItalic = pUnderline = pCode = false;
        }

        void ResetRun()
        {
            rBold = rItalic = rUnderline = rCode = null;
            rStyleId = null;
        }

        void AppendRunText(ReadOnlySpan<char> span)
        {
            if (span.IsEmpty || truncated) return;
            int remaining = maxChars - totalChars;
            if (remaining <= 0)
            {
                truncated = true;
                return;
            }
            string text;
            if (span.Length > remaining)
            {
                int len = remaining;
                if (len > 0 && char.IsHighSurrogate(span[len - 1])) len--;
                text = new string(span[..len]);
                truncated = true;
            }
            else
            {
                text = new string(span);
            }
            if (text.Length == 0) return;

            bool bold = pBold, italic = pItalic, underline = pUnderline, code = pCode;
            if (rStyleId is not null && styles.TryGetValue(rStyleId, out var rStyle))
            {
                bold |= rStyle.Bold;
                italic |= rStyle.Italic;
                underline |= rStyle.Underline;
                code |= rStyle.Code;
            }
            if (rBold.HasValue) bold = rBold.Value;
            if (rItalic.HasValue) italic = rItalic.Value;
            if (rUnderline.HasValue) underline = rUnderline.Value;
            if (rCode.HasValue) code = rCode.Value;

            AppendCoalescedRun(runs, text, bold, italic, underline, code);
            totalChars += text.Length;
        }

        void FlushParagraph()
        {
            if (runs.Count == 0)
            {
                ResetParagraph();
                return;
            }
            if (currentCell is not null)
            {
                if (cellHasPriorParagraph && currentCell.Count > 0)
                {
                    AppendCoalescedRun(currentCell, "\n", false, false, false, false);
                }
                foreach (var run in runs)
                {
                    AppendCoalescedRun(currentCell, run.Text, run.Bold, run.Italic, run.Underline, run.Code);
                }
                cellHasPriorParagraph = true;
                ResetParagraph();
                return;
            }

            if (blocks.Count >= maxBlocks)
            {
                truncated = true;
                ResetParagraph();
                return;
            }

            ResolvedDocxStyle style = default;
            if (pStyleId is not null)
            {
                styles.TryGetValue(pStyleId, out style);
            }

            int headingLevel = pOutlineLevel ?? style.HeadingLevel;
            if (headingLevel == 0 && pStyleId is not null)
            {
                headingLevel = InferHeadingLevel(pStyleId, null);
            }

            int? numId = pNumId ?? style.NumId;
            int listLevel = pNumId.HasValue ? pListLevel : style.ListLevel;
            var frozenRuns = runs.ToArray();

            if (headingLevel is >= 1 and <= 6)
            {
                blocks.Add(new WordBlock.Heading(headingLevel, frozenRuns));
            }
            else if (numId is > 0)
            {
                bool numbered = numbering.TryGetValue((numId.Value, listLevel), out bool isNum) && isNum;
                blocks.Add(new WordBlock.ListItem(listLevel, numbered, frozenRuns));
            }
            else
            {
                blocks.Add(new WordBlock.Paragraph(frozenRuns));
            }
            ResetParagraph();
        }

        try
        {
            while (xml.Read())
            {
                token.ThrowIfCancellationRequested();
                switch (xml.NodeType)
                {
                    case XmlNodeType.Element:
                        if (skipDepth > 0)
                        {
                            if (!xml.IsEmptyElement) skipDepth++;
                            break;
                        }
                        if (OfficeXmlHelpers.IsDocxStructureSkippedElement(xml.LocalName))
                        {
                            if (!xml.IsEmptyElement) skipDepth = 1;
                            break;
                        }
                        if (xml.LocalName == "tbl" && OfficeXmlHelpers.IsWordNamespaceOrUnprefixed(xml))
                        {
                            if (!xml.IsEmptyElement)
                            {
                                tableDepth++;
                                if (tableDepth == 1)
                                {
                                    currentTable = new List<IReadOnlyList<IReadOnlyList<RichRun>>>(8);
                                }
                            }
                            break;
                        }
                        if (tableDepth == 1 && xml.LocalName == "tr" && OfficeXmlHelpers.IsWordNamespaceOrUnprefixed(xml))
                        {
                            if (!xml.IsEmptyElement && currentTable is not null)
                            {
                                if (currentTable.Count < MaxTableRows)
                                {
                                    currentRow = new List<IReadOnlyList<RichRun>>(4);
                                }
                                else
                                {
                                    truncated = true;
                                    skipDepth = 1;
                                }
                            }
                            break;
                        }
                        if (tableDepth == 1 && currentRow is not null && xml.LocalName == "tc" && OfficeXmlHelpers.IsWordNamespaceOrUnprefixed(xml))
                        {
                            if (xml.IsEmptyElement)
                            {
                                if (currentRow.Count < MaxTableCols) currentRow.Add([]);
                                else truncated = true;
                            }
                            else
                            {
                                if (currentRow.Count < MaxTableCols)
                                {
                                    currentCell = new List<RichRun>(4);
                                    cellHasPriorParagraph = false;
                                }
                                else
                                {
                                    truncated = true;
                                    skipDepth = 1;
                                }
                            }
                            break;
                        }
                        if (xml.LocalName == "p" && OfficeXmlHelpers.IsWordOrDrawingNamespaceOrUnprefixed(xml))
                        {
                            if (!xml.IsEmptyElement)
                            {
                                paragraphDepth++;
                                if (paragraphDepth == 1) ResetParagraph();
                            }
                            break;
                        }
                        if (paragraphDepth == 1)
                        {
                            if (xml.LocalName == "pPr" && runDepth == 0)
                            {
                                if (!xml.IsEmptyElement) pPrDepth++;
                                break;
                            }
                            if (pPrDepth > 0 && runDepth == 0)
                            {
                                switch (xml.LocalName)
                                {
                                    case "pStyle":
                                        pStyleId = OfficeXmlHelpers.GetAttr(xml, "val");
                                        if (pStyleId is not null && styles.TryGetValue(pStyleId, out var ps))
                                        {
                                            pBold = ps.Bold;
                                            pItalic = ps.Italic;
                                            pUnderline = ps.Underline;
                                            pCode = ps.Code;
                                        }
                                        break;
                                    case "outlineLvl":
                                        if (int.TryParse(OfficeXmlHelpers.GetAttr(xml, "val"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int lvl) && lvl is >= 0 and <= 8)
                                        {
                                            pOutlineLevel = Math.Clamp(lvl + 1, 1, 6);
                                        }
                                        break;
                                    case "numPr":
                                        if (!xml.IsEmptyElement) numPrDepth++;
                                        break;
                                    case "numId":
                                        if (numPrDepth > 0 && int.TryParse(OfficeXmlHelpers.GetAttr(xml, "val"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int nid))
                                        {
                                            pNumId = nid;
                                        }
                                        break;
                                    case "ilvl":
                                        if (numPrDepth > 0 && int.TryParse(OfficeXmlHelpers.GetAttr(xml, "val"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ilvl))
                                        {
                                            pListLevel = Math.Clamp(ilvl, 0, 8);
                                        }
                                        break;
                                }
                                break;
                            }
                            if (xml.LocalName == "r" && OfficeXmlHelpers.IsWordOrDrawingNamespaceOrUnprefixed(xml))
                            {
                                if (!xml.IsEmptyElement)
                                {
                                    runDepth++;
                                    if (runDepth == 1) ResetRun();
                                }
                                break;
                            }
                            if (runDepth > 0 && xml.LocalName == "rPr")
                            {
                                if (!xml.IsEmptyElement) rPrDepth++;
                                break;
                            }
                            if (rPrDepth > 0)
                            {
                                switch (xml.LocalName)
                                {
                                    case "rStyle":
                                        rStyleId = OfficeXmlHelpers.GetAttr(xml, "val");
                                        break;
                                    case "b":
                                        rBold = OfficeXmlHelpers.ParseWordBool(OfficeXmlHelpers.GetAttr(xml, "val"), defaultTrue: true);
                                        break;
                                    case "i":
                                        rItalic = OfficeXmlHelpers.ParseWordBool(OfficeXmlHelpers.GetAttr(xml, "val"), defaultTrue: true);
                                        break;
                                    case "u":
                                        string? uVal = OfficeXmlHelpers.GetAttr(xml, "val");
                                        rUnderline = !string.Equals(uVal, "none", StringComparison.OrdinalIgnoreCase) && !string.Equals(uVal, "0", StringComparison.OrdinalIgnoreCase);
                                        break;
                                    case "rFonts":
                                        string? font = OfficeXmlHelpers.GetAttr(xml, "ascii") ?? OfficeXmlHelpers.GetAttr(xml, "hAnsi") ?? OfficeXmlHelpers.GetAttr(xml, "cs");
                                        if (OfficeXmlHelpers.IsMonospaceFont(font)) rCode = true;
                                        break;
                                }
                                break;
                            }
                            if (OfficeXmlHelpers.IsDocxTextElement(xml))
                            {
                                if (!xml.IsEmptyElement) textElementDepth++;
                            }
                            else if (xml.LocalName == "tab")
                            {
                                AppendRunText("\t");
                            }
                            else if (xml.LocalName is "br" or "cr")
                            {
                                AppendRunText("\n");
                            }
                            else if (xml.LocalName == "noBreakHyphen")
                            {
                                AppendRunText("-");
                            }
                        }
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                    case XmlNodeType.SignificantWhitespace:
                        if (skipDepth == 0 && paragraphDepth == 1 && textElementDepth > 0)
                        {
                            AppendRunText(xml.Value.AsSpan());
                        }
                        break;
                    case XmlNodeType.Whitespace:
                        if (skipDepth == 0 && paragraphDepth == 1 && textElementDepth > 0)
                        {
                            var ws = xml.Value.AsSpan();
                            if (!ws.Contains('\n') && !ws.Contains('\r'))
                            {
                                AppendRunText(ws);
                            }
                        }
                        break;
                    case XmlNodeType.EndElement:
                        if (skipDepth > 0)
                        {
                            skipDepth--;
                            break;
                        }
                        if (textElementDepth > 0 && OfficeXmlHelpers.IsDocxTextElement(xml))
                        {
                            textElementDepth--;
                        }
                        else if (rPrDepth > 0 && xml.LocalName == "rPr")
                        {
                            rPrDepth--;
                        }
                        else if (runDepth > 0 && xml.LocalName == "r" && OfficeXmlHelpers.IsWordOrDrawingNamespaceOrUnprefixed(xml))
                        {
                            runDepth--;
                            if (runDepth == 0) ResetRun();
                        }
                        else if (numPrDepth > 0 && xml.LocalName == "numPr")
                        {
                            numPrDepth--;
                        }
                        else if (pPrDepth > 0 && xml.LocalName == "pPr")
                        {
                            pPrDepth--;
                        }
                        else if (paragraphDepth > 0 && xml.LocalName == "p" && OfficeXmlHelpers.IsWordOrDrawingNamespaceOrUnprefixed(xml))
                        {
                            if (paragraphDepth == 1) FlushParagraph();
                            paragraphDepth--;
                        }
                        else if (tableDepth == 1 && currentCell is not null && xml.LocalName == "tc" && OfficeXmlHelpers.IsWordNamespaceOrUnprefixed(xml))
                        {
                            currentRow?.Add(currentCell.ToArray());
                            currentCell = null;
                            cellHasPriorParagraph = false;
                        }
                        else if (tableDepth == 1 && currentRow is not null && xml.LocalName == "tr" && OfficeXmlHelpers.IsWordNamespaceOrUnprefixed(xml))
                        {
                            if (currentRow.Any(c => c.Count > 0))
                            {
                                currentTable?.Add(currentRow.ToArray());
                            }
                            currentRow = null;
                        }
                        else if (tableDepth > 0 && xml.LocalName == "tbl" && OfficeXmlHelpers.IsWordNamespaceOrUnprefixed(xml))
                        {
                            if (tableDepth == 1 && currentTable is { Count: > 0 })
                            {
                                if (blocks.Count < maxBlocks)
                                {
                                    blocks.Add(new WordBlock.Table(currentTable.ToArray()));
                                }
                                else
                                {
                                    truncated = true;
                                }
                                currentTable = null;
                            }
                            tableDepth--;
                        }
                        break;
                }
                if (truncated) break;
            }
        }
        catch (XmlException error)
        {
            throw new InvalidDataException("Documento Office XML inválido.", error);
        }

        return new(blocks, truncated);
    }

    readonly record struct OdtStyleInfo(bool Bold, bool Italic, bool Underline, bool Code);

    static void ParseOdtStyles(
        ZipArchiveEntry entry,
        Dictionary<string, OdtStyleInfo> styles,
        Dictionary<string, bool> listNumbered,
        CancellationToken token)
    {
        try
        {
            using var stream = entry.Open();
            using var xml = XmlReader.Create(stream, OfficeXmlHelpers.CreateXmlSettings(OfficeXmlHelpers.MaxDocumentXmlBytes));
            string? currentStyleName = null;
            string? currentListStyle = null;
            bool inStylesSection = false;
            while (xml.Read())
            {
                token.ThrowIfCancellationRequested();
                switch (xml.NodeType)
                {
                    case XmlNodeType.Element:
                        if (xml.LocalName is "automatic-styles" or "styles")
                        {
                            if (!xml.IsEmptyElement) inStylesSection = true;
                            break;
                        }
                        if (!inStylesSection) break;
                        if (xml.LocalName == "style")
                        {
                            currentStyleName = OfficeXmlHelpers.GetAttr(xml, "name");
                        }
                        else if (currentStyleName is not null && xml.LocalName == "text-properties")
                        {
                            string? weight = OfficeXmlHelpers.GetAttr(xml, "font-weight");
                            string? slant = OfficeXmlHelpers.GetAttr(xml, "font-style");
                            string? underline = OfficeXmlHelpers.GetAttr(xml, "text-underline-style");
                            string? fontName = OfficeXmlHelpers.GetAttr(xml, "font-name");
                            bool bold = string.Equals(weight, "bold", StringComparison.OrdinalIgnoreCase)
                                || (int.TryParse(weight, NumberStyles.Integer, CultureInfo.InvariantCulture, out int w) && w >= 600);
                            bool italic = string.Equals(slant, "italic", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(slant, "oblique", StringComparison.OrdinalIgnoreCase);
                            bool ul = !string.IsNullOrEmpty(underline) && !string.Equals(underline, "none", StringComparison.OrdinalIgnoreCase);
                            bool code = OfficeXmlHelpers.IsMonospaceFont(fontName);
                            styles[currentStyleName] = new(bold, italic, ul, code);
                        }
                        else if (xml.LocalName == "list-style")
                        {
                            currentListStyle = OfficeXmlHelpers.GetAttr(xml, "name");
                        }
                        else if (currentListStyle is not null && xml.LocalName == "list-level-style-number")
                        {
                            listNumbered.TryAdd(currentListStyle, true);
                        }
                        else if (currentListStyle is not null && xml.LocalName == "list-level-style-bullet")
                        {
                            listNumbered.TryAdd(currentListStyle, false);
                        }
                        break;
                    case XmlNodeType.EndElement:
                        if (xml.LocalName is "automatic-styles" or "styles")
                        {
                            inStylesSection = false;
                            currentStyleName = null;
                            currentListStyle = null;
                        }
                        else if (xml.LocalName == "style") currentStyleName = null;
                        else if (xml.LocalName == "list-style") currentListStyle = null;
                        break;
                }
            }
        }
        catch (XmlException)
        {
            // Malformed style section is tolerated; main content parse validates content.xml.
        }
    }

    static WordDocumentModel ParseOdtContent(
        ZipArchiveEntry contentEntry,
        Dictionary<string, OdtStyleInfo> styles,
        Dictionary<string, bool> listNumbered,
        int maxBlocks,
        int maxChars,
        CancellationToken token)
    {
        const int MaxTableRows = 250;
        const int MaxTableCols = 32;

        var blocks = new List<WordBlock>(64);
        int totalChars = 0;
        bool truncated = false;

        using var stream = contentEntry.Open();
        using var xml = XmlReader.Create(stream, OfficeXmlHelpers.CreateXmlSettings(OfficeXmlHelpers.MaxDocumentXmlBytes));

        int skipDepth = 0;
        int paragraphDepth = 0;
        int headingLevel = 0;
        var textContainerStack = new Stack<bool>(16);
        var styleStack = new Stack<OdtStyleInfo>(16);
        var listStack = new Stack<bool>(8);
        var runs = new List<RichRun>(8);

        int tableDepth = 0;
        List<IReadOnlyList<IReadOnlyList<RichRun>>>? currentTable = null;
        List<IReadOnlyList<RichRun>>? currentRow = null;
        List<RichRun>? currentCell = null;
        bool cellHasPriorParagraph = false;

        void AppendRunText(ReadOnlySpan<char> span)
        {
            if (span.IsEmpty || truncated) return;
            int remaining = maxChars - totalChars;
            if (remaining <= 0)
            {
                truncated = true;
                return;
            }
            string text;
            if (span.Length > remaining)
            {
                int len = remaining;
                if (len > 0 && char.IsHighSurrogate(span[len - 1])) len--;
                text = new string(span[..len]);
                truncated = true;
            }
            else
            {
                text = new string(span);
            }
            if (text.Length == 0) return;
            var style = styleStack.Count > 0 ? styleStack.Peek() : default;
            AppendCoalescedRun(runs, text, style.Bold, style.Italic, style.Underline, style.Code);
            totalChars += text.Length;
        }

        void FlushParagraph()
        {
            if (runs.Count == 0) return;
            if (currentCell is not null)
            {
                if (cellHasPriorParagraph && currentCell.Count > 0)
                {
                    AppendCoalescedRun(currentCell, "\n", false, false, false, false);
                }
                foreach (var r in runs)
                {
                    AppendCoalescedRun(currentCell, r.Text, r.Bold, r.Italic, r.Underline, r.Code);
                }
                cellHasPriorParagraph = true;
                runs.Clear();
                return;
            }
            if (blocks.Count >= maxBlocks)
            {
                truncated = true;
                runs.Clear();
                return;
            }
            var frozen = runs.ToArray();
            if (headingLevel is >= 1 and <= 6)
            {
                blocks.Add(new WordBlock.Heading(headingLevel, frozen));
            }
            else if (listStack.Count > 0)
            {
                blocks.Add(new WordBlock.ListItem(Math.Clamp(listStack.Count - 1, 0, 8), listStack.Peek(), frozen));
            }
            else
            {
                blocks.Add(new WordBlock.Paragraph(frozen));
            }
            runs.Clear();
        }

        try
        {
            while (xml.Read())
            {
                token.ThrowIfCancellationRequested();
                switch (xml.NodeType)
                {
                    case XmlNodeType.Element:
                        if (skipDepth > 0)
                        {
                            if (!xml.IsEmptyElement) skipDepth++;
                            break;
                        }
                        if (OfficeXmlHelpers.IsOdtSkippedElement(xml.LocalName))
                        {
                            if (!xml.IsEmptyElement) skipDepth = 1;
                            break;
                        }
                        bool isTextContainer = OfficeXmlHelpers.IsOdtTextElement(xml);
                        var inherited = styleStack.Count > 0 ? styleStack.Peek() : default;
                        string? styleName = OfficeXmlHelpers.GetAttr(xml, "style-name");
                        if (styleName is not null && styles.TryGetValue(styleName, out var own))
                        {
                            inherited = new(
                                inherited.Bold || own.Bold,
                                inherited.Italic || own.Italic,
                                inherited.Underline || own.Underline,
                                inherited.Code || own.Code);
                        }

                        if (xml.LocalName == "list")
                        {
                            if (!xml.IsEmptyElement)
                            {
                                bool isNum = styleName is not null && listNumbered.TryGetValue(styleName, out bool n) && n;
                                listStack.Push(isNum);
                            }
                        }
                        else if (xml.LocalName == "table")
                        {
                            if (!xml.IsEmptyElement)
                            {
                                tableDepth++;
                                if (tableDepth == 1) currentTable = new List<IReadOnlyList<IReadOnlyList<RichRun>>>(8);
                            }
                        }
                        else if (tableDepth == 1 && xml.LocalName == "table-row")
                        {
                            if (!xml.IsEmptyElement && currentTable is not null)
                            {
                                if (currentTable.Count < MaxTableRows) currentRow = new List<IReadOnlyList<RichRun>>(4);
                                else { truncated = true; skipDepth = 1; break; }
                            }
                        }
                        else if (tableDepth == 1 && currentRow is not null && xml.LocalName == "table-cell")
                        {
                            if (xml.IsEmptyElement)
                            {
                                if (currentRow.Count < MaxTableCols) currentRow.Add([]);
                                else truncated = true;
                            }
                            else
                            {
                                if (currentRow.Count < MaxTableCols)
                                {
                                    currentCell = new List<RichRun>(4);
                                    cellHasPriorParagraph = false;
                                }
                                else { truncated = true; skipDepth = 1; break; }
                            }
                        }
                        else if (isTextContainer && xml.LocalName is "p" or "h")
                        {
                            if (!xml.IsEmptyElement)
                            {
                                paragraphDepth++;
                                if (paragraphDepth == 1)
                                {
                                    runs.Clear();
                                    headingLevel = 0;
                                    if (xml.LocalName == "h")
                                    {
                                        int.TryParse(OfficeXmlHelpers.GetAttr(xml, "outline-level"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int lvl);
                                        headingLevel = Math.Clamp(lvl > 0 ? lvl : 1, 1, 6);
                                    }
                                }
                            }
                        }
                        else if (paragraphDepth == 1 && textContainerStack.Count > 0 && textContainerStack.Peek())
                        {
                            if (xml.LocalName == "tab") AppendRunText("\t");
                            else if (xml.LocalName == "line-break") AppendRunText("\n");
                            else if (xml.LocalName == "s")
                            {
                                int count = OfficeXmlHelpers.ParseOdtSpaceCount(xml);
                                AppendRunText(OfficeXmlHelpers.Spaces(count));
                            }
                        }

                        if (!xml.IsEmptyElement)
                        {
                            textContainerStack.Push(isTextContainer);
                            styleStack.Push(inherited);
                        }
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                    case XmlNodeType.SignificantWhitespace:
                        if (skipDepth == 0 && paragraphDepth == 1 && textContainerStack.Count > 0 && textContainerStack.Peek())
                        {
                            AppendRunText(xml.Value.AsSpan());
                        }
                        break;
                    case XmlNodeType.Whitespace:
                        if (skipDepth == 0 && paragraphDepth == 1 && textContainerStack.Count > 0 && textContainerStack.Peek())
                        {
                            var ws = xml.Value.AsSpan();
                            if (!ws.Contains('\n') && !ws.Contains('\r'))
                            {
                                AppendRunText(ws);
                            }
                        }
                        break;
                    case XmlNodeType.EndElement:
                        if (skipDepth > 0)
                        {
                            skipDepth--;
                            break;
                        }
                        if (textContainerStack.Count > 0) textContainerStack.Pop();
                        if (styleStack.Count > 0) styleStack.Pop();
                        if (paragraphDepth > 0 && xml.LocalName is "p" or "h" && OfficeXmlHelpers.IsOdtTextElement(xml))
                        {
                            if (paragraphDepth == 1)
                            {
                                FlushParagraph();
                                headingLevel = 0;
                            }
                            paragraphDepth--;
                        }
                        else if (xml.LocalName == "list" && listStack.Count > 0)
                        {
                            listStack.Pop();
                        }
                        else if (tableDepth == 1 && currentCell is not null && xml.LocalName == "table-cell")
                        {
                            currentRow?.Add(currentCell.ToArray());
                            currentCell = null;
                            cellHasPriorParagraph = false;
                        }
                        else if (tableDepth == 1 && currentRow is not null && xml.LocalName == "table-row")
                        {
                            if (currentRow.Any(c => c.Count > 0)) currentTable?.Add(currentRow.ToArray());
                            currentRow = null;
                        }
                        else if (tableDepth > 0 && xml.LocalName == "table")
                        {
                            if (tableDepth == 1 && currentTable is { Count: > 0 })
                            {
                                if (blocks.Count < maxBlocks) blocks.Add(new WordBlock.Table(currentTable.ToArray()));
                                else truncated = true;
                                currentTable = null;
                            }
                            tableDepth--;
                        }
                        break;
                }
                if (truncated) break;
            }
        }
        catch (XmlException error)
        {
            throw new InvalidDataException("Documento Office XML inválido.", error);
        }

        return new(blocks, truncated);
    }

    static void AppendCoalescedRun(List<RichRun> target, string text, bool bold, bool italic, bool underline, bool code)
    {
        if (text.Length == 0) return;
        if (target.Count > 0)
        {
            var last = target[^1];
            if (last.Bold == bold && last.Italic == italic && last.Underline == underline && last.Code == code)
            {
                target[^1] = last with { Text = last.Text + text };
                return;
            }
        }
        target.Add(new(text, bold, italic, underline, code));
    }
}
