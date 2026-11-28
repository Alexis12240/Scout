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
        if (!info.Exists || info.Length > ContentReader.MaxFileBytes)
        {
            return new([], info.Exists && info.Length > ContentReader.MaxFileBytes);
        }
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var ext = Path.GetExtension(path.AsSpan());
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

/// <summary>Structured content of one PowerPoint (.pptx) slide.</summary>
public sealed record SlideModel(
    int Number,
    string Title,
    IReadOnlyList<string> Bullets,
    IReadOnlyList<IReadOnlyList<string>> Tables,
    string Notes);

/// <summary>Bounded structured representation of a .pptx presentation.</summary>
public sealed record PresentationModel(
    IReadOnlyList<SlideModel> Slides,
    bool Truncated)
{
    public static PresentationModel Empty { get; } = new([], false);

    /// <summary>Finds the first slide whose title, bullets, table cells, or notes match any term in <paramref name="queryOrExcerpt"/>.</summary>
    public SlideModel? FindMatchingSlide(string? queryOrExcerpt)
    {
        var terms = OfficeXmlHelpers.ExtractMatchTerms(queryOrExcerpt);
        if (terms.Length == 0 || Slides.Count == 0) return null;

        foreach (var slide in Slides)
        {
            if (OfficeXmlHelpers.ContainsAnyTerm(slide.Title, terms)
                || OfficeXmlHelpers.ContainsAnyTerm(slide.Notes, terms)
                || slide.Bullets.Any(b => OfficeXmlHelpers.ContainsAnyTerm(b, terms))
                || slide.Tables.Any(r => r.Any(c => OfficeXmlHelpers.ContainsAnyTerm(c, terms))))
            {
                return slide;
            }
        }
        return null;
    }

    public static PresentationModel Parse(
        string path,
        int maxSlides = 200,
        int maxChars = 260_000,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        token.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > ContentReader.MaxFileBytes)
        {
            return new([], info.Exists && info.Length > ContentReader.MaxFileBytes);
        }
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return ParsePptx(stream, maxSlides, maxChars, token);
    }

    public static PresentationModel ParsePptx(
        Stream zipStream,
        int maxSlides = 200,
        int maxChars = 260_000,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(zipStream);
        maxSlides = Math.Clamp(maxSlides, 1, ContentReader.MaxPptxSlides);
        maxChars = Math.Clamp(maxChars, 1, ContentReader.MaxTextChars);

        using var zip = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        var entries = OfficeXmlHelpers.GetOrderedSlideEntries(zip);
        if (entries.Count == 0) return Empty;

        var slides = new List<SlideModel>(Math.Min(entries.Count, maxSlides));
        int remainingChars = maxChars;
        bool truncated = entries.Count > maxSlides;

        for (int i = 0; i < entries.Count && slides.Count < maxSlides; i++)
        {
            token.ThrowIfCancellationRequested();
            var (slideNumber, entry) = entries[i];
            if (remainingChars <= 0)
            {
                truncated = true;
                break;
            }
            if (entry.Length > OfficeXmlHelpers.MaxDocumentXmlBytes)
            {
                truncated = true;
                continue;
            }

            var (title, bullets, tables, consumed, slideTruncated) = ParseSlideEntry(entry, remainingChars, token);
            remainingChars = Math.Max(0, remainingChars - consumed);
            truncated |= slideTruncated;

            string notes = "";
            if (remainingChars > 0)
            {
                var notesEntry = OfficeXmlHelpers.FindNotesEntry(zip, slideNumber);
                if (notesEntry is not null && notesEntry.Length <= OfficeXmlHelpers.MaxDocumentXmlBytes)
                {
                    var (nText, nTruncated) = OfficeXmlHelpers.ExtractDrawingMlText(notesEntry, remainingChars, skipChromePlaceholders: true, token);
                    notes = nText.Trim();
                    remainingChars = Math.Max(0, remainingChars - notes.Length);
                    truncated |= nTruncated;
                }
            }

            slides.Add(new(slideNumber, title, bullets, tables, notes));
        }

        return new(slides, truncated);
    }

    static (string Title, IReadOnlyList<string> Bullets, IReadOnlyList<IReadOnlyList<string>> Tables, int ConsumedChars, bool Truncated)
        ParseSlideEntry(ZipArchiveEntry entry, int maxChars, CancellationToken token)
    {
        const int MaxTableRows = 120;
        const int MaxTableCols = 24;

        var titleParts = new List<string>(2);
        var bullets = new List<string>(8);
        var tableRows = new List<IReadOnlyList<string>>(4);
        int consumed = 0;
        bool truncated = false;

        using var stream = entry.Open();
        using var xml = XmlReader.Create(stream, OfficeXmlHelpers.CreateXmlSettings(OfficeXmlHelpers.MaxDocumentXmlBytes));

        int skipDepth = 0;
        int shapeDepth = 0;
        bool shapeIsTitle = false;
        bool shapeIsChrome = false;
        int tableDepth = 0;
        int paragraphDepth = 0;
        int textElementDepth = 0;

        var paragraphText = new StringBuilder(128);
        List<string>? currentRow = null;
        StringBuilder? currentCell = null;

        void AppendBounded(StringBuilder target, ReadOnlySpan<char> span)
        {
            if (span.IsEmpty || truncated) return;
            int remaining = maxChars - consumed;
            if (remaining <= 0)
            {
                truncated = true;
                return;
            }
            if (span.Length > remaining)
            {
                int len = remaining;
                if (len > 0 && char.IsHighSurrogate(span[len - 1])) len--;
                target.Append(span[..len]);
                consumed += len;
                truncated = true;
            }
            else
            {
                target.Append(span);
                consumed += span.Length;
            }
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
                        if (xml.LocalName is "Fallback" or "extLst")
                        {
                            if (!xml.IsEmptyElement) skipDepth = 1;
                            break;
                        }
                        if (xml.LocalName == "sp" && OfficeXmlHelpers.IsPresentationNamespaceOrUnprefixed(xml))
                        {
                            if (!xml.IsEmptyElement)
                            {
                                shapeDepth++;
                                if (shapeDepth == 1)
                                {
                                    shapeIsTitle = false;
                                    shapeIsChrome = false;
                                }
                            }
                            break;
                        }
                        if (shapeDepth == 1 && xml.LocalName == "ph")
                        {
                            string? phType = OfficeXmlHelpers.GetAttr(xml, "type");
                            if (phType is "title" or "ctrTitle") shapeIsTitle = true;
                            else if (phType is "sldNum" or "ftr" or "hdr" or "dt") shapeIsChrome = true;
                            break;
                        }
                        if (shapeDepth == 1 && !shapeIsTitle && !shapeIsChrome && xml.LocalName == "cNvPr")
                        {
                            string? name = OfficeXmlHelpers.GetAttr(xml, "name");
                            if (name is not null && (name.StartsWith("Title", StringComparison.OrdinalIgnoreCase)
                                || name.StartsWith("Título", StringComparison.OrdinalIgnoreCase)
                                || name.StartsWith("Titulo", StringComparison.OrdinalIgnoreCase)))
                            {
                                shapeIsTitle = true;
                            }
                            break;
                        }
                        if (xml.LocalName == "tbl" && OfficeXmlHelpers.IsDrawingNamespaceOrUnprefixed(xml))
                        {
                            if (!xml.IsEmptyElement) tableDepth++;
                            break;
                        }
                        if (tableDepth == 1 && xml.LocalName == "tr" && OfficeXmlHelpers.IsDrawingNamespaceOrUnprefixed(xml))
                        {
                            if (!xml.IsEmptyElement)
                            {
                                if (tableRows.Count < MaxTableRows) currentRow = new List<string>(4);
                                else { truncated = true; skipDepth = 1; }
                            }
                            break;
                        }
                        if (tableDepth == 1 && currentRow is not null && xml.LocalName == "tc" && OfficeXmlHelpers.IsDrawingNamespaceOrUnprefixed(xml))
                        {
                            if (!xml.IsEmptyElement)
                            {
                                if (currentRow.Count < MaxTableCols) currentCell = new StringBuilder(32);
                                else { truncated = true; skipDepth = 1; }
                            }
                            break;
                        }
                        if (xml.LocalName == "p" && OfficeXmlHelpers.IsDrawingNamespaceOrUnprefixed(xml))
                        {
                            if (!xml.IsEmptyElement)
                            {
                                paragraphDepth++;
                                if (paragraphDepth == 1) paragraphText.Clear();
                            }
                            break;
                        }
                        if (paragraphDepth == 1 && !shapeIsChrome)
                        {
                            if (OfficeXmlHelpers.IsDrawingTextElement(xml))
                            {
                                if (!xml.IsEmptyElement) textElementDepth++;
                            }
                            else if (xml.LocalName == "br")
                            {
                                AppendBounded(paragraphText, "\n");
                            }
                            else if (xml.LocalName == "tab")
                            {
                                AppendBounded(paragraphText, "\t");
                            }
                        }
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                    case XmlNodeType.SignificantWhitespace:
                        if (skipDepth == 0 && !shapeIsChrome && paragraphDepth == 1 && textElementDepth > 0)
                        {
                            AppendBounded(paragraphText, xml.Value.AsSpan());
                        }
                        break;
                    case XmlNodeType.Whitespace:
                        if (skipDepth == 0 && !shapeIsChrome && paragraphDepth == 1 && textElementDepth > 0)
                        {
                            var ws = xml.Value.AsSpan();
                            if (!ws.Contains('\n') && !ws.Contains('\r'))
                            {
                                AppendBounded(paragraphText, ws);
                            }
                        }
                        break;
                    case XmlNodeType.EndElement:
                        if (skipDepth > 0)
                        {
                            skipDepth--;
                            break;
                        }
                        if (textElementDepth > 0 && OfficeXmlHelpers.IsDrawingTextElement(xml))
                        {
                            textElementDepth--;
                        }
                        else if (paragraphDepth > 0 && xml.LocalName == "p" && OfficeXmlHelpers.IsDrawingNamespaceOrUnprefixed(xml))
                        {
                            if (paragraphDepth == 1 && !shapeIsChrome && paragraphText.Length > 0)
                            {
                                string text = paragraphText.ToString().Trim();
                                if (text.Length > 0)
                                {
                                    if (currentCell is not null)
                                    {
                                        if (currentCell.Length > 0) currentCell.Append(' ');
                                        currentCell.Append(text);
                                    }
                                    else if (shapeIsTitle)
                                    {
                                        titleParts.Add(text);
                                    }
                                    else
                                    {
                                        bullets.Add(text);
                                    }
                                }
                                paragraphText.Clear();
                            }
                            paragraphDepth--;
                        }
                        else if (tableDepth == 1 && currentCell is not null && xml.LocalName == "tc" && OfficeXmlHelpers.IsDrawingNamespaceOrUnprefixed(xml))
                        {
                            currentRow?.Add(currentCell.ToString().Trim());
                            currentCell = null;
                        }
                        else if (tableDepth == 1 && currentRow is not null && xml.LocalName == "tr" && OfficeXmlHelpers.IsDrawingNamespaceOrUnprefixed(xml))
                        {
                            if (currentRow.Any(c => c.Length > 0)) tableRows.Add(currentRow.ToArray());
                            currentRow = null;
                        }
                        else if (tableDepth > 0 && xml.LocalName == "tbl" && OfficeXmlHelpers.IsDrawingNamespaceOrUnprefixed(xml))
                        {
                            tableDepth--;
                        }
                        else if (shapeDepth > 0 && xml.LocalName == "sp" && OfficeXmlHelpers.IsPresentationNamespaceOrUnprefixed(xml))
                        {
                            shapeDepth--;
                            if (shapeDepth == 0)
                            {
                                shapeIsTitle = false;
                                shapeIsChrome = false;
                            }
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

        string title = titleParts.Count > 0 ? string.Join(" — ", titleParts) : "";
        return (title, bullets, tableRows, consumed, truncated);
    }
}

/// <summary>Structured content of one Excel (.xlsx) worksheet.</summary>
public sealed record SheetModel(
    string Name,
    IReadOnlyList<IReadOnlyList<string>> Rows);

/// <summary>Bounded structured representation of an .xlsx workbook.</summary>
public sealed record WorkbookModel(
    IReadOnlyList<SheetModel> Sheets,
    bool Truncated)
{
    public static WorkbookModel Empty { get; } = new([], false);

    /// <summary>Finds the first worksheet row matching any term in <paramref name="queryOrExcerpt"/>.</summary>
    public (SheetModel Sheet, int RowIndex, string RowPreview)? FindMatchingRow(string? queryOrExcerpt)
    {
        var terms = OfficeXmlHelpers.ExtractMatchTerms(queryOrExcerpt);
        if (terms.Length == 0 || Sheets.Count == 0) return null;

        foreach (var sheet in Sheets)
        {
            for (int r = 0; r < sheet.Rows.Count; r++)
            {
                var row = sheet.Rows[r];
                if (row.Any(cell => OfficeXmlHelpers.ContainsAnyTerm(cell, terms)))
                {
                    string preview = string.Join(" · ", row.Where(c => !string.IsNullOrWhiteSpace(c)).Take(8));
                    return (sheet, r + 1, preview);
                }
            }
        }
        return null;
    }

    public static WorkbookModel Parse(
        string path,
        int maxSheets = 50,
        int maxRowsPerSheet = 500,
        int maxColsPerRow = 64,
        int maxChars = 260_000,
        CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        token.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > ContentReader.MaxFileBytes)
        {
            return new([], info.Exists && info.Length > ContentReader.MaxFileBytes);
        }
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return ParseXlsx(stream, maxSheets, maxRowsPerSheet, maxColsPerRow, maxChars, token);
    }

    public static WorkbookModel ParseXlsx(
        Stream zipStream,
        int maxSheets = 50,
        int maxRowsPerSheet = 500,
        int maxColsPerRow = 64,
        int maxChars = 260_000,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(zipStream);
        maxSheets = Math.Clamp(maxSheets, 1, ContentReader.MaxXlsxSheets);
        maxRowsPerSheet = Math.Clamp(maxRowsPerSheet, 1, 10_000);
        maxColsPerRow = Math.Clamp(maxColsPerRow, 1, 256);
        maxChars = Math.Clamp(maxChars, 1, ContentReader.MaxTextChars);

        using var zip = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        var entries = OfficeXmlHelpers.GetOrderedWorksheetEntries(zip, token);
        if (entries.Count == 0) return Empty;

        var sharedStrings = OfficeXmlHelpers.ReadSharedStrings(zip, token, out bool sharedTruncated);
        var sheets = new List<SheetModel>(Math.Min(entries.Count, maxSheets));
        int remainingChars = maxChars;
        bool truncated = sharedTruncated || entries.Count > maxSheets;

        for (int i = 0; i < entries.Count && sheets.Count < maxSheets; i++)
        {
            token.ThrowIfCancellationRequested();
            var (_, sheetName, sheetEntry) = entries[i];
            if (remainingChars <= 0)
            {
                truncated = true;
                break;
            }
            if (sheetEntry.Length > OfficeXmlHelpers.MaxWorkbookXmlBytes)
            {
                truncated = true;
                sheets.Add(new(sheetName, []));
                continue;
            }

            var (rows, consumed, sheetTruncated) = ParseWorksheetRows(sheetEntry, sharedStrings, maxRowsPerSheet, maxColsPerRow, remainingChars, token);
            remainingChars = Math.Max(0, remainingChars - consumed);
            truncated |= sheetTruncated;
            sheets.Add(new(sheetName, rows));
        }

        return new(sheets, truncated);
    }

    static (IReadOnlyList<IReadOnlyList<string>> Rows, int ConsumedChars, bool Truncated) ParseWorksheetRows(
        ZipArchiveEntry entry,
        IReadOnlyList<string> sharedStrings,
        int maxRows,
        int maxCols,
        int maxChars,
        CancellationToken token)
    {
        var rows = new List<IReadOnlyList<string>>(32);
        int consumed = 0;
        bool truncated = false;

        using var stream = entry.Open();
        using var xml = XmlReader.Create(stream, OfficeXmlHelpers.CreateXmlSettings(OfficeXmlHelpers.MaxWorkbookXmlBytes));

        List<string>? rowCells = null;
        int nextColIndex = 0;
        bool inCell = false;
        int cellColIndex = 0;
        string? cellType = null;
        int skipDepth = 0;
        bool inValue = false;
        bool inInlineStr = false;
        int inlineTextDepth = 0;
        var cellBuf = new StringBuilder(32);

        void CommitCell()
        {
            if (!inCell || rowCells is null) return;
            inCell = false;
            string value = OfficeXmlHelpers.ResolveCellValue(cellType, cellBuf.ToString(), sharedStrings);
            cellBuf.Clear();
            cellType = null;
            if (value.Length == 0) return;

            if (cellColIndex >= maxCols)
            {
                truncated = true;
                return;
            }

            int remaining = maxChars - consumed;
            if (remaining <= 0)
            {
                truncated = true;
                return;
            }
            if (value.Length > remaining)
            {
                int len = remaining;
                if (len > 0 && char.IsHighSurrogate(value[len - 1])) len--;
                value = value[..len];
                truncated = true;
            }

            while (rowCells.Count <= cellColIndex) rowCells.Add("");
            rowCells[cellColIndex] = value;
            consumed += value.Length;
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
                        if (xml.LocalName == "row")
                        {
                            if (!xml.IsEmptyElement)
                            {
                                if (rows.Count >= maxRows)
                                {
                                    truncated = true;
                                    return (rows, consumed, truncated);
                                }
                                rowCells = new List<string>(8);
                                nextColIndex = 0;
                            }
                            break;
                        }
                        if (rowCells is not null && xml.LocalName == "c")
                        {
                            string? refAttr = OfficeXmlHelpers.GetAttr(xml, "r");
                            int parsedCol = OfficeXmlHelpers.ParseColumnIndex(refAttr);
                            cellColIndex = parsedCol >= 0 ? parsedCol : nextColIndex;
                            nextColIndex = cellColIndex + 1;
                            if (!xml.IsEmptyElement)
                            {
                                inCell = true;
                                cellType = OfficeXmlHelpers.GetAttr(xml, "t");
                                cellBuf.Clear();
                                inValue = false;
                                inInlineStr = false;
                                inlineTextDepth = 0;
                            }
                            break;
                        }
                        if (inCell)
                        {
                            if (xml.LocalName is "f" or "rPh")
                            {
                                if (!xml.IsEmptyElement) skipDepth = 1;
                            }
                            else if (xml.LocalName == "v")
                            {
                                if (!xml.IsEmptyElement) inValue = true;
                            }
                            else if (xml.LocalName == "is")
                            {
                                if (!xml.IsEmptyElement) inInlineStr = true;
                            }
                            else if (inInlineStr && xml.LocalName == "t")
                            {
                                if (!xml.IsEmptyElement) inlineTextDepth++;
                            }
                        }
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                    case XmlNodeType.SignificantWhitespace:
                        if (skipDepth == 0 && inCell && (inValue || inlineTextDepth > 0))
                        {
                            cellBuf.Append(xml.Value);
                        }
                        break;
                    case XmlNodeType.Whitespace:
                        if (skipDepth == 0 && inCell && inlineTextDepth > 0)
                        {
                            var ws = xml.Value.AsSpan();
                            if (!ws.Contains('\n') && !ws.Contains('\r'))
                            {
                                cellBuf.Append(ws);
                            }
                        }
                        break;
                    case XmlNodeType.EndElement:
                        if (skipDepth > 0)
                        {
                            skipDepth--;
                            break;
                        }
                        if (inCell)
                        {
                            if (inlineTextDepth > 0 && xml.LocalName == "t") inlineTextDepth--;
                            else if (inInlineStr && xml.LocalName == "is") inInlineStr = false;
                            else if (inValue && xml.LocalName == "v") inValue = false;
                            else if (xml.LocalName == "c") CommitCell();
                        }
                        else if (rowCells is not null && xml.LocalName == "row")
                        {
                            while (rowCells.Count > 0 && rowCells[^1].Length == 0)
                            {
                                rowCells.RemoveAt(rowCells.Count - 1);
                            }
                            if (rowCells.Count > 0)
                            {
                                rows.Add(rowCells.ToArray());
                            }
                            rowCells = null;
                        }
                        break;
                }
                if (truncated && rows.Count > 0 && rowCells is null) break;
            }
        }
        catch (XmlException error)
        {
            throw new InvalidDataException("Documento Office XML inválido.", error);
        }

        return (rows, consumed, truncated);
    }
}

