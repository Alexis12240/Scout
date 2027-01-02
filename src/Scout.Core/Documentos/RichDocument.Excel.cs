using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Scout.Core;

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
        if (!info.Exists || info.Length > DocumentKinds.MaxContainerBytes)
        {
            return new([], info.Exists && info.Length > DocumentKinds.MaxContainerBytes);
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
