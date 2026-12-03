using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Scout.Core;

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