/// <summary>Token classification for source code syntax highlighting.</summary>
public enum SyntaxKind
{
    Plain,
    Keyword,
    TypeName,
    String,
    Comment,
    Number,
    Preprocessor,
    Attribute
}

/// <summary>Non-overlapping character span within a single source line.</summary>
public readonly record struct SyntaxSpan(int Start, int Length, SyntaxKind Kind);

/// <summary>Languages supported by <see cref="CodeSyntaxHighlighter"/>.</summary>
public enum SyntaxLanguage
{
    Plain,
    CSharp,
    Cpp,
    Python,
    JavaScript,
    TypeScript,
    Rust,
    Go,
    Java,
    Kotlin,
    Swift,
    Json,
    Xml,
    Css,
    PowerShell,
    Bash,
    Sql,
    Markdown
}

/// <summary>Immutable per-line lexer state carrying multi-line comment/string context across lines.</summary>
public readonly record struct SyntaxLineState(byte Mode, byte SubMode = 0, byte Depth = 0)
{
    public static SyntaxLineState Normal => default;
}

/// <summary>Fast, allocation-conscious single-pass per-line syntax tokenizer with multi-line comment and string state.</summary>
public static class CodeSyntaxHighlighter
{
    const byte ModeNormal = 0;
    const byte ModeBlockComment = 1;       // /* ... */ (Depth = nesting for Rust/Kotlin/Swift)
    const byte ModePsBlockComment = 2;     // <# ... #>
    const byte ModeXmlComment = 3;         // <!-- ... -->
    const byte ModeMultilineString = 4;    // SubMode identifies delimiter
    const byte ModeXmlTag = 5;             // Inside <tag ... >
    const byte ModeMarkdownFence = 6;      // Inside ``` or ~~~ block (SubMode = inner SyntaxLanguage, Depth = 0 for ```, 1 for ~~~)

    const byte StrVerbatimDouble = 1;      // C# @"..."
    const byte StrTripleDouble = 2;        // Python / C# / Java / Kotlin / Swift """..."""
    const byte StrTripleSingle = 3;        // Python '''...'''
    const byte StrBacktick = 4;            // JS / TS / Go `...`
    const byte StrRustRaw = 5;             // Rust r#"..."# (Depth = hash count)
    const byte StrPsHereDouble = 6;        // PowerShell @"..."@
    const byte StrPsHereSingle = 7;        // PowerShell @'...'@
    const byte StrSqlSingle = 8;           // SQL '...'
    const byte StrCppRaw = 9;              // C++ R"(...)"

    const int MaxTokenizedLineLength = 16_384;

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> CSharpKeywords = MakeSet(
        "abstract", "as", "async", "await", "base", "break", "case", "catch", "checked", "class", "const", "continue",
        "default", "delegate", "do", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "for",
        "foreach", "get", "goto", "if", "implicit", "in", "init", "interface", "internal", "is", "lock", "namespace",
        "new", "null", "operator", "out", "override", "params", "partial", "private", "protected", "public", "readonly",
        "record", "ref", "required", "return", "scoped", "sealed", "set", "sizeof", "stackalloc", "static", "struct",
        "switch", "this", "throw", "true", "try", "typeof", "unchecked", "unsafe", "using", "var", "virtual", "void",
        "volatile", "when", "where", "while", "with", "yield", "and", "or", "not", "file", "nameof");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> CSharpTypes = MakeSet(
        "bool", "byte", "sbyte", "char", "decimal", "double", "float", "int", "uint", "nint", "nuint", "long", "ulong",
        "object", "short", "ushort", "string", "dynamic", "Task", "ValueTask", "Span", "ReadOnlySpan", "Memory",
        "List", "Dictionary", "HashSet", "StringBuilder", "CancellationToken", "Guid", "DateTime", "TimeSpan");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> CppKeywords = MakeSet(
        "alignas", "alignof", "auto", "break", "case", "catch", "class", "const", "consteval", "constexpr", "constinit",
        "continue", "co_await", "co_return", "co_yield", "decltype", "default", "delete", "do", "else", "enum",
        "explicit", "export", "extern", "false", "final", "for", "friend", "goto", "if", "inline", "mutable",
        "namespace", "new", "noexcept", "nullptr", "operator", "override", "private", "protected", "public", "register",
        "reinterpret_cast", "requires", "return", "sizeof", "static", "static_assert", "static_cast", "struct", "switch",
        "template", "this", "thread_local", "throw", "true", "try", "typedef", "typeid", "typename", "union", "using",
        "virtual", "void", "volatile", "while", "dynamic_cast", "const_cast", "concept",
        "HIGH", "LOW", "INPUT", "OUTPUT", "INPUT_PULLUP", "LED_BUILTIN");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> CppTypes = MakeSet(
        "bool", "char", "char8_t", "char16_t", "char32_t", "wchar_t", "short", "int", "long", "signed", "unsigned",
        "float", "double", "size_t", "ptrdiff_t", "int8_t", "int16_t", "int32_t", "int64_t", "uint8_t", "uint16_t",
        "uint32_t", "uint64_t", "intptr_t", "uintptr_t", "byte", "word", "boolean", "String", "Serial", "std");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> PythonKeywords = MakeSet(
        "False", "None", "True", "and", "as", "assert", "async", "await", "break", "case", "class", "continue", "def",
        "del", "elif", "else", "except", "finally", "for", "from", "global", "if", "import", "in", "is", "lambda",
        "match", "nonlocal", "not", "or", "pass", "raise", "return", "try", "while", "with", "yield", "self", "cls");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> PythonTypes = MakeSet(
        "int", "float", "str", "bool", "bytes", "bytearray", "list", "dict", "set", "frozenset", "tuple", "object",
        "type", "Any", "Optional", "Union", "Callable", "Sequence", "Mapping", "Iterable", "Path", "Exception");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> JsTsKeywords = MakeSet(
        "as", "async", "await", "break", "case", "catch", "class", "const", "continue", "debugger", "declare", "default",
        "delete", "do", "else", "enum", "export", "extends", "false", "finally", "for", "from", "function", "get", "if",
        "implements", "import", "in", "infer", "instanceof", "interface", "is", "keyof", "let", "module", "namespace",
        "new", "null", "of", "override", "package", "private", "protected", "public", "readonly", "return", "satisfies",
        "set", "static", "super", "switch", "this", "throw", "true", "try", "type", "typeof", "undefined", "var", "void",
        "while", "with", "yield");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> JsTsTypes = MakeSet(
        "any", "boolean", "bigint", "never", "number", "object", "string", "symbol", "unknown", "Array", "Promise",
        "Map", "Set", "Record", "Partial", "Readonly", "Date", "RegExp", "Error", "HTMLElement", "Uint8Array");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> RustKeywords = MakeSet(
        "as", "async", "await", "break", "const", "continue", "crate", "dyn", "else", "enum", "extern", "false", "fn",
        "for", "if", "impl", "in", "let", "loop", "match", "mod", "move", "mut", "pub", "ref", "return", "self", "Self",
        "static", "struct", "super", "trait", "true", "type", "unsafe", "use", "where", "while");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> RustTypes = MakeSet(
        "bool", "char", "str", "i8", "i16", "i32", "i64", "i128", "isize", "u8", "u16", "u32", "u64", "u128", "usize",
        "f32", "f64", "Option", "Result", "Vec", "String", "Box", "Arc", "Rc", "HashMap", "HashSet", "Some", "None", "Ok", "Err");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> GoKeywords = MakeSet(
        "break", "case", "chan", "const", "continue", "default", "defer", "else", "fallthrough", "for", "func", "go",
        "goto", "if", "import", "interface", "map", "package", "range", "return", "select", "struct", "switch", "type",
        "var", "true", "false", "nil", "iota");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> GoTypes = MakeSet(
        "any", "bool", "byte", "comparable", "complex64", "complex128", "error", "float32", "float64", "int", "int8",
        "int16", "int32", "int64", "rune", "string", "uint", "uint8", "uint16", "uint32", "uint64", "uintptr");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> JavaKeywords = MakeSet(
        "abstract", "assert", "break", "case", "catch", "class", "const", "continue", "default", "do", "else", "enum",
        "extends", "false", "final", "finally", "for", "if", "implements", "import", "instanceof", "interface", "native",
        "new", "null", "package", "private", "protected", "public", "record", "return", "sealed", "static", "strictfp",
        "super", "switch", "synchronized", "this", "throw", "throws", "transient", "true", "try", "var", "void",
        "volatile", "while", "yield", "permits");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> JavaTypes = MakeSet(
        "boolean", "byte", "char", "double", "float", "int", "long", "short", "String", "Object", "Integer", "Long",
        "Double", "Boolean", "List", "Map", "Set", "Optional", "Stream");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> KotlinKeywords = MakeSet(
        "abstract", "actual", "annotation", "as", "break", "by", "catch", "class", "companion", "const", "constructor",
        "continue", "crossinline", "data", "do", "else", "enum", "expect", "external", "false", "final", "finally", "for",
        "fun", "get", "if", "import", "in", "infix", "init", "inline", "inner", "interface", "internal", "is", "lateinit",
        "noinline", "null", "object", "open", "operator", "out", "override", "package", "private", "protected", "public",
        "reified", "return", "sealed", "set", "super", "suspend", "tailrec", "this", "throw", "true", "try", "typealias",
        "typeof", "val", "var", "vararg", "when", "where", "while");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> KotlinTypes = MakeSet(
        "Any", "Boolean", "Byte", "Char", "Double", "Float", "Int", "Long", "Nothing", "Short", "String", "Unit",
        "List", "MutableList", "Map", "Set", "Pair", "Sequence");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> SwiftKeywords = MakeSet(
        "actor", "any", "as", "associatedtype", "async", "await", "break", "case", "catch", "class", "continue",
        "default", "defer", "deinit", "do", "else", "enum", "extension", "fallthrough", "false", "fileprivate", "for",
        "func", "guard", "if", "import", "in", "indirect", "infix", "init", "inout", "internal", "is", "isolated", "let",
        "mutating", "nil", "nonisolated", "nonmutating", "open", "operator", "optional", "override", "postfix", "prefix",
        "private", "protocol", "public", "repeat", "required", "rethrows", "return", "self", "Self", "some", "static",
        "struct", "subscript", "super", "switch", "throw", "throws", "true", "try", "typealias", "unowned", "var",
        "weak", "where", "while");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> SwiftTypes = MakeSet(
        "Any", "AnyObject", "Array", "Bool", "Character", "Dictionary", "Double", "Float", "Int", "Int8", "Int16",
        "Int32", "Int64", "Optional", "Result", "Set", "String", "UInt", "Void");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> PowerShellKeywords = MakeSetIgnoreCase(
        "begin", "break", "catch", "class", "continue", "data", "do", "dynamicparam", "else", "elseif", "end", "enum",
        "exit", "filter", "finally", "for", "foreach", "from", "function", "hidden", "if", "in", "param", "process",
        "return", "static", "switch", "throw", "trap", "try", "until", "using", "var", "while", "workflow");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> BashKeywords = MakeSet(
        "if", "then", "else", "elif", "fi", "for", "in", "do", "done", "while", "until", "case", "esac", "function",
        "return", "local", "export", "readonly", "declare", "unset", "shift", "exit", "break", "continue", "set",
        "source", "true", "false", "echo", "printf", "cd", "rem", "call", "goto", "setlocal", "endlocal");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> SqlKeywords = MakeSetIgnoreCase(
        "SELECT", "FROM", "WHERE", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "ON", "AS", "INSERT",
        "INTO", "VALUES", "UPDATE", "SET", "DELETE", "CREATE", "ALTER", "DROP", "TABLE", "INDEX", "VIEW", "TRIGGER",
        "DATABASE", "SCHEMA", "IF", "NOT", "EXISTS", "PRIMARY", "KEY", "FOREIGN", "REFERENCES", "UNIQUE", "CHECK",
        "DEFAULT", "NULL", "AND", "OR", "IN", "IS", "LIKE", "GLOB", "BETWEEN", "ORDER", "BY", "GROUP", "HAVING",
        "LIMIT", "OFFSET", "ASC", "DESC", "DISTINCT", "UNION", "ALL", "EXCEPT", "INTERSECT", "CASE", "WHEN", "THEN",
        "ELSE", "END", "WITH", "RECURSIVE", "BEGIN", "COMMIT", "ROLLBACK", "TRANSACTION", "PRAGMA", "VACUUM", "EXPLAIN",
        "QUERY", "PLAN", "CAST", "COALESCE", "COUNT", "SUM", "AVG", "MIN", "MAX", "AUTOINCREMENT", "WITHOUT", "ROWID",
        "VIRTUAL", "USING", "FTS5", "MATCH", "CONFLICT", "DO", "NOTHING", "REPLACE", "TRUE", "FALSE");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> SqlTypes = MakeSetIgnoreCase(
        "INT", "INTEGER", "BIGINT", "SMALLINT", "TINYINT", "REAL", "FLOAT", "DOUBLE", "NUMERIC", "DECIMAL", "TEXT",
        "VARCHAR", "NVARCHAR", "CHAR", "BLOB", "BOOLEAN", "BOOL", "DATE", "DATETIME", "TIMESTAMP", "UUID", "JSON", "JSONB");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> CssKeywords = MakeSetIgnoreCase(
        "important", "flex", "grid", "none", "auto", "inherit", "initial", "unset", "solid", "dashed", "dotted",
        "block", "inline", "inline-block", "relative", "absolute", "fixed", "sticky", "hidden", "visible", "scroll",
        "center", "left", "right", "top", "bottom", "bold", "normal", "italic", "transparent", "currentColor", "var", "calc");

    static HashSet<string>.AlternateLookup<ReadOnlySpan<char>> MakeSet(params string[] items)
        => new HashSet<string>(items, StringComparer.Ordinal).GetAlternateLookup<ReadOnlySpan<char>>();

    static HashSet<string>.AlternateLookup<ReadOnlySpan<char>> MakeSetIgnoreCase(params string[] items)
        => new HashSet<string>(items, StringComparer.OrdinalIgnoreCase).GetAlternateLookup<ReadOnlySpan<char>>();

    public static SyntaxLanguage DetectLanguage(string? pathOrExtension)
    {
        if (string.IsNullOrWhiteSpace(pathOrExtension)) return SyntaxLanguage.Plain;
        ReadOnlySpan<char> trimmed = pathOrExtension.AsSpan().Trim();
        int dot = trimmed.LastIndexOf('.');
        ReadOnlySpan<char> token = dot >= 0 ? trimmed[(dot + 1)..] : trimmed;
        if (token.IsEmpty) return SyntaxLanguage.Plain;

        if (token.Equals("cs", StringComparison.OrdinalIgnoreCase) || token.Equals("csharp", StringComparison.OrdinalIgnoreCase)
            || token.Equals("c#", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.CSharp;
        if (token.Equals("c", StringComparison.OrdinalIgnoreCase) || token.Equals("h", StringComparison.OrdinalIgnoreCase)
            || token.Equals("cpp", StringComparison.OrdinalIgnoreCase) || token.Equals("c++", StringComparison.OrdinalIgnoreCase)
            || token.Equals("cc", StringComparison.OrdinalIgnoreCase) || token.Equals("cxx", StringComparison.OrdinalIgnoreCase)
            || token.Equals("hpp", StringComparison.OrdinalIgnoreCase) || token.Equals("hh", StringComparison.OrdinalIgnoreCase)
            || token.Equals("hxx", StringComparison.OrdinalIgnoreCase) || token.Equals("ino", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Cpp;
        if (token.Equals("py", StringComparison.OrdinalIgnoreCase) || token.Equals("pyw", StringComparison.OrdinalIgnoreCase)
            || token.Equals("pyi", StringComparison.OrdinalIgnoreCase) || token.Equals("python", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Python;
        if (token.Equals("js", StringComparison.OrdinalIgnoreCase) || token.Equals("mjs", StringComparison.OrdinalIgnoreCase)
            || token.Equals("cjs", StringComparison.OrdinalIgnoreCase) || token.Equals("jsx", StringComparison.OrdinalIgnoreCase)
            || token.Equals("javascript", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.JavaScript;
        if (token.Equals("ts", StringComparison.OrdinalIgnoreCase) || token.Equals("mts", StringComparison.OrdinalIgnoreCase)
            || token.Equals("cts", StringComparison.OrdinalIgnoreCase) || token.Equals("tsx", StringComparison.OrdinalIgnoreCase)
            || token.Equals("typescript", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.TypeScript;
        if (token.Equals("rs", StringComparison.OrdinalIgnoreCase) || token.Equals("rust", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Rust;
        if (token.Equals("go", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Go;
        if (token.Equals("java", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Java;
        if (token.Equals("kt", StringComparison.OrdinalIgnoreCase) || token.Equals("kts", StringComparison.OrdinalIgnoreCase)
            || token.Equals("kotlin", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Kotlin;
        if (token.Equals("swift", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Swift;
        if (token.Equals("json", StringComparison.OrdinalIgnoreCase) || token.Equals("jsonc", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Json;
        if (token.Equals("xml", StringComparison.OrdinalIgnoreCase) || token.Equals("xaml", StringComparison.OrdinalIgnoreCase)
            || token.Equals("html", StringComparison.OrdinalIgnoreCase) || token.Equals("htm", StringComparison.OrdinalIgnoreCase)
            || token.Equals("csproj", StringComparison.OrdinalIgnoreCase) || token.Equals("props", StringComparison.OrdinalIgnoreCase)
            || token.Equals("targets", StringComparison.OrdinalIgnoreCase) || token.Equals("slnx", StringComparison.OrdinalIgnoreCase)
            || token.Equals("svg", StringComparison.OrdinalIgnoreCase) || token.Equals("config", StringComparison.OrdinalIgnoreCase)
            || token.Equals("vue", StringComparison.OrdinalIgnoreCase) || token.Equals("svelte", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Xml;
        if (token.Equals("css", StringComparison.OrdinalIgnoreCase) || token.Equals("scss", StringComparison.OrdinalIgnoreCase)
            || token.Equals("less", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Css;
        if (token.Equals("ps1", StringComparison.OrdinalIgnoreCase) || token.Equals("psm1", StringComparison.OrdinalIgnoreCase)
            || token.Equals("psd1", StringComparison.OrdinalIgnoreCase) || token.Equals("powershell", StringComparison.OrdinalIgnoreCase)
            || token.Equals("pwsh", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.PowerShell;
        if (token.Equals("sh", StringComparison.OrdinalIgnoreCase) || token.Equals("bash", StringComparison.OrdinalIgnoreCase)
            || token.Equals("zsh", StringComparison.OrdinalIgnoreCase) || token.Equals("shell", StringComparison.OrdinalIgnoreCase)
            || token.Equals("bat", StringComparison.OrdinalIgnoreCase) || token.Equals("cmd", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Bash;
        if (token.Equals("sql", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Sql;
        if (token.Equals("md", StringComparison.OrdinalIgnoreCase) || token.Equals("markdown", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Markdown;
        return SyntaxLanguage.Plain;
    }

    public static IReadOnlyList<SyntaxSpan> TokenizeLine(string line, SyntaxLanguage language, ref SyntaxLineState state)
    {
        if (string.IsNullOrEmpty(line)) return [];
        var spans = new List<SyntaxSpan>(16);
        state = TokenizeLine(line.AsSpan(), language, state, spans);
        return spans;
    }

    public static IReadOnlyList<IReadOnlyList<SyntaxSpan>> TokenizeLines(IReadOnlyList<string> lines, string? pathOrExtension)
        => TokenizeLines(lines, DetectLanguage(pathOrExtension));

    public static IReadOnlyList<IReadOnlyList<SyntaxSpan>> TokenizeLines(IReadOnlyList<string> lines, SyntaxLanguage language)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var result = new IReadOnlyList<SyntaxSpan>[lines.Count];
        var state = SyntaxLineState.Normal;
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i] ?? "";
            if (line.Length == 0)
            {
                result[i] = [];
            }
            else
            {
                var spans = new List<SyntaxSpan>(16);
                state = TokenizeLine(line.AsSpan(), language, state, spans);
                result[i] = spans;
            }
        }
        return result;
    }

    /// <summary>Tokenizes a single line into <paramref name="destination"/> (cleared first), returning the carry-over state for the next line.</summary>
    public static SyntaxLineState TokenizeLine(
        ReadOnlySpan<char> line,
        SyntaxLanguage language,
        SyntaxLineState state,
        List<SyntaxSpan> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Clear();
        if (line.IsEmpty) return state;

        if (language == SyntaxLanguage.Plain)
        {
            destination.Add(new(0, line.Length, SyntaxKind.Plain));
            return SyntaxLineState.Normal;
        }

        int fullLength = line.Length;
        ReadOnlySpan<char> scanLine = fullLength > MaxTokenizedLineLength ? line[..MaxTokenizedLineLength] : line;

        SyntaxLineState nextState = language switch
        {
            SyntaxLanguage.Python => TokenizePython(scanLine, state, destination),
            SyntaxLanguage.Json => TokenizeJson(scanLine, state, destination),
            SyntaxLanguage.Xml => TokenizeXml(scanLine, state, destination),
            SyntaxLanguage.Css => TokenizeCss(scanLine, state, destination),
            SyntaxLanguage.PowerShell => TokenizePowerShell(scanLine, state, destination),
            SyntaxLanguage.Bash => TokenizeBash(scanLine, state, destination),
            SyntaxLanguage.Sql => TokenizeSql(scanLine, state, destination),
            SyntaxLanguage.Markdown => TokenizeMarkdown(scanLine, state, destination),
            _ => TokenizeCLike(scanLine, language, state, destination)
        };

        if (fullLength > MaxTokenizedLineLength)
        {
            Emit(destination, MaxTokenizedLineLength, fullLength - MaxTokenizedLineLength, SyntaxKind.Plain);
        }
        return nextState;
    }

    static SyntaxLineState TokenizeCLike(ReadOnlySpan<char> line, SyntaxLanguage lang, SyntaxLineState state, List<SyntaxSpan> dest)
    {
        int i = 0;
        int len = line.Length;
        bool supportsNestedBlockComment = lang is SyntaxLanguage.Rust or SyntaxLanguage.Kotlin or SyntaxLanguage.Swift;

        if (state.Mode == ModeBlockComment)
        {
            int depth = Math.Max(1, (int)state.Depth);
            int end = ScanBlockComment(line, 0, supportsNestedBlockComment, ref depth);
            Emit(dest, 0, end, SyntaxKind.Comment);
            if (depth > 0) return new(ModeBlockComment, 0, (byte)Math.Min(depth, 255));
            i = end;
            state = SyntaxLineState.Normal;
        }
        else if (state.Mode == ModeMultilineString)
        {
            var (end, closed) = ContinueMultilineString(line, 0, state);
            Emit(dest, 0, end, SyntaxKind.String);
            if (!closed) return state;
            i = end;
            state = SyntaxLineState.Normal;
        }

        // Leading preprocessor check for C#, C/C++, Swift.
        if (i == 0 && lang is SyntaxLanguage.CSharp or SyntaxLanguage.Cpp or SyntaxLanguage.Swift)
        {
            int ws = SkipSpaces(line, 0);
            if (ws < len && line[ws] == '#')
            {
                if (ws > 0) Emit(dest, 0, ws, SyntaxKind.Plain);
                if (lang == SyntaxLanguage.Cpp)
                {
                    TokenizeCppPreprocessorLine(line, ws, dest);
                }
                else
                {
                    Emit(dest, ws, len - ws, SyntaxKind.Preprocessor);
                }
                return SyntaxLineState.Normal;
            }
        }

        // C# line-leading attribute line e.g. [Fact] or [GeneratedRegex(...)]
        bool lineStartsAttribute = false;
        if (i == 0 && lang == SyntaxLanguage.CSharp)
        {
            int ws = SkipSpaces(line, 0);
            if (ws + 1 < len && line[ws] == '[' && IsIdentStart(line[ws + 1]))
            {
                lineStartsAttribute = true;
            }
        }

        while (i < len)
        {
            char c = line[i];

            if (char.IsWhiteSpace(c))
            {
                int start = i;
                while (i < len && char.IsWhiteSpace(line[i])) i++;
                Emit(dest, start, i - start, SyntaxKind.Plain);
                continue;
            }

            // Line comment //
            if (c == '/' && i + 1 < len && line[i + 1] == '/')
            {
                Emit(dest, i, len - i, SyntaxKind.Comment);
                return SyntaxLineState.Normal;
            }

            // Block comment /* ... */
            if (c == '/' && i + 1 < len && line[i + 1] == '*')
            {
                int start = i;
                int depth = 1;
                i = ScanBlockComment(line, i + 2, supportsNestedBlockComment, ref depth);
                Emit(dest, start, i - start, SyntaxKind.Comment);
                if (depth > 0) return new(ModeBlockComment, 0, (byte)Math.Min(depth, 255));
                continue;
            }

            // Rust attribute #[...] or #![...]
            if (lang == SyntaxLanguage.Rust && c == '#' && ((i + 1 < len && line[i + 1] == '[') || (i + 2 < len && line[i + 1] == '!' && line[i + 2] == '[')))
            {
                int start = i;
                int close = line[i..].IndexOf(']');
                i = close >= 0 ? i + close + 1 : len;
                Emit(dest, start, i - start, SyntaxKind.Attribute);
                continue;
            }

            // C# leading attribute [AttrName...]
            if (lineStartsAttribute && c == '[')
            {
                lineStartsAttribute = false;
                int start = i;
                i++;
                while (i < len && (IsIdentPart(line[i]) || line[i] is '.' or ':')) i++;
                if (i < len && line[i] == ']') i++;
                Emit(dest, start, i - start, SyntaxKind.Attribute);
                continue;
            }

            // C# verbatim / interpolated strings: @"...", $@"...", @$"...", $"..."
            if (lang == SyntaxLanguage.CSharp && (c == '@' || c == '$'))
            {
                if (c == '@' && i + 1 < len && line[i + 1] == '"')
                {
                    int start = i;
                    var (end, closed) = ScanVerbatimDoubleString(line, i + 2);
                    Emit(dest, start, end - start, SyntaxKind.String);
                    if (!closed) return new(ModeMultilineString, StrVerbatimDouble);
                    i = end;
                    continue;
                }
                if (i + 2 < len && ((c == '$' && line[i + 1] == '@' && line[i + 2] == '"') || (c == '@' && line[i + 1] == '$' && line[i + 2] == '"')))
                {
                    int start = i;
                    var (end, closed) = ScanVerbatimDoubleString(line, i + 3);
                    Emit(dest, start, end - start, SyntaxKind.String);
                    if (!closed) return new(ModeMultilineString, StrVerbatimDouble);
                    i = end;
                    continue;
                }
                if (c == '$' && i + 1 < len && line[i + 1] == '"')
                {
                    int start = i;
                    if (i + 3 < len && line[i + 2] == '"' && line[i + 3] == '"')
                    {
                        var (end, closed) = ScanTripleQuote(line, i + 4, '"');
                        Emit(dest, start, end - start, SyntaxKind.String);
                        if (!closed) return new(ModeMultilineString, StrTripleDouble);
                        i = end;
                        continue;
                    }
                    i = ScanQuotedString(line, i + 2, '"');
                    Emit(dest, start, i - start, SyntaxKind.String);
                    continue;
                }
            }

            // Annotations / Decorators (@Override, @Component, @MainActor)
            if (c == '@' && lang is SyntaxLanguage.Java or SyntaxLanguage.Kotlin or SyntaxLanguage.Swift or SyntaxLanguage.TypeScript or SyntaxLanguage.JavaScript
                && i + 1 < len && IsIdentStart(line[i + 1]))
            {
                int start = i;
                i += 2;
                while (i < len && IsIdentPart(line[i])) i++;
                Emit(dest, start, i - start, SyntaxKind.Attribute);
                continue;
            }

            // Rust raw string r"..." / r#"..."# / br#"..."#
            if (lang == SyntaxLanguage.Rust && (c == 'r' || (c == 'b' && i + 1 < len && line[i + 1] == 'r')))
            {
                int start = i;
                int p = c == 'b' ? i + 2 : i + 1;
                int hashes = 0;
                while (p < len && line[p] == '#' && hashes < 32) { hashes++; p++; }
                if (p < len && line[p] == '"')
                {
                    var (end, closed) = ScanRustRawString(line, p + 1, hashes);
                    Emit(dest, start, end - start, SyntaxKind.String);
                    if (!closed) return new(ModeMultilineString, StrRustRaw, (byte)hashes);
                    i = end;
                    continue;
                }
            }

            // C++ raw string R"(...)"
            if (lang == SyntaxLanguage.Cpp && c == 'R' && i + 2 < len && line[i + 1] == '"' && line[i + 2] == '(')
            {
                int start = i;
                var (end, closed) = ScanCppRawString(line, i + 3);
                Emit(dest, start, end - start, SyntaxKind.String);
                if (!closed) return new(ModeMultilineString, StrCppRaw);
                i = end;
                continue;
            }

            // Triple-quoted strings """...""" (C#, Java, Kotlin, Swift)
            if (c == '"' && lang is SyntaxLanguage.CSharp or SyntaxLanguage.Java or SyntaxLanguage.Kotlin or SyntaxLanguage.Swift
                && i + 2 < len && line[i + 1] == '"' && line[i + 2] == '"')
            {
                int start = i;
                var (end, closed) = ScanTripleQuote(line, i + 3, '"');
                Emit(dest, start, end - start, SyntaxKind.String);
                if (!closed) return new(ModeMultilineString, StrTripleDouble);
                i = end;
                continue;
            }

            // Double-quoted string
            if (c == '"')
            {
                int start = i;
                i = ScanQuotedString(line, i + 1, '"');
                Emit(dest, start, i - start, SyntaxKind.String);
                continue;
            }

            // Backtick string (JS, TS, Go)
            if (c == '`' && lang is SyntaxLanguage.JavaScript or SyntaxLanguage.TypeScript or SyntaxLanguage.Go)
            {
                int start = i;
                var (end, closed) = ScanBacktickString(line, i + 1, allowEscape: lang != SyntaxLanguage.Go);
                Emit(dest, start, end - start, SyntaxKind.String);
                if (!closed) return new(ModeMultilineString, StrBacktick, lang == SyntaxLanguage.Go ? (byte)1 : (byte)0);
                i = end;
                continue;
            }

            // Single-quoted string or char literal (and Rust lifetimes 'a / 'static)
            if (c == '\'')
            {
                if (lang == SyntaxLanguage.Rust)
                {
                    int start = i;
                    if (i + 1 < len && line[i + 1] == '\\')
                    {
                        i = ScanQuotedString(line, i + 1, '\'');
                        Emit(dest, start, i - start, SyntaxKind.String);
                        continue;
                    }
                    if (i + 2 < len && line[i + 2] == '\'')
                    {
                        i += 3;
                        Emit(dest, start, 3, SyntaxKind.String);
                        continue;
                    }
                    if (i + 1 < len && IsIdentStart(line[i + 1]))
                    {
                        i += 2;
                        while (i < len && IsIdentPart(line[i])) i++;
                        Emit(dest, start, i - start, SyntaxKind.Attribute);
                        continue;
                    }
                }
                else
                {
                    int start = i;
                    i = ScanQuotedString(line, i + 1, '\'');
                    Emit(dest, start, i - start, SyntaxKind.String);
                    continue;
                }
            }

            // Number
            if (char.IsAsciiDigit(c) || (c == '.' && i + 1 < len && char.IsAsciiDigit(line[i + 1])))
            {
                int start = i;
                i = ScanNumber(line, i);
                Emit(dest, start, i - start, SyntaxKind.Number);
                continue;
            }

            // Identifier / keyword / type
            if (IsIdentStart(c))
            {
                int start = i;
                i++;
                while (i < len && IsIdentPart(line[i])) i++;
                var ident = line[start..i];

                // Rust macro invocation foo!
                if (lang == SyntaxLanguage.Rust && i < len && line[i] == '!' && (i + 1 >= len || line[i + 1] != '='))
                {
                    i++;
                    Emit(dest, start, i - start, SyntaxKind.Preprocessor);
                    continue;
                }

                var kind = ClassifyCLikeIdentifier(ident, lang);
                Emit(dest, start, i - start, kind);
                continue;
            }

            Emit(dest, i, 1, SyntaxKind.Plain);
            i++;
        }

        return SyntaxLineState.Normal;
    }

    static SyntaxKind ClassifyCLikeIdentifier(ReadOnlySpan<char> ident, SyntaxLanguage lang)
    {
        var (keywords, types) = lang switch
        {
            SyntaxLanguage.CSharp => (CSharpKeywords, CSharpTypes),
            SyntaxLanguage.Cpp => (CppKeywords, CppTypes),
            SyntaxLanguage.JavaScript or SyntaxLanguage.TypeScript => (JsTsKeywords, JsTsTypes),
            SyntaxLanguage.Rust => (RustKeywords, RustTypes),
            SyntaxLanguage.Go => (GoKeywords, GoTypes),
            SyntaxLanguage.Java => (JavaKeywords, JavaTypes),
            SyntaxLanguage.Kotlin => (KotlinKeywords, KotlinTypes),
            SyntaxLanguage.Swift => (SwiftKeywords, SwiftTypes),
            _ => (CSharpKeywords, CSharpTypes)
        };

        if (keywords.Contains(ident)) return SyntaxKind.Keyword;
        if (types.Contains(ident)) return SyntaxKind.TypeName;
        if (lang != SyntaxLanguage.Cpp && lang != SyntaxLanguage.Go && IsPascalCaseType(ident)) return SyntaxKind.TypeName;
        return SyntaxKind.Plain;
    }

    static void TokenizeCppPreprocessorLine(ReadOnlySpan<char> line, int start, List<SyntaxSpan> dest)
    {
        int len = line.Length;
        int i = start + 1;
        while (i < len && char.IsWhiteSpace(line[i])) i++;
        while (i < len && IsIdentPart(line[i])) i++;
        Emit(dest, start, i - start, SyntaxKind.Preprocessor);

        while (i < len)
        {
            char c = line[i];
            if (c == '/' && i + 1 < len && line[i + 1] == '/')
            {
                Emit(dest, i, len - i, SyntaxKind.Comment);
                return;
            }
            if (c == '"' || c == '<')
            {
                char close = c == '"' ? '"' : '>';
                int s = i;
                i++;
                while (i < len && line[i] != close) i++;
                if (i < len) i++;
                Emit(dest, s, i - s, SyntaxKind.String);
                continue;
            }
            if (char.IsAsciiDigit(c))
            {
                int s = i;
                i = ScanNumber(line, i);
                Emit(dest, s, i - s, SyntaxKind.Number);
                continue;
            }
            Emit(dest, i, 1, SyntaxKind.Preprocessor);
            i++;
        }
    }

    static SyntaxLineState TokenizePython(ReadOnlySpan<char> line, SyntaxLineState state, List<SyntaxSpan> dest)
    {
        int i = 0;
        int len = line.Length;

        if (state.Mode == ModeMultilineString)
        {
            var (end, closed) = ContinueMultilineString(line, 0, state);
            Emit(dest, 0, end, SyntaxKind.String);
            if (!closed) return state;
            i = end;
            state = SyntaxLineState.Normal;
        }

        // Decorator @name
        if (i == 0)
        {
            int ws = SkipSpaces(line, 0);
            if (ws < len && line[ws] == '@')
            {
                if (ws > 0) Emit(dest, 0, ws, SyntaxKind.Plain);
                int s = ws;
                int p = ws + 1;
                while (p < len && (IsIdentPart(line[p]) || line[p] == '.')) p++;
                Emit(dest, s, p - s, SyntaxKind.Attribute);
                i = p;
            }
        }

        while (i < len)
        {
            char c = line[i];
            if (char.IsWhiteSpace(c))
            {
                int s = i;
                while (i < len && char.IsWhiteSpace(line[i])) i++;
                Emit(dest, s, i - s, SyntaxKind.Plain);
                continue;
            }
            if (c == '#')
            {
                Emit(dest, i, len - i, SyntaxKind.Comment);
                return SyntaxLineState.Normal;
            }

            // Optional string prefixes: r, f, b, u (up to 2 chars)
            int prefixLen = PythonStringPrefixLength(line, i);
            if (prefixLen >= 0)
            {
                int start = i;
                int q = i + prefixLen;
                char quote = line[q];
                if (q + 2 < len && line[q + 1] == quote && line[q + 2] == quote)
                {
                    var (end, closed) = ScanTripleQuote(line, q + 3, quote);
                    Emit(dest, start, end - start, SyntaxKind.String);
                    if (!closed) return new(ModeMultilineString, quote == '"' ? StrTripleDouble : StrTripleSingle);
                    i = end;
                    continue;
                }
                i = ScanQuotedString(line, q + 1, quote);
                Emit(dest, start, i - start, SyntaxKind.String);
                continue;
            }

            if (char.IsAsciiDigit(c) || (c == '.' && i + 1 < len && char.IsAsciiDigit(line[i + 1])))
            {
                int s = i;
                i = ScanNumber(line, i);
                Emit(dest, s, i - s, SyntaxKind.Number);
                continue;
            }

            if (IsIdentStart(c))
            {
                int s = i;
                i++;
                while (i < len && IsIdentPart(line[i])) i++;
                var ident = line[s..i];
                var kind = PythonKeywords.Contains(ident) ? SyntaxKind.Keyword
                    : PythonTypes.Contains(ident) || IsPascalCaseType(ident) ? SyntaxKind.TypeName
                    : SyntaxKind.Plain;
                Emit(dest, s, i - s, kind);
                continue;
            }

            Emit(dest, i, 1, SyntaxKind.Plain);
            i++;
        }

        return SyntaxLineState.Normal;
    }

    static int PythonStringPrefixLength(ReadOnlySpan<char> line, int pos)
    {
        int len = line.Length;
        char c0 = line[pos];
        if (c0 is '"' or '\'') return 0;
        static bool IsPrefixChar(char ch) => ch is 'r' or 'R' or 'f' or 'F' or 'b' or 'B' or 'u' or 'U';
        if (IsPrefixChar(c0) && pos + 1 < len)
        {
            if (line[pos + 1] is '"' or '\'') return 1;
            if (IsPrefixChar(line[pos + 1]) && pos + 2 < len && line[pos + 2] is '"' or '\'') return 2;
        }
        return -1;
    }

    static SyntaxLineState TokenizeJson(ReadOnlySpan<char> line, SyntaxLineState state, List<SyntaxSpan> dest)
    {
        int i = 0;
        int len = line.Length;

        if (state.Mode == ModeBlockComment)
        {
            int depth = 1;
            int end = ScanBlockComment(line, 0, false, ref depth);
            Emit(dest, 0, end, SyntaxKind.Comment);
            if (depth > 0) return new(ModeBlockComment, 0, 1);
            i = end;
        }

        while (i < len)
        {
            char c = line[i];
            if (char.IsWhiteSpace(c))
            {
                int s = i;
                while (i < len && char.IsWhiteSpace(line[i])) i++;
                Emit(dest, s, i - s, SyntaxKind.Plain);
                continue;
            }
            if (c == '/' && i + 1 < len && line[i + 1] == '/')
            {
                Emit(dest, i, len - i, SyntaxKind.Comment);
                return SyntaxLineState.Normal;
            }
            if (c == '/' && i + 1 < len && line[i + 1] == '*')
            {
                int s = i;
                int depth = 1;
                i = ScanBlockComment(line, i + 2, false, ref depth);
                Emit(dest, s, i - s, SyntaxKind.Comment);
                if (depth > 0) return new(ModeBlockComment, 0, 1);
                continue;
            }
            if (c == '"')
            {
                int s = i;
                i = ScanQuotedString(line, i + 1, '"');
                int after = SkipSpaces(line, i);
                bool isPropertyName = after < len && line[after] == ':';
                Emit(dest, s, i - s, isPropertyName ? SyntaxKind.Attribute : SyntaxKind.String);
                continue;
            }
            if (char.IsAsciiDigit(c) || (c == '-' && i + 1 < len && char.IsAsciiDigit(line[i + 1])))
            {
                int s = i;
                if (c == '-') i++;
                i = ScanNumber(line, i);
                Emit(dest, s, i - s, SyntaxKind.Number);
                continue;
            }
            if (char.IsAsciiLetter(c))
            {
                int s = i;
                while (i < len && char.IsAsciiLetter(line[i])) i++;
                var word = line[s..i];
                bool isKw = word.Equals("true", StringComparison.Ordinal)
                    || word.Equals("false", StringComparison.Ordinal)
                    || word.Equals("null", StringComparison.Ordinal);
                Emit(dest, s, i - s, isKw ? SyntaxKind.Keyword : SyntaxKind.Plain);
                continue;
            }
            Emit(dest, i, 1, SyntaxKind.Plain);
            i++;
        }
        return SyntaxLineState.Normal;
    }

    static SyntaxLineState TokenizeXml(ReadOnlySpan<char> line, SyntaxLineState state, List<SyntaxSpan> dest)
    {
        int i = 0;
        int len = line.Length;
        bool inTag = state.Mode == ModeXmlTag;

        if (state.Mode == ModeXmlComment)
        {
            int close = line.IndexOf("-->", StringComparison.Ordinal);
            if (close < 0)
            {
                Emit(dest, 0, len, SyntaxKind.Comment);
                return state;
            }
            Emit(dest, 0, close + 3, SyntaxKind.Comment);
            i = close + 3;
            inTag = false;
        }

        while (i < len)
        {
            if (inTag)
            {
                char c = line[i];
                if (char.IsWhiteSpace(c))
                {
                    int s = i;
                    while (i < len && char.IsWhiteSpace(line[i])) i++;
                    Emit(dest, s, i - s, SyntaxKind.Plain);
                    continue;
                }
                if (c == '>' || (c == '/' && i + 1 < len && line[i + 1] == '>'))
                {
                    int step = c == '/' ? 2 : 1;
                    Emit(dest, i, step, SyntaxKind.Plain);
                    i += step;
                    inTag = false;
                    continue;
                }
                if (c is '"' or '\'')
                {
                    int s = i;
                    i++;
                    while (i < len && line[i] != c) i++;
                    if (i < len) i++;
                    Emit(dest, s, i - s, SyntaxKind.String);
                    continue;
                }
                if (IsXmlNameStart(c))
                {
                    int s = i;
                    i++;
                    while (i < len && IsXmlNamePart(line[i])) i++;
                    Emit(dest, s, i - s, SyntaxKind.Attribute);
                    continue;
                }
                Emit(dest, i, 1, SyntaxKind.Plain);
                i++;
                continue;
            }

            if (line[i] == '<')
            {
                if (line[i..].StartsWith("<!--", StringComparison.Ordinal))
                {
                    int close = line[(i + 4)..].IndexOf("-->", StringComparison.Ordinal);
                    if (close < 0)
                    {
                        Emit(dest, i, len - i, SyntaxKind.Comment);
                        return new(ModeXmlComment);
                    }
                    int end = i + 4 + close + 3;
                    Emit(dest, i, end - i, SyntaxKind.Comment);
                    i = end;
                    continue;
                }
                if (line[i..].StartsWith("<?", StringComparison.Ordinal) || line[i..].StartsWith("<!", StringComparison.Ordinal))
                {
                    int close = line[i..].IndexOf('>');
                    int end = close >= 0 ? i + close + 1 : len;
                    Emit(dest, i, end - i, SyntaxKind.Preprocessor);
                    i = end;
                    continue;
                }
                int tagStart = i;
                int p = i + 1;
                if (p < len && line[p] == '/') p++;
                if (p < len && IsXmlNameStart(line[p]))
                {
                    Emit(dest, tagStart, p - tagStart, SyntaxKind.Plain);
                    int nameStart = p;
                    p++;
                    while (p < len && IsXmlNamePart(line[p])) p++;
                    Emit(dest, nameStart, p - nameStart, SyntaxKind.Keyword);
                    i = p;
                    inTag = true;
                    continue;
                }
            }

            int plainStart = i;
            i++;
            while (i < len && line[i] != '<') i++;
            Emit(dest, plainStart, i - plainStart, SyntaxKind.Plain);
        }

        return inTag ? new(ModeXmlTag) : SyntaxLineState.Normal;
    }

    static SyntaxLineState TokenizeCss(ReadOnlySpan<char> line, SyntaxLineState state, List<SyntaxSpan> dest)
    {
        int i = 0;
        int len = line.Length;

        if (state.Mode == ModeBlockComment)
        {
            int depth = 1;
            int end = ScanBlockComment(line, 0, false, ref depth);
            Emit(dest, 0, end, SyntaxKind.Comment);
            if (depth > 0) return new(ModeBlockComment, 0, 1);
            i = end;
        }

        while (i < len)
        {
            char c = line[i];
            if (char.IsWhiteSpace(c))
            {
                int s = i;
                while (i < len && char.IsWhiteSpace(line[i])) i++;
                Emit(dest, s, i - s, SyntaxKind.Plain);
                continue;
            }
            if (c == '/' && i + 1 < len && line[i + 1] == '*')
            {
                int s = i;
                int depth = 1;
                i = ScanBlockComment(line, i + 2, false, ref depth);
                Emit(dest, s, i - s, SyntaxKind.Comment);
                if (depth > 0) return new(ModeBlockComment, 0, 1);
                continue;
            }
            if (c == '/' && i + 1 < len && line[i + 1] == '/')
            {
                Emit(dest, i, len - i, SyntaxKind.Comment);
                return SyntaxLineState.Normal;
            }
            if (c is '"' or '\'')
            {
                int s = i;
                i = ScanQuotedString(line, i + 1, c);
                Emit(dest, s, i - s, SyntaxKind.String);
                continue;
            }
            if (c == '@' && i + 1 < len && IsIdentStart(line[i + 1]))
            {
                int s = i;
                i += 2;
                while (i < len && (IsIdentPart(line[i]) || line[i] == '-')) i++;
                Emit(dest, s, i - s, SyntaxKind.Preprocessor);
                continue;
            }
            if (c == '#' && i + 1 < len && IsHexDigit(line[i + 1]))
            {
                int s = i;
                i++;
                while (i < len && IsHexDigit(line[i])) i++;
                int digits = i - s - 1;
                Emit(dest, s, i - s, digits is 3 or 4 or 6 or 8 ? SyntaxKind.Number : SyntaxKind.TypeName);
                continue;
            }
            if ((c == '.' || c == '#') && i + 1 < len && (IsIdentStart(line[i + 1]) || line[i + 1] == '-'))
            {
                int s = i;
                i += 2;
                while (i < len && (IsIdentPart(line[i]) || line[i] == '-')) i++;
                Emit(dest, s, i - s, SyntaxKind.TypeName);
                continue;
            }
            if (char.IsAsciiDigit(c))
            {
                int s = i;
                i = ScanNumber(line, i);
                while (i < len && (char.IsAsciiLetter(line[i]) || line[i] == '%')) i++;
                Emit(dest, s, i - s, SyntaxKind.Number);
                continue;
            }
            if (IsIdentStart(c) || (c == '-' && i + 1 < len && (line[i + 1] == '-' || char.IsAsciiLetter(line[i + 1]))))
            {
                int s = i;
                i++;
                while (i < len && (IsIdentPart(line[i]) || line[i] == '-')) i++;
                int after = SkipSpaces(line, i);
                var ident = line[s..i];
                var kind = after < len && line[after] == ':'
                    ? SyntaxKind.Attribute
                    : CssKeywords.Contains(ident) ? SyntaxKind.Keyword : SyntaxKind.Plain;
                Emit(dest, s, i - s, kind);
                continue;
            }
            Emit(dest, i, 1, SyntaxKind.Plain);
            i++;
        }
        return SyntaxLineState.Normal;
    }

    static SyntaxLineState TokenizePowerShell(ReadOnlySpan<char> line, SyntaxLineState state, List<SyntaxSpan> dest)
    {
        int i = 0;
        int len = line.Length;

        if (state.Mode == ModePsBlockComment)
        {
            int close = line.IndexOf("#>", StringComparison.Ordinal);
            if (close < 0)
            {
                Emit(dest, 0, len, SyntaxKind.Comment);
                return state;
            }
            Emit(dest, 0, close + 2, SyntaxKind.Comment);
            i = close + 2;
        }
        else if (state.Mode == ModeMultilineString)
        {
            char quote = state.SubMode == StrPsHereSingle ? '\'' : '"';
            if (len >= 2 && line[0] == quote && line[1] == '@')
            {
                Emit(dest, 0, 2, SyntaxKind.String);
                i = 2;
            }
            else
            {
                Emit(dest, 0, len, SyntaxKind.String);
                return state;
            }
        }

        while (i < len)
        {
            char c = line[i];
            if (char.IsWhiteSpace(c))
            {
                int s = i;
                while (i < len && char.IsWhiteSpace(line[i])) i++;
                Emit(dest, s, i - s, SyntaxKind.Plain);
                continue;
            }
            if (c == '<' && i + 1 < len && line[i + 1] == '#')
            {
                int close = line[(i + 2)..].IndexOf("#>", StringComparison.Ordinal);
                if (close < 0)
                {
                    Emit(dest, i, len - i, SyntaxKind.Comment);
                    return new(ModePsBlockComment);
                }
                int end = i + 2 + close + 2;
                Emit(dest, i, end - i, SyntaxKind.Comment);
                i = end;
                continue;
            }
            if (c == '#')
            {
                Emit(dest, i, len - i, SyntaxKind.Comment);
                return SyntaxLineState.Normal;
            }
            if (c == '@' && i + 1 < len && line[i + 1] is '"' or '\'')
            {
                char q = line[i + 1];
                int after = SkipSpaces(line, i + 2);
                if (after == len)
                {
                    Emit(dest, i, len - i, SyntaxKind.String);
                    return new(ModeMultilineString, q == '\'' ? StrPsHereSingle : StrPsHereDouble);
                }
            }
            if (c == '"')
            {
                int s = i;
                i++;
                while (i < len)
                {
                    if (line[i] == '`' && i + 1 < len) { i += 2; continue; }
                    if (line[i] == '"') { i++; break; }
                    i++;
                }
                Emit(dest, s, i - s, SyntaxKind.String);
                continue;
            }
            if (c == '\'')
            {
                int s = i;
                i++;
                while (i < len)
                {
                    if (line[i] == '\'')
                    {
                        if (i + 1 < len && line[i + 1] == '\'') { i += 2; continue; }
                        i++;
                        break;
                    }
                    i++;
                }
                Emit(dest, s, i - s, SyntaxKind.String);
                continue;
            }
            if (c == '$' && i + 1 < len && (IsIdentStart(line[i + 1]) || line[i + 1] is '{' or '?' or '^' or '$'))
            {
                int s = i;
                i++;
                if (line[i] == '{')
                {
                    int close = line[i..].IndexOf('}');
                    i = close >= 0 ? i + close + 1 : len;
                }
                else
                {
                    i++;
                    while (i < len && (IsIdentPart(line[i]) || line[i] == ':')) i++;
                }
                var varName = line[s..i];
                bool isLiteral = varName.Equals("$true", StringComparison.OrdinalIgnoreCase)
                    || varName.Equals("$false", StringComparison.OrdinalIgnoreCase)
                    || varName.Equals("$null", StringComparison.OrdinalIgnoreCase);
                Emit(dest, s, i - s, isLiteral ? SyntaxKind.Keyword : SyntaxKind.Attribute);
                continue;
            }
            if (c == '[' && i + 1 < len && IsIdentStart(line[i + 1]))
            {
                int s = i;
                int p = i + 1;
                while (p < len && (IsIdentPart(line[p]) || line[p] is '.' or '[' or ']'))
                {
                    if (line[p] == ']') { p++; break; }
                    p++;
                }
                if (p > i + 1 && line[p - 1] == ']')
                {
                    Emit(dest, s, p - s, SyntaxKind.TypeName);
                    i = p;
                    continue;
                }
            }
            if (c == '-' && i + 1 < len && char.IsAsciiLetter(line[i + 1]) && (i == 0 || char.IsWhiteSpace(line[i - 1])))
            {
                int s = i;
                i += 2;
                while (i < len && IsIdentPart(line[i])) i++;
                Emit(dest, s, i - s, SyntaxKind.Preprocessor);
                continue;
            }
            if (char.IsAsciiDigit(c))
            {
                int s = i;
                i = ScanNumber(line, i);
                Emit(dest, s, i - s, SyntaxKind.Number);
                continue;
            }
            if (IsIdentStart(c))
            {
                int s = i;
                i++;
                while (i < len && (IsIdentPart(line[i]) || line[i] == '-')) i++;
                var ident = line[s..i];
                Emit(dest, s, i - s, PowerShellKeywords.Contains(ident) ? SyntaxKind.Keyword : SyntaxKind.Plain);
                continue;
            }
            Emit(dest, i, 1, SyntaxKind.Plain);
            i++;
        }
        return SyntaxLineState.Normal;
    }

    static SyntaxLineState TokenizeBash(ReadOnlySpan<char> line, SyntaxLineState state, List<SyntaxSpan> dest)
    {
        int i = 0;
        int len = line.Length;
        if (len >= 2 && line[0] == '#' && line[1] == '!')
        {
            Emit(dest, 0, len, SyntaxKind.Preprocessor);
            return SyntaxLineState.Normal;
        }

        while (i < len)
        {
            char c = line[i];
            if (char.IsWhiteSpace(c))
            {
                int s = i;
                while (i < len && char.IsWhiteSpace(line[i])) i++;
                Emit(dest, s, i - s, SyntaxKind.Plain);
                continue;
            }
            if (c == '#')
            {
                Emit(dest, i, len - i, SyntaxKind.Comment);
                return SyntaxLineState.Normal;
            }
            if (c is '"' or '\'')
            {
                int s = i;
                i = c == '"' ? ScanQuotedString(line, i + 1, '"') : ScanUnescapedString(line, i + 1, '\'');
                Emit(dest, s, i - s, SyntaxKind.String);
                continue;
            }
            if (c == '$' && i + 1 < len)
            {
                int s = i;
                i++;
                if (line[i] == '{')
                {
                    int close = line[i..].IndexOf('}');
                    i = close >= 0 ? i + close + 1 : len;
                }
                else if (IsIdentStart(line[i]))
                {
                    while (i < len && IsIdentPart(line[i])) i++;
                }
                else
                {
                    i++;
                }
                Emit(dest, s, i - s, SyntaxKind.Attribute);
                continue;
            }
            if (char.IsAsciiDigit(c))
            {
                int s = i;
                i = ScanNumber(line, i);
                Emit(dest, s, i - s, SyntaxKind.Number);
                continue;
            }
            if (IsIdentStart(c))
            {
                int s = i;
                i++;
                while (i < len && IsIdentPart(line[i])) i++;
                var ident = line[s..i];
                Emit(dest, s, i - s, BashKeywords.Contains(ident) ? SyntaxKind.Keyword : SyntaxKind.Plain);
                continue;
            }
            Emit(dest, i, 1, SyntaxKind.Plain);
            i++;
        }
        return SyntaxLineState.Normal;
    }

    static SyntaxLineState TokenizeSql(ReadOnlySpan<char> line, SyntaxLineState state, List<SyntaxSpan> dest)
    {
        int i = 0;
        int len = line.Length;

        if (state.Mode == ModeBlockComment)
        {
            int depth = 1;
            int end = ScanBlockComment(line, 0, false, ref depth);
            Emit(dest, 0, end, SyntaxKind.Comment);
            if (depth > 0) return new(ModeBlockComment, 0, 1);
            i = end;
        }
        else if (state.Mode == ModeMultilineString && state.SubMode == StrSqlSingle)
        {
            var (end, closed) = ScanDoubledQuoteString(line, 0, '\'');
            Emit(dest, 0, end, SyntaxKind.String);
            if (!closed) return state;
            i = end;
        }

        while (i < len)
        {
            char c = line[i];
            if (char.IsWhiteSpace(c))
            {
                int s = i;
                while (i < len && char.IsWhiteSpace(line[i])) i++;
                Emit(dest, s, i - s, SyntaxKind.Plain);
                continue;
            }
            if (c == '-' && i + 1 < len && line[i + 1] == '-')
            {
                Emit(dest, i, len - i, SyntaxKind.Comment);
                return SyntaxLineState.Normal;
            }
            if (c == '/' && i + 1 < len && line[i + 1] == '*')
            {
                int s = i;
                int depth = 1;
                i = ScanBlockComment(line, i + 2, false, ref depth);
                Emit(dest, s, i - s, SyntaxKind.Comment);
                if (depth > 0) return new(ModeBlockComment, 0, 1);
                continue;
            }
            if (c == '\'')
            {
                int s = i;
                var (end, closed) = ScanDoubledQuoteString(line, i + 1, '\'');
                Emit(dest, s, end - s, SyntaxKind.String);
                if (!closed) return new(ModeMultilineString, StrSqlSingle);
                i = end;
                continue;
            }
            if (c == '"' || c == '`')
            {
                int s = i;
                i = ScanUnescapedString(line, i + 1, c);
                Emit(dest, s, i - s, SyntaxKind.Attribute);
                continue;
            }
            if (c is '@' or '$' or ':' && i + 1 < len && IsIdentStart(line[i + 1]))
            {
                int s = i;
                i += 2;
                while (i < len && IsIdentPart(line[i])) i++;
                Emit(dest, s, i - s, SyntaxKind.Attribute);
                continue;
            }
            if (char.IsAsciiDigit(c))
            {
                int s = i;
                i = ScanNumber(line, i);
                Emit(dest, s, i - s, SyntaxKind.Number);
                continue;
            }
            if (IsIdentStart(c))
            {
                int s = i;
                i++;
                while (i < len && IsIdentPart(line[i])) i++;
                var ident = line[s..i];
                var kind = SqlKeywords.Contains(ident) ? SyntaxKind.Keyword
                    : SqlTypes.Contains(ident) ? SyntaxKind.TypeName
                    : SyntaxKind.Plain;
                Emit(dest, s, i - s, kind);
                continue;
            }
            Emit(dest, i, 1, SyntaxKind.Plain);
            i++;
        }
        return SyntaxLineState.Normal;
    }

    static SyntaxLineState TokenizeMarkdown(ReadOnlySpan<char> line, SyntaxLineState state, List<SyntaxSpan> dest)
    {
        int len = line.Length;
        int ws = SkipSpaces(line, 0);

        if (state.Mode == ModeMarkdownFence)
        {
            char fenceChar = state.Depth == 1 ? '~' : '`';
            if (ws + 2 < len && line[ws] == fenceChar && line[ws + 1] == fenceChar && line[ws + 2] == fenceChar)
            {
                Emit(dest, 0, len, SyntaxKind.Preprocessor);
                return SyntaxLineState.Normal;
            }
            var innerLang = (SyntaxLanguage)state.SubMode;
            if (innerLang != SyntaxLanguage.Plain && innerLang != SyntaxLanguage.Markdown)
            {
                TokenizeLine(line, innerLang, SyntaxLineState.Normal, dest);
            }
            else
            {
                Emit(dest, 0, len, SyntaxKind.String);
            }
            return state;
        }

        // Opening code fence ```lang or ~~~lang
        if (ws + 2 < len && ((line[ws] == '`' && line[ws + 1] == '`' && line[ws + 2] == '`')
            || (line[ws] == '~' && line[ws + 1] == '~' && line[ws + 2] == '~')))
        {
            byte fenceType = line[ws] == '~' ? (byte)1 : (byte)0;
            int p = ws + 3;
            while (p < len && line[p] == line[ws]) p++;
            var langHint = line[p..].Trim();
            int space = langHint.IndexOf(' ');
            if (space >= 0) langHint = langHint[..space];
            var inner = langHint.IsEmpty ? SyntaxLanguage.Plain : DetectLanguage(langHint.ToString());
            Emit(dest, 0, len, SyntaxKind.Preprocessor);
            return new(ModeMarkdownFence, (byte)inner, fenceType);
        }

        // Heading # ...
        if (ws < len && line[ws] == '#')
        {
            int p = ws;
            while (p < len && line[p] == '#') p++;
            if (p - ws <= 6 && (p == len || line[p] == ' '))
            {
                Emit(dest, 0, len, SyntaxKind.Keyword);
                return SyntaxLineState.Normal;
            }
        }

        // Blockquote >
        if (ws < len && line[ws] == '>')
        {
            Emit(dest, 0, len, SyntaxKind.Comment);
            return SyntaxLineState.Normal;
        }

        // Horizontal rule --- / *** / ___
        var trimmed = line[ws..].TrimEnd();
        if (trimmed.Length >= 3 && (trimmed[0] is '-' or '*' or '_'))
        {
            char ruleChar = trimmed[0];
            bool allRule = true;
            for (int k = 0; k < trimmed.Length; k++)
            {
                if (trimmed[k] != ruleChar && trimmed[k] != ' ') { allRule = false; break; }
            }
            if (allRule)
            {
                Emit(dest, 0, len, SyntaxKind.Preprocessor);
                return SyntaxLineState.Normal;
            }
        }

        int i = 0;
        if (ws > 0)
        {
            Emit(dest, 0, ws, SyntaxKind.Plain);
            i = ws;
        }

        // List marker (- , * , + , 1. )
        if (i + 1 < len && line[i] is '-' or '*' or '+' && line[i + 1] == ' ')
        {
            Emit(dest, i, 2, SyntaxKind.Preprocessor);
            i += 2;
        }
        else if (i < len && char.IsAsciiDigit(line[i]))
        {
            int p = i;
            while (p < len && char.IsAsciiDigit(line[p])) p++;
            if (p + 1 < len && line[p] is '.' or ')' && line[p + 1] == ' ')
            {
                Emit(dest, i, p + 2 - i, SyntaxKind.Preprocessor);
                i = p + 2;
            }
        }

        while (i < len)
        {
            char c = line[i];
            if (c == '`')
            {
                int s = i;
                int close = line[(i + 1)..].IndexOf('`');
                if (close >= 0)
                {
                    int end = i + 1 + close + 1;
                    Emit(dest, s, end - s, SyntaxKind.String);
                    i = end;
                    continue;
                }
            }
            if (c == '*' && i + 1 < len && line[i + 1] == '*')
            {
                int close = line[(i + 2)..].IndexOf("**", StringComparison.Ordinal);
                if (close >= 0)
                {
                    int end = i + 2 + close + 2;
                    Emit(dest, i, end - i, SyntaxKind.TypeName);
                    i = end;
                    continue;
                }
            }
            if (c == '[')
            {
                int closeBracket = line[(i + 1)..].IndexOf(']');
                if (closeBracket >= 0)
                {
                    int afterBracket = i + 1 + closeBracket + 1;
                    if (afterBracket < len && line[afterBracket] == '(')
                    {
                        int closeParen = line[(afterBracket + 1)..].IndexOf(')');
                        if (closeParen >= 0)
                        {
                            Emit(dest, i, afterBracket - i, SyntaxKind.TypeName);
                            int end = afterBracket + 1 + closeParen + 1;
                            Emit(dest, afterBracket, end - afterBracket, SyntaxKind.Attribute);
                            i = end;
                            continue;
                        }
                    }
                }
            }
            Emit(dest, i, 1, SyntaxKind.Plain);
            i++;
        }

        return SyntaxLineState.Normal;
    }

    static int ScanBlockComment(ReadOnlySpan<char> line, int start, bool nested, ref int depth)
    {
        int i = start;
        int len = line.Length;
        while (i < len)
        {
            if (nested && line[i] == '/' && i + 1 < len && line[i + 1] == '*')
            {
                depth++;
                i += 2;
                continue;
            }
            if (line[i] == '*' && i + 1 < len && line[i + 1] == '/')
            {
                depth--;
                i += 2;
                if (depth <= 0) return i;
                continue;
            }
            i++;
        }
        return len;
    }

    static (int End, bool Closed) ContinueMultilineString(ReadOnlySpan<char> line, int start, SyntaxLineState state)
    {
        return state.SubMode switch
        {
            StrVerbatimDouble => ScanVerbatimDoubleString(line, start),
            StrTripleDouble => ScanTripleQuote(line, start, '"'),
            StrTripleSingle => ScanTripleQuote(line, start, '\''),
            StrBacktick => ScanBacktickString(line, start, allowEscape: state.Depth == 0),
            StrRustRaw => ScanRustRawString(line, start, state.Depth),
            StrCppRaw => ScanCppRawString(line, start),
            StrSqlSingle => ScanDoubledQuoteString(line, start, '\''),
            _ => (line.Length, true)
        };
    }

    static (int End, bool Closed) ScanVerbatimDoubleString(ReadOnlySpan<char> line, int start)
    {
        int i = start;
        int len = line.Length;
        while (i < len)
        {
            if (line[i] == '"')
            {
                if (i + 1 < len && line[i + 1] == '"') { i += 2; continue; }
                return (i + 1, true);
            }
            i++;
        }
        return (len, false);
    }

    static (int End, bool Closed) ScanDoubledQuoteString(ReadOnlySpan<char> line, int start, char quote)
    {
        int i = start;
        int len = line.Length;
        while (i < len)
        {
            if (line[i] == quote)
            {
                if (i + 1 < len && line[i + 1] == quote) { i += 2; continue; }
                return (i + 1, true);
            }
            i++;
        }
        return (len, false);
    }

    static (int End, bool Closed) ScanTripleQuote(ReadOnlySpan<char> line, int start, char quote)
    {
        int i = start;
        int len = line.Length;
        while (i < len)
        {
            if (line[i] == '\\' && i + 1 < len) { i += 2; continue; }
            if (line[i] == quote && i + 2 < len && line[i + 1] == quote && line[i + 2] == quote)
            {
                return (i + 3, true);
            }
            i++;
        }
        return (len, false);
    }

    static (int End, bool Closed) ScanBacktickString(ReadOnlySpan<char> line, int start, bool allowEscape)
    {
        int i = start;
        int len = line.Length;
        while (i < len)
        {
            if (allowEscape && line[i] == '\\' && i + 1 < len) { i += 2; continue; }
            if (line[i] == '`') return (i + 1, true);
            i++;
        }
        return (len, false);
    }

    static (int End, bool Closed) ScanRustRawString(ReadOnlySpan<char> line, int start, int hashes)
    {
        int i = start;
        int len = line.Length;
        while (i < len)
        {
            if (line[i] == '"')
            {
                int matched = 0;
                while (matched < hashes && i + 1 + matched < len && line[i + 1 + matched] == '#') matched++;
                if (matched == hashes) return (i + 1 + hashes, true);
            }
            i++;
        }
        return (len, false);
    }

    static (int End, bool Closed) ScanCppRawString(ReadOnlySpan<char> line, int start)
    {
        int close = line[start..].IndexOf(")\"", StringComparison.Ordinal);
        return close >= 0 ? (start + close + 2, true) : (line.Length, false);
    }

    static int ScanQuotedString(ReadOnlySpan<char> line, int start, char quote)
    {
        int i = start;
        int len = line.Length;
        while (i < len)
        {
            if (line[i] == '\\' && i + 1 < len) { i += 2; continue; }
            if (line[i] == quote) return i + 1;
            i++;
        }
        return len;
    }

    static int ScanUnescapedString(ReadOnlySpan<char> line, int start, char quote)
    {
        int i = start;
        int len = line.Length;
        while (i < len)
        {
            if (line[i] == quote) return i + 1;
            i++;
        }
        return len;
    }

    static int ScanNumber(ReadOnlySpan<char> line, int start)
    {
        int i = start;
        int len = line.Length;
        if (line[i] == '0' && i + 1 < len && line[i + 1] is 'x' or 'X' or 'b' or 'B' or 'o' or 'O')
        {
            i += 2;
            while (i < len && (IsHexDigit(line[i]) || line[i] == '_')) i++;
        }
        else
        {
            while (i < len && (char.IsAsciiDigit(line[i]) || line[i] == '_')) i++;
            if (i + 1 < len && line[i] == '.' && char.IsAsciiDigit(line[i + 1]))
            {
                i++;
                while (i < len && (char.IsAsciiDigit(line[i]) || line[i] == '_')) i++;
            }
            if (i < len && line[i] is 'e' or 'E')
            {
                int exp = i + 1;
                if (exp < len && line[exp] is '+' or '-') exp++;
                if (exp < len && char.IsAsciiDigit(line[exp]))
                {
                    i = exp + 1;
                    while (i < len && (char.IsAsciiDigit(line[i]) || line[i] == '_')) i++;
                }
            }
        }
        // Numeric suffix e.g. f, d, m, u, ul, i64, u32, usize, j
        while (i < len && (char.IsAsciiLetterOrDigit(line[i]) || line[i] == '_')) i++;
        return i;
    }

    static int SkipSpaces(ReadOnlySpan<char> line, int start)
    {
        int i = start;
        while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
        return i;
    }

    static bool IsIdentStart(char c) => c == '_' || char.IsLetter(c);
    static bool IsIdentPart(char c) => c == '_' || char.IsLetterOrDigit(c);
    static bool IsHexDigit(char c) => char.IsAsciiDigit(c) || c is (>= 'a' and <= 'f') or (>= 'A' and <= 'F');
    static bool IsXmlNameStart(char c) => c is '_' or ':' || char.IsLetter(c);
    static bool IsXmlNamePart(char c) => c is '_' or ':' or '-' or '.' || char.IsLetterOrDigit(c);

    static bool IsPascalCaseType(ReadOnlySpan<char> ident)
    {
        if (ident.Length < 2 || !char.IsAsciiLetterUpper(ident[0])) return false;
        for (int k = 1; k < ident.Length; k++)
        {
            if (char.IsAsciiLetterLower(ident[k])) return true;
        }
        return false;
    }

    static void Emit(List<SyntaxSpan> dest, int start, int length, SyntaxKind kind)
    {
        if (length <= 0) return;
        if (dest.Count > 0)
        {
            var prev = dest[^1];
            if (prev.Kind == kind && prev.Start + prev.Length == start)
            {
                dest[^1] = new(prev.Start, prev.Length + length, kind);
                return;
            }
        }
        dest.Add(new(start, length, kind));
    }
}

/// <summary>Shared internal OOXML/ODF streaming and archive helpers used by both ContentReader and RichDocumentStructure.</summary>
internal static class OfficeXmlHelpers
{
    public const long MaxDocumentXmlBytes = 8 * 1024 * 1024;
    public const long MaxWorkbookXmlBytes = 16 * 1024 * 1024;
    public const long MaxAuxXmlBytes = 4 * 1024 * 1024;
    public const int MaxSharedStrings = 250_000;
    public const int MaxSharedStringTotalChars = 4_000_000;

    const string WordNs = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    const string DrawingNs = "http://schemas.openxmlformats.org/drawingml/2006/main";
    const string PresentationNs = "http://schemas.openxmlformats.org/presentationml/2006/main";
    const string OdtTextNs = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public static XmlReaderSettings CreateXmlSettings(long maxChars) => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = maxChars,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true
    };

    public static ZipArchiveEntry? FindEntry(ZipArchive zip, string path)
    {
        string normalized = path.Replace('\\', '/').TrimStart('/');
        var exact = zip.GetEntry(normalized);
        if (exact is not null) return exact;
        foreach (var entry in zip.Entries)
        {
            if (string.Equals(entry.FullName.Replace('\\', '/').TrimStart('/'), normalized, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }
        return null;
    }

    public static bool IsWordNamespaceOrUnprefixed(XmlReader xml)
        => xml.Prefix is "w" or "" || string.Equals(xml.NamespaceURI, WordNs, StringComparison.Ordinal);

    public static bool IsDrawingNamespaceOrUnprefixed(XmlReader xml)
        => xml.Prefix is "a" or "" || string.Equals(xml.NamespaceURI, DrawingNs, StringComparison.Ordinal);

    public static bool IsPresentationNamespaceOrUnprefixed(XmlReader xml)
        => xml.Prefix is "p" or "" || string.Equals(xml.NamespaceURI, PresentationNs, StringComparison.Ordinal);

    public static bool IsWordOrDrawingNamespaceOrUnprefixed(XmlReader xml)
        => xml.Prefix is "w" or "a" or ""
            || string.Equals(xml.NamespaceURI, WordNs, StringComparison.Ordinal)
            || string.Equals(xml.NamespaceURI, DrawingNs, StringComparison.Ordinal);

    public static bool IsDocxTextElement(XmlReader xml)
        => xml.LocalName == "t" && IsWordOrDrawingNamespaceOrUnprefixed(xml);

    public static bool IsDrawingTextElement(XmlReader xml)
        => xml.LocalName == "t" && IsDrawingNamespaceOrUnprefixed(xml);

    public static bool IsOdtTextElement(XmlReader xml)
        => xml.LocalName is "p" or "h" or "span" or "a"
            && (xml.Prefix is "text" or "" || string.Equals(xml.NamespaceURI, OdtTextNs, StringComparison.Ordinal));

    /// <summary>Subtrees completely omitted during plain-text .docx extraction (prevents shape/drawing/revision ID leaks such as -900429522).</summary>
    public static bool IsDocxSkippedElement(string localName) => localName is
        "drawing" or "pict" or "Fallback" or "fldData" or "instrText" or "delText" or "del" or "moveFrom"
        or "rPr" or "pPr" or "sectPr" or "tblPr" or "tblGrid" or "trPr" or "tcPr"
        or "object" or "oleObject" or "binData" or "commentReference" or "footnoteReference" or "endnoteReference";

    /// <summary>Subtrees omitted during structured .docx parsing (keeps pPr/rPr so heading/bold/italic/list metadata can be read).</summary>
    public static bool IsDocxStructureSkippedElement(string localName) => localName is
        "drawing" or "pict" or "Fallback" or "fldData" or "instrText" or "delText" or "del" or "moveFrom"
        or "sectPr" or "tblPr" or "tblGrid" or "trPr" or "tcPr"
        or "object" or "oleObject" or "binData" or "commentReference" or "footnoteReference" or "endnoteReference";

    public static bool IsOdtSkippedElement(string localName) => localName is
        "automatic-styles" or "styles" or "font-face-decls" or "scripts" or "meta"
        or "tracked-changes" or "deletion" or "annotation" or "binary-data"
        or "frame" or "object" or "object-ole" or "custom-shape" or "g"
        or "sequence-decls" or "variable-decls" or "user-field-decls"
        or "bibliography-configuration" or "linenumbering-configuration" or "notes-configuration" or "forms";

    static readonly string Spaces64 = new(' ', 64);

    public static ReadOnlySpan<char> Spaces(int count)
        => Spaces64.AsSpan(0, Math.Clamp(count, 1, Spaces64.Length));

    public static int ParseOdtSpaceCount(XmlReader xml)
    {
        string? raw = GetAttr(xml, "c");
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int c) ? Math.Clamp(c, 1, 64) : 1;
    }

    public static string? GetAttr(XmlReader xml, string localName)
    {
        if (!xml.HasAttributes) return null;
        string? direct = xml.GetAttribute(localName);
        if (direct is not null) return direct;
        for (int i = 0; i < xml.AttributeCount; i++)
        {
            xml.MoveToAttribute(i);
            if (xml.LocalName == localName)
            {
                string val = xml.Value;
                xml.MoveToElement();
                return val;
            }
        }
        xml.MoveToElement();
        return null;
    }

    public static bool ParseWordBool(string? val, bool defaultTrue)
    {
        if (val is null) return defaultTrue;
        return !val.Equals("0", StringComparison.Ordinal)
            && !val.Equals("false", StringComparison.OrdinalIgnoreCase)
            && !val.Equals("off", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsMonospaceFont(string? fontName)
    {
        if (string.IsNullOrWhiteSpace(fontName)) return false;
        return fontName.Contains("Consolas", StringComparison.OrdinalIgnoreCase)
            || fontName.Contains("Courier", StringComparison.OrdinalIgnoreCase)
            || fontName.Contains("Cascadia", StringComparison.OrdinalIgnoreCase)
            || fontName.Contains("JetBrains", StringComparison.OrdinalIgnoreCase)
            || fontName.Contains("Fira Code", StringComparison.OrdinalIgnoreCase)
            || fontName.Contains("Menlo", StringComparison.OrdinalIgnoreCase)
            || fontName.Contains("Monaco", StringComparison.OrdinalIgnoreCase)
            || fontName.Contains("Mono", StringComparison.OrdinalIgnoreCase);
    }

    public static List<(int Number, ZipArchiveEntry Entry)> GetOrderedSlideEntries(ZipArchive zip)
    {
        var list = new List<(int Number, ZipArchiveEntry Entry)>();
        foreach (var entry in zip.Entries)
        {
            string full = entry.FullName.Replace('\\', '/');
            const string Prefix = "ppt/slides/slide";
            const string Suffix = ".xml";
            if (full.Length > Prefix.Length + Suffix.Length
                && full.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
                && full.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase))
            {
                var numSpan = full.AsSpan(Prefix.Length, full.Length - Prefix.Length - Suffix.Length);
                if (int.TryParse(numSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num) && num > 0)
                {
                    list.Add((num, entry));
                }
            }
        }
        list.Sort(static (a, b) => a.Number.CompareTo(b.Number));
        return list;
    }

    public static ZipArchiveEntry? FindNotesEntry(ZipArchive zip, int slideNumber)
    {
        var relsEntry = FindEntry(zip, $"ppt/slides/_rels/slide{slideNumber}.xml.rels");
        if (relsEntry is not null && relsEntry.Length <= MaxAuxXmlBytes)
        {
            try
            {
                using var stream = relsEntry.Open();
                using var xml = XmlReader.Create(stream, CreateXmlSettings(MaxAuxXmlBytes));
                while (xml.Read())
                {
                    if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "Relationship")
                    {
                        string? type = GetAttr(xml, "Type");
                        string? target = GetAttr(xml, "Target");
                        if (!string.IsNullOrWhiteSpace(target)
                            && ((type is not null && type.EndsWith("/notesSlide", StringComparison.OrdinalIgnoreCase))
                                || target.Contains("notesSlide", StringComparison.OrdinalIgnoreCase)))
                        {
                            string resolved = ResolveRelativeZipPath("ppt/slides", target);
                            var entry = FindEntry(zip, resolved);
                            if (entry is not null) return entry;
                        }
                    }
                }
            }
            catch (XmlException)
            {
                // Fall back to direct numbered notesSlide path.
            }
        }
        return FindEntry(zip, $"ppt/notesSlides/notesSlide{slideNumber}.xml");
    }

    public static (string Text, bool Partial) ExtractDrawingMlText(
        ZipArchiveEntry entry,
        int maxChars,
        bool skipChromePlaceholders,
        CancellationToken token)
    {
        using var stream = entry.Open();
        using var xml = XmlReader.Create(stream, CreateXmlSettings(MaxDocumentXmlBytes));
        var output = new StringBuilder(Math.Min(4096, maxChars));
        int skipDepth = 0;
        int shapeDepth = 0;
        bool shapeIsChrome = false;
        int paragraphDepth = 0;
        int textElementDepth = 0;
        int tableRowDepth = 0;
        int tableCellDepth = 0;
        bool rowHasCellContent = false;
        bool cellHasContent = false;
        bool hasEmittedContent = false;
        char pendingSeparator = '\0';
        bool partial = false;

        void AppendRaw(ReadOnlySpan<char> span)
        {
            if (span.IsEmpty || partial) return;
            int remaining = maxChars + 1 - output.Length;
            if (remaining <= 0) { partial = true; return; }
            if (span.Length >= remaining) { output.Append(span[..remaining]); partial = true; }
            else output.Append(span);
        }

        void Emit(ReadOnlySpan<char> span)
        {
            if (span.IsEmpty || partial) return;
            if (pendingSeparator != '\0')
            {
                Span<char> sep = [pendingSeparator];
                pendingSeparator = '\0';
                AppendRaw(sep);
                if (partial) return;
            }
            AppendRaw(span);
            hasEmittedContent = true;
            if (tableCellDepth > 0) { cellHasContent = true; rowHasCellContent = true; }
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
                        if (xml.LocalName is "Fallback" or "extLst")
                        {
                            if (!xml.IsEmptyElement) skipDepth = 1;
                            break;
                        }
                        if (xml.LocalName == "sp" && IsPresentationNamespaceOrUnprefixed(xml))
                        {
                            if (!xml.IsEmptyElement)
                            {
                                shapeDepth++;
                                if (shapeDepth == 1) shapeIsChrome = false;
                            }
                            break;
                        }
                        if (skipChromePlaceholders && shapeDepth == 1 && xml.LocalName == "ph")
                        {
                            string? phType = GetAttr(xml, "type");
                            if (phType is "sldNum" or "ftr" or "hdr" or "dt") shapeIsChrome = true;
                            break;
                        }
                        if (xml.LocalName == "tr" && IsDrawingNamespaceOrUnprefixed(xml))
                        {
                            if (!xml.IsEmptyElement)
                            {
                                tableRowDepth++;
                                if (tableRowDepth == 1) rowHasCellContent = false;
                            }
                            break;
                        }
                        if (xml.LocalName == "tc" && IsDrawingNamespaceOrUnprefixed(xml))
                        {
                            if (!xml.IsEmptyElement)
                            {
                                tableCellDepth++;
                                if (tableCellDepth == 1) cellHasContent = false;
                            }
                            break;
                        }
                        if (xml.LocalName == "p" && IsDrawingNamespaceOrUnprefixed(xml))
                        {
                            if (hasEmittedContent && !shapeIsChrome)
                            {
                                pendingSeparator = tableRowDepth == 1 && tableCellDepth == 1 && rowHasCellContent && !cellHasContent ? '\t' : '\n';
                            }
                            if (!xml.IsEmptyElement) paragraphDepth++;
                            break;
                        }
                        if (paragraphDepth > 0 && !shapeIsChrome)
                        {
                            if (IsDrawingTextElement(xml))
                            {
                                if (!xml.IsEmptyElement) textElementDepth++;
                            }
                            else if (xml.LocalName == "br") Emit("\n");
                            else if (xml.LocalName == "tab") Emit("\t");
                        }
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                    case XmlNodeType.SignificantWhitespace:
                        if (skipDepth == 0 && !shapeIsChrome && paragraphDepth > 0 && textElementDepth > 0)
                        {
                            Emit(xml.Value.AsSpan());
                        }
                        break;
                    case XmlNodeType.Whitespace:
                        if (skipDepth == 0 && !shapeIsChrome && paragraphDepth > 0 && textElementDepth > 0)
                        {
                            var ws = xml.Value.AsSpan();
                            if (!ws.Contains('\n') && !ws.Contains('\r')) Emit(ws);
                        }
                        break;
                    case XmlNodeType.EndElement:
                        if (skipDepth > 0) { skipDepth--; break; }
                        if (textElementDepth > 0 && IsDrawingTextElement(xml)) textElementDepth--;
                        else if (paragraphDepth > 0 && xml.LocalName == "p" && IsDrawingNamespaceOrUnprefixed(xml)) paragraphDepth--;
                        else if (tableCellDepth > 0 && xml.LocalName == "tc" && IsDrawingNamespaceOrUnprefixed(xml)) tableCellDepth--;
                        else if (tableRowDepth > 0 && xml.LocalName == "tr" && IsDrawingNamespaceOrUnprefixed(xml)) tableRowDepth--;
                        else if (shapeDepth > 0 && xml.LocalName == "sp" && IsPresentationNamespaceOrUnprefixed(xml))
                        {
                            shapeDepth--;
                            if (shapeDepth == 0) shapeIsChrome = false;
                        }
                        break;
                }
                if (output.Length > maxChars) { partial = true; break; }
            }
        }
        catch (XmlException error)
        {
            throw new InvalidDataException("Documento Office XML inválido.", error);
        }

        if (output.Length > maxChars)
        {
            partial = true;
            output.Length = maxChars;
            if (output.Length > 0 && char.IsHighSurrogate(output[^1])) output.Length--;
        }
        return (output.ToString(), partial);
    }

    public static List<string> ReadSharedStrings(ZipArchive zip, CancellationToken token, out bool truncated)
    {
        truncated = false;
        var entry = FindEntry(zip, "xl/sharedStrings.xml");
        if (entry is null) return [];
        if (entry.Length > MaxWorkbookXmlBytes)
        {
            truncated = true;
            return [];
        }

        var strings = new List<string>(128);
        int totalChars = 0;
        using var stream = entry.Open();
        using var xml = XmlReader.Create(stream, CreateXmlSettings(MaxWorkbookXmlBytes));
        bool inSi = false;
        int skipDepth = 0;
        int textDepth = 0;
        var sb = new StringBuilder(64);
        try
        {
            while (xml.Read())
            {
                token.ThrowIfCancellationRequested();
                switch (xml.NodeType)
                {
                    case XmlNodeType.Element:
                        if (skipDepth > 0) { if (!xml.IsEmptyElement) skipDepth++; break; }
                        if (xml.LocalName == "si")
                        {
                            if (strings.Count >= MaxSharedStrings || totalChars >= MaxSharedStringTotalChars)
                            {
                                truncated = true;
                                return strings;
                            }
                            sb.Clear();
                            if (xml.IsEmptyElement) strings.Add("");
                            else inSi = true;
                        }
                        else if (inSi)
                        {
                            if (xml.LocalName == "rPh")
                            {
                                if (!xml.IsEmptyElement) skipDepth = 1;
                            }
                            else if (xml.LocalName == "t")
                            {
                                if (!xml.IsEmptyElement) textDepth++;
                            }
                        }
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                    case XmlNodeType.SignificantWhitespace:
                        if (skipDepth == 0 && inSi && textDepth > 0) sb.Append(xml.Value);
                        break;
                    case XmlNodeType.Whitespace:
                        if (skipDepth == 0 && inSi && textDepth > 0)
                        {
                            var ws = xml.Value.AsSpan();
                            if (!ws.Contains('\n') && !ws.Contains('\r')) sb.Append(ws);
                        }
                        break;
                    case XmlNodeType.EndElement:
                        if (skipDepth > 0) { skipDepth--; break; }
                        if (textDepth > 0 && xml.LocalName == "t") textDepth--;
                        else if (inSi && xml.LocalName == "si")
                        {
                            string s = sb.ToString();
                            strings.Add(s);
                            totalChars += s.Length;
                            inSi = false;
                        }
                        break;
                }
            }
        }
        catch (XmlException error)
        {
            throw new InvalidDataException("Documento Office XML inválido.", error);
        }
        return strings;
    }

    public static List<(int Number, string Name, ZipArchiveEntry Entry)> GetOrderedWorksheetEntries(ZipArchive zip, CancellationToken token)
    {
        var rels = new Dictionary<string, string>(StringComparer.Ordinal);
        var relsEntry = FindEntry(zip, "xl/_rels/workbook.xml.rels");
        if (relsEntry is not null && relsEntry.Length <= MaxAuxXmlBytes)
        {
            try
            {
                using var stream = relsEntry.Open();
                using var xml = XmlReader.Create(stream, CreateXmlSettings(MaxAuxXmlBytes));
                while (xml.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "Relationship")
                    {
                        string? id = GetAttr(xml, "Id");
                        string? target = GetAttr(xml, "Target");
                        if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(target))
                        {
                            rels[id] = ResolveRelativeZipPath("xl", target);
                        }
                    }
                }
            }
            catch (XmlException)
            {
                // Continue with workbook/fallback discovery.
            }
        }

        var ordered = new List<(int Number, string Name, ZipArchiveEntry Entry)>();
        var workbookEntry = FindEntry(zip, "xl/workbook.xml");
        if (workbookEntry is not null && workbookEntry.Length <= MaxAuxXmlBytes)
        {
            try
            {
                using var stream = workbookEntry.Open();
                using var xml = XmlReader.Create(stream, CreateXmlSettings(MaxAuxXmlBytes));
                int index = 0;
                while (xml.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "sheet")
                    {
                        index++;
                        string name = GetAttr(xml, "name") ?? $"Hoja {index}";
                        string? relId = xml.GetAttribute("id", RelNs) ?? xml.GetAttribute("r:id");
                        ZipArchiveEntry? targetEntry = null;
                        if (!string.IsNullOrWhiteSpace(relId) && rels.TryGetValue(relId, out string? targetPath))
                        {
                            targetEntry = FindEntry(zip, targetPath);
                        }
                        targetEntry ??= FindEntry(zip, $"xl/worksheets/sheet{index}.xml");
                        if (targetEntry is not null)
                        {
                            ordered.Add((index, name, targetEntry));
                        }
                    }
                }
            }
            catch (XmlException error)
            {
                throw new InvalidDataException("Documento Office XML inválido.", error);
            }
        }

        if (ordered.Count > 0) return ordered;

        // Fallback: enumerate xl/worksheets/sheet*.xml sorted numerically.
        var fallback = new List<(int Number, ZipArchiveEntry Entry)>();
        foreach (var entry in zip.Entries)
        {
            string full = entry.FullName.Replace('\\', '/');
            const string Prefix = "xl/worksheets/sheet";
            const string Suffix = ".xml";
            if (full.Length > Prefix.Length + Suffix.Length
                && full.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
                && full.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase))
            {
                var numSpan = full.AsSpan(Prefix.Length, full.Length - Prefix.Length - Suffix.Length);
                if (int.TryParse(numSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num) && num > 0)
                {
                    fallback.Add((num, entry));
                }
            }
        }
        fallback.Sort(static (a, b) => a.Number.CompareTo(b.Number));
        for (int i = 0; i < fallback.Count; i++)
        {
            ordered.Add((i + 1, $"Hoja {fallback[i].Number}", fallback[i].Entry));
        }
        return ordered;
    }

    public static (string Text, bool Partial) ExtractWorksheetText(
        ZipArchiveEntry entry,
        IReadOnlyList<string> sharedStrings,
        int maxChars,
        CancellationToken token)
    {
        using var stream = entry.Open();
        using var xml = XmlReader.Create(stream, CreateXmlSettings(MaxWorkbookXmlBytes));
        var output = new StringBuilder(Math.Min(16384, maxChars));
        var cellBuf = new StringBuilder(32);

        bool inRow = false;
        bool rowHasContent = false;
        bool hasAnyRow = false;
        bool inCell = false;
        string? cellType = null;
        int skipDepth = 0;
        bool inValue = false;
        bool inInlineStr = false;
        int inlineTextDepth = 0;
        bool partial = false;

        void AppendBounded(ReadOnlySpan<char> span)
        {
            if (span.IsEmpty || partial) return;
            int remaining = maxChars + 1 - output.Length;
            if (remaining <= 0) { partial = true; return; }
            if (span.Length >= remaining) { output.Append(span[..remaining]); partial = true; }
            else output.Append(span);
        }

        void FlushCell()
        {
            if (!inCell) return;
            inCell = false;
            string value = ResolveCellValue(cellType, cellBuf.ToString(), sharedStrings);
            cellBuf.Clear();
            cellType = null;
            if (string.IsNullOrWhiteSpace(value)) return;
            if (!rowHasContent)
            {
                if (hasAnyRow) AppendBounded("\n");
                rowHasContent = true;
                hasAnyRow = true;
            }
            else
            {
                AppendBounded("\t");
            }
            AppendBounded(value.AsSpan());
        }

        try
        {
            while (xml.Read())
            {
                token.ThrowIfCancellationRequested();
                switch (xml.NodeType)
                {
                    case XmlNodeType.Element:
                        if (skipDepth > 0) { if (!xml.IsEmptyElement) skipDepth++; break; }
                        if (xml.LocalName == "row")
                        {
                            if (!xml.IsEmptyElement)
                            {
                                inRow = true;
                                rowHasContent = false;
                            }
                            break;
                        }
                        if (inRow && xml.LocalName == "c")
                        {
                            if (!xml.IsEmptyElement)
                            {
                                inCell = true;
                                cellType = GetAttr(xml, "t");
                                cellBuf.Clear();
                                inValue = false;
                                inInlineStr = false;
                                inlineTextDepth = 0;
                            }
                            break;
                        }
                        if (inCell)
                        {
                            if (xml.LocalName is "f" or "rPh")
                            {
                                if (!xml.IsEmptyElement) skipDepth = 1;
                            }
                            else if (xml.LocalName == "v")
                            {
                                if (!xml.IsEmptyElement) inValue = true;
                            }
                            else if (xml.LocalName == "is")
                            {
                                if (!xml.IsEmptyElement) inInlineStr = true;
                            }
                            else if (inInlineStr && xml.LocalName == "t")
                            {
                                if (!xml.IsEmptyElement) inlineTextDepth++;
                            }
                        }
                        break;
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                    case XmlNodeType.SignificantWhitespace:
                        if (skipDepth == 0 && inCell && (inValue || inlineTextDepth > 0)) cellBuf.Append(xml.Value);
                        break;
                    case XmlNodeType.Whitespace:
                        if (skipDepth == 0 && inCell && inlineTextDepth > 0)
                        {
                            var ws = xml.Value.AsSpan();
                            if (!ws.Contains('\n') && !ws.Contains('\r')) cellBuf.Append(ws);
                        }
                        break;
                    case XmlNodeType.EndElement:
                        if (skipDepth > 0) { skipDepth--; break; }
                        if (inCell)
                        {
                            if (inlineTextDepth > 0 && xml.LocalName == "t") inlineTextDepth--;
                            else if (inInlineStr && xml.LocalName == "is") inInlineStr = false;
                            else if (inValue && xml.LocalName == "v") inValue = false;
                            else if (xml.LocalName == "c") FlushCell();
                        }
                        else if (inRow && xml.LocalName == "row")
                        {
                            inRow = false;
                            rowHasContent = false;
                        }
                        break;
                }
                if (output.Length > maxChars) { partial = true; break; }
            }
        }
        catch (XmlException error)
        {
            throw new InvalidDataException("Documento Office XML inválido.", error);
        }

        if (output.Length > maxChars)
        {
            partial = true;
            output.Length = maxChars;
            if (output.Length > 0 && char.IsHighSurrogate(output[^1])) output.Length--;
        }
        return (output.ToString(), partial);
    }

    public static string ResolveCellValue(string? cellType, string rawValue, IReadOnlyList<string> sharedStrings)
    {
        if (string.IsNullOrEmpty(rawValue)) return "";
        if (string.Equals(cellType, "s", StringComparison.Ordinal))
        {
            if (int.TryParse(rawValue.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)
                && idx >= 0 && idx < sharedStrings.Count)
            {
                return sharedStrings[idx];
            }
            return "";
        }
        if (string.Equals(cellType, "b", StringComparison.Ordinal))
        {
            return rawValue.Trim() switch
            {
                "1" => "TRUE",
                "0" => "FALSE",
                _ => rawValue.Trim()
            };
        }
        return rawValue;
    }

    public static int ParseColumnIndex(string? cellRef)
    {
        if (string.IsNullOrWhiteSpace(cellRef)) return -1;
        int col = 0;
        int letters = 0;
        for (int i = 0; i < cellRef.Length; i++)
        {
            char c = cellRef[i];
            if (c is >= 'A' and <= 'Z')
            {
                col = col * 26 + (c - 'A' + 1);
                letters++;
            }
            else if (c is >= 'a' and <= 'z')
            {
                col = col * 26 + (c - 'a' + 1);
                letters++;
            }
            else
            {
                break;
            }
            if (letters > 4) return -1;
        }
        return letters > 0 ? col - 1 : -1;
    }

    public static string ResolveRelativeZipPath(string baseDir, string target)
    {
        string norm = target.Replace('\\', '/');
        if (norm.StartsWith('/')) return norm.TrimStart('/');
        var parts = new List<string>(baseDir.Split('/', StringSplitOptions.RemoveEmptyEntries));
        foreach (var seg in norm.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg == ".") continue;
            if (seg == "..")
            {
                if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
            }
            else
            {
                parts.Add(seg);
            }
        }
        return string.Join('/', parts);
    }

    public static string[] ExtractMatchTerms(string? queryOrExcerpt)
    {
        if (string.IsNullOrWhiteSpace(queryOrExcerpt)) return [];
        var terms = new List<string>(8);
        var sb = new StringBuilder(32);
        foreach (char c in queryOrExcerpt)
        {
            if (char.IsLetterOrDigit(c) || c == '_')
            {
                sb.Append(c);
            }
            else if (sb.Length > 0)
            {
                if (sb.Length >= 2) terms.Add(sb.ToString());
                sb.Clear();
            }
        }
        if (sb.Length >= 2) terms.Add(sb.ToString());
        return terms
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(static t => t.Length)
            .Take(10)
            .ToArray();
    }

    public static bool ContainsAnyTerm(string? text, string[] terms)
    {
        if (string.IsNullOrEmpty(text) || terms.Length == 0) return false;
        var compare = CultureInfo.InvariantCulture.CompareInfo;
        const CompareOptions opts = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        for (int i = 0; i < terms.Length; i++)
        {
            if (compare.IndexOf(text, terms[i], opts) >= 0) return true;
        }
        return false;
    }
}
