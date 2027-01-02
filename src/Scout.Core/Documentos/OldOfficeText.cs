using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Scout.Core;

/// <summary>The text of Word, Excel and PowerPoint 97-2003 files and of Outlook messages, without Office.
/// The layout of each format is the one Microsoft publishes (MS-DOC, MS-XLS, MS-PPT, MS-OXMSG).</summary>
internal static class OldOfficeText
{
    static readonly Encoding Ansi = InitAnsi();
    static Encoding InitAnsi()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252);
    }

    static ushort U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
    static uint U32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
    static InvalidDataException Bad() => new("Documento de Office antiguo inválido.");

    // ---- Word ----

    /// <summary>The body and, after it, the notes, headers, comments and text boxes: the file keeps them in a row.</summary>
    internal static BoundedText Word(CompoundFile file, int maxChars, CancellationToken token)
    {
        byte[] main = file.Read("WordDocument") ?? throw Bad();
        if (main.Length < 0x60 || U16(main, 0) != 0xA5EC && U16(main, 0) != 0xA5DC) throw Bad();
        int flags = U16(main, 0x0A);
        if ((flags & 0x0100) != 0) throw new DocumentLockedException();
        var output = new BoundedText(maxChars);
        var writer = new WordWriter(output);

        // Word 6 and 95 keep the text in one piece.
        if (U16(main, 2) < 0x00C1)
        {
            int from = checked((int)U32(main, 0x18)), to = checked((int)U32(main, 0x1C));
            if (from > to || to > main.Length) throw Bad();
            writer.Write(Ansi.GetString(main, from, to - from));
            return output;
        }

        byte[] table = file.Read((flags & 0x0200) != 0 ? "1Table" : "0Table") ?? throw Bad();
        int at = checked((int)U32(main, 0x1A2)), end = checked(at + (int)U32(main, 0x1A6));
        if (end > table.Length) throw Bad();
        while (at < end && table[at] == 1) at = checked(at + 3 + U16(table, at + 1));
        if (at >= end || table[at] != 2) throw Bad();
        int length = checked((int)U32(table, at + 1));
        at += 5;
        if (length < 16 || at + (long)length > table.Length) throw Bad();
        int pieces = (length - 4) / 12;
        for (int i = 0; i < pieces && !output.Full; i++)
        {
            token.ThrowIfCancellationRequested();
            uint first = U32(table, at + i * 4), last = U32(table, at + (i + 1) * 4);
            uint place = U32(table, at + (pieces + 1) * 4 + i * 8 + 2);
            if (last < first) throw Bad();
            int count = checked((int)Math.Min(last - first, (uint)CompoundFile.MaxStreamBytes));
            bool narrow = (place & 0x40000000) != 0;
            int offset = checked((int)(place & 0x3FFFFFFF)) / (narrow ? 2 : 1);
            int bytes = checked(narrow ? count : count * 2);
            if (offset + (long)bytes > main.Length) throw Bad();
            writer.Write((narrow ? Ansi : Encoding.Unicode).GetString(main, offset, bytes));
        }
        return output;
    }

    /// <summary>Turns the control marks of Word into lines and tabs. The instructions of a field are left out; its result stays.</summary>
    sealed class WordWriter(BoundedText output)
    {
        readonly Stack<bool> fields = new();
        bool cellEnded;

        internal void Write(string text)
        {
            foreach (char c in text)
            {
                if (c == '\x13') { fields.Push(true); continue; }
                if (c == '\x14') { if (fields.TryPop(out _)) fields.Push(false); continue; }
                if (c == '\x15') { fields.TryPop(out _); continue; }
                if (fields.Contains(true)) continue;
                // A row ends with a second mark right after the one of its last cell.
                if (c == '\x07') { output.Append(cellEnded ? '\n' : '\t'); cellEnded = !cellEnded; continue; }
                cellEnded = false;
                switch (c)
                {
                    case '\r' or '\v' or '\f' or '\x0E': output.Append('\n'); break;
                    case '\x1E': output.Append('-'); break;
                    case '\t' or >= ' ': output.Append(c); break;
                }
                if (output.Full) return;
            }
        }
    }

    // ---- Excel ----

    internal static BoundedText Excel(CompoundFile file, int maxChars, List<ExtractionUnit> units, CancellationToken token)
    {
        byte[] book = file.Read("Workbook") ?? file.Read("Book") ?? throw Bad();
        var output = new BoundedText(maxChars);
        var sheets = new List<(int At, string Name)>();
        var shared = new List<string>();
        bool wide = true;

        // First the part common to the whole book: its sheets and the texts they share.
        for (int at = 0; Record(book, at, out int kind, out var data, out int next); at = next)
        {
            token.ThrowIfCancellationRequested();
            if (kind == 0x0A) break;
            if (kind == 0x2F) throw new DocumentLockedException();
            if (kind == 0x809 && data.Length >= 2) wide = U16(data, 0) >= 0x0600;
            if (kind == 0x85 && data.Length > 7 && data[5] == 0)
                sheets.Add((checked((int)U32(data, 0)), wide ? Characters(data[8..], data[6], data[7] & 1) : Ansi.GetString(data.Slice(7, Math.Min(data[6], data.Length - 7)))));
            if (kind == 0xFC) SharedTexts(book, at, shared, token);
        }

        int number = 0;
        foreach (var (start, name) in sheets)
        {
            if (++number > ContentReader.MaxXlsxSheets) { output.Cut(); break; }
            if (output.Length > 0) output.Line();
            int unit = output.Length;
            var cells = new StringBuilder();
            int row = -1;
            void Cell(int inRow, string value)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                if (cells.Length > 0) cells.Append(inRow == row ? '\t' : '\n');
                row = inRow;
                cells.Append(value);
            }

            int depth = 0, formulaRow = -1;
            for (int at = start; cells.Length <= maxChars && Record(book, at, out int kind, out var data, out int next); at = next)
            {
                token.ThrowIfCancellationRequested();
                // A chart inside the sheet opens and closes its own part.
                if (kind == 0x809) { depth++; continue; }
                if (kind == 0x0A) { if (--depth <= 0) break; continue; }
                if (depth != 1) continue;
                switch (kind)
                {
                    case 0xFD when data.Length >= 10:
                        int text = checked((int)U32(data, 6));
                        if (text < shared.Count) Cell(U16(data, 0), shared[text]);
                        break;
                    case 0x204 when data.Length > 8:
                        Cell(U16(data, 0), Text(data[6..], wide));
                        break;
                    case 0x27E when data.Length >= 10:
                        Cell(U16(data, 0), Number(Packed(U32(data, 6))));
                        break;
                    case 0xBD:
                        for (int i = 4; i + 6 <= data.Length - 2; i += 6) Cell(U16(data, 0), Number(Packed(U32(data, i + 2))));
                        break;
                    case 0x203 when data.Length >= 14:
                        Cell(U16(data, 0), Number(BinaryPrimitives.ReadDoubleLittleEndian(data[6..])));
                        break;
                    case 0x06 when data.Length >= 14:
                        if (U16(data, 12) != 0xFFFF) Cell(U16(data, 0), Number(BinaryPrimitives.ReadDoubleLittleEndian(data[6..])));
                        else if (data[6] == 0) formulaRow = U16(data, 0);
                        break;
                    case 0x207 when formulaRow >= 0 && data.Length > 2:
                        Cell(formulaRow, Text(data, wide));
                        formulaRow = -1;
                        break;
                }
            }
            if (cells.Length == 0) continue;
            output.Append($"[Hoja: {name}]\n");
            output.Append(cells.ToString());
            units.Add(new("xlsx_sheet", unit, output.Length - unit, Page: number));
            if (output.Full) break;
        }
        return output;
    }

    static bool Record(byte[] book, int at, out int kind, out ReadOnlySpan<byte> data, out int next)
    {
        kind = next = 0;
        data = default;
        if (at < 0 || at + 4 > book.Length) return false;
        kind = U16(book, at);
        int length = U16(book, at + 2);
        next = at + 4 + length;
        if (next > book.Length) return false;
        data = book.AsSpan(at + 4, length);
        return true;
    }

    static string Number(double value) => double.IsFinite(value) ? value.ToString("G15", CultureInfo.InvariantCulture) : "";

    static double Packed(uint raw)
    {
        double value = (raw & 2) != 0 ? (int)raw >> 2 : BitConverter.Int64BitsToDouble((long)(raw & 0xFFFFFFFC) << 32);
        return (raw & 1) != 0 ? value / 100 : value;
    }

    static string Text(ReadOnlySpan<byte> data, bool wide)
    {
        int count = U16(data, 0);
        return wide ? data.Length > 3 ? Characters(data[3..], count, data[2] & 1) : "" : Ansi.GetString(data.Slice(2, Math.Min(count, data.Length - 2)));
    }

    static string Characters(ReadOnlySpan<byte> data, int count, int twoBytes) =>
        twoBytes != 0 ? Encoding.Unicode.GetString(data[..Math.Min(count * 2, data.Length & ~1)]) : Encoding.Latin1.GetString(data[..Math.Min(count, data.Length)]);

    /// <summary>The texts the cells share. A record holds 8 KB and the list goes on in the next ones, also in the middle of a word.</summary>
    static void SharedTexts(byte[] book, int at, List<string> texts, CancellationToken token)
    {
        if (!Record(book, at, out _, out var data, out int next) || data.Length < 8) return;
        uint expected = U32(data, 4);
        int place = at + 12, end = next;
        bool More()
        {
            if (!Record(book, end, out int kind, out _, out int after) || kind != 0x3C) return false;
            place = end + 4;
            end = after;
            return true;
        }
        bool Skip(long bytes)
        {
            while (bytes > end - place)
            {
                bytes -= end - place;
                if (!More()) return false;
            }
            place += (int)bytes;
            return true;
        }

        int total = 0;
        var word = new StringBuilder();
        while (texts.Count < expected && texts.Count < OfficeXmlHelpers.MaxSharedStrings && total < OfficeXmlHelpers.MaxSharedStringTotalChars)
        {
            token.ThrowIfCancellationRequested();
            if (place >= end && !More()) return;
            if (end - place < 3) return;
            int count = U16(book, place), flags = book[place + 2];
            place += 3;
            long extra = 0;
            if ((flags & 8) != 0) { if (end - place < 2) return; extra += 4L * U16(book, place); place += 2; }
            if ((flags & 4) != 0) { if (end - place < 4) return; extra += U32(book, place); place += 4; }
            word.Clear();
            int width = (flags & 1) + 1;
            while (count > 0)
            {
                if (place >= end)
                {
                    // Where it goes on, it says again how wide its letters are.
                    if (!More() || place >= end) return;
                    width = (book[place++] & 1) + 1;
                }
                int take = Math.Min(count, (end - place) / width);
                if (take == 0) return;
                word.Append((width == 2 ? Encoding.Unicode : Encoding.Latin1).GetString(book, place, take * width));
                place += take * width;
                count -= take;
            }
            if (!Skip(extra)) return;
            texts.Add(word.ToString());
            total += word.Length;
        }
    }

    // ---- PowerPoint ----

    internal static BoundedText PowerPoint(CompoundFile file, int maxChars, List<ExtractionUnit> units, out int slides, CancellationToken token)
    {
        byte[] deck = file.Read("PowerPoint Document") ?? throw Bad();
        byte[] user = file.Read("Current User") ?? throw Bad();
        if (user.Length < 20) throw Bad();
        if (U32(user, 12) == 0xF3D1C4DF) throw new DocumentLockedException();

        // Every save adds to the end; the newest list says where each part is now.
        var parts = new Dictionary<uint, int>();
        uint document = 0;
        long edit = U32(user, 16);
        for (int saves = 0; edit > 0 && saves < 4096; saves++)
        {
            token.ThrowIfCancellationRequested();
            var (kind, _, data) = Atom(deck, edit);
            if (kind != 0x0FF5 || data.Length < 20) throw Bad();
            if (saves == 0) document = U32(data, 16);
            var (listKind, _, list) = Atom(deck, U32(data, 12));
            if (listKind != 0x1772) throw Bad();
            for (int i = 0; i + 4 <= list.Length;)
            {
                uint head = U32(list, i), first = head & 0xFFFFF, count = head >> 20;
                i += 4;
                for (uint n = 0; n < count && i + 4 <= list.Length; n++, i += 4) parts.TryAdd(first + n, checked((int)U32(list, i)));
            }
            long before = U32(data, 8);
            if (before >= edit) break;
            edit = before;
        }
        if (!parts.TryGetValue(document, out int root)) throw Bad();

        var shown = new List<(uint Part, uint Id, StringBuilder Outline)>();
        var notes = new Dictionary<uint, string>();
        foreach (var (kind, instance, from, length) in Children(deck, root))
        {
            if (kind != 0x0FF0 || instance is not (0 or 2)) continue;
            foreach (var item in Atoms(deck, from, length))
            {
                if (item.Kind == 0x03F3 && item.Length >= 16)
                {
                    uint part = U32(deck, item.From);
                    if (instance == 0) shown.Add((part, U32(deck, item.From + 12), new()));
                    else if (parts.TryGetValue(part, out int place)) ReadNotes(deck, place, notes);
                }
                else if (instance == 0 && shown.Count > 0) AppendText(shown[^1].Outline, deck, item);
            }
        }

        var output = new BoundedText(maxChars);
        slides = shown.Count;
        int number = 0;
        foreach (var (part, id, outline) in shown)
        {
            token.ThrowIfCancellationRequested();
            if (++number > ContentReader.MaxPptxSlides) { output.Cut(); break; }
            if (parts.TryGetValue(part, out int place)) outline.Append(PartText(deck, place));
            string text = outline.ToString().Trim('\n');
            string said = notes.GetValueOrDefault(id, "");
            if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(said)) continue;
            if (output.Length > 0) output.Line();
            int unit = output.Length;
            output.Append($"[Diapositiva {number}]\n");
            output.Append(text);
            if (!string.IsNullOrWhiteSpace(said)) { output.Line(); output.Append("[Notas]\n" + said); }
            units.Add(new("pptx_slide", unit, output.Length - unit, Page: number));
            if (output.Full) break;
        }
        return output;
    }

    static void ReadNotes(byte[] deck, int place, Dictionary<uint, string> notes)
    {
        foreach (var (kind, _, from, length) in Children(deck, place))
            if (kind == 0x03F1 && length >= 4)
            {
                notes[U32(deck, from)] = PartText(deck, place);
                return;
            }
    }

    static string PartText(byte[] deck, int place)
    {
        var text = new StringBuilder();
        var (_, _, from, length) = Header(deck, place);
        foreach (var item in Atoms(deck, from, length)) AppendText(text, deck, item);
        return text.ToString().Trim('\n');
    }

    static void AppendText(StringBuilder output, byte[] deck, (int Kind, int Instance, int From, int Length) item)
    {
        string text = item.Kind switch
        {
            0x0FA0 => Encoding.Unicode.GetString(deck, item.From, item.Length & ~1),
            0x0FA8 => Encoding.Latin1.GetString(deck, item.From, item.Length),
            _ => ""
        };
        // The number of the slide and the date are drawn over a lone asterisk.
        if (string.IsNullOrWhiteSpace(text) || text == "*") return;
        output.Append(text.Replace('\r', '\n').Replace('\v', '\n')).Append('\n');
    }

    static (int Kind, int Instance, byte[] Data) Atom(byte[] deck, long at)
    {
        var (kind, instance, from, length) = Header(deck, at);
        return (kind, instance, deck.AsSpan(from, length).ToArray());
    }

    static (int Kind, int Instance, int From, int Length) Header(byte[] deck, long at)
    {
        if (at < 0 || at + 8 > deck.Length) throw Bad();
        int place = (int)at;
        long length = U32(deck, place + 4);
        if (place + 8 + length > deck.Length) throw Bad();
        return (U16(deck, place + 2), U16(deck, place) >> 4, place + 8, (int)length);
    }

    static IEnumerable<(int Kind, int Instance, int From, int Length)> Children(byte[] deck, int place)
    {
        var (_, _, from, length) = Header(deck, place);
        for (int at = from; at + 8 <= from + length;)
        {
            var child = Header(deck, at);
            yield return child;
            at = child.From + child.Length;
        }
    }

    /// <summary>The records that hold data, in the order of the file, at any depth.</summary>
    static IEnumerable<(int Kind, int Instance, int From, int Length)> Atoms(byte[] deck, int from, int length)
    {
        for (int at = from; at + 8 <= from + length;)
        {
            var item = Header(deck, at);
            // A container is read by going into it: its first record comes right after its header.
            if ((deck[at] & 0xF) == 0xF) { at = item.From; continue; }
            yield return item;
            at = item.From + item.Length;
        }
    }

    // ---- Outlook ----

    /// <summary>Subject, people, text and names of the attachments of a message saved from Outlook.</summary>
    internal static BoundedText Outlook(CompoundFile file, int maxChars, CancellationToken token)
    {
        var output = new BoundedText(maxChars);
        string Property(string folder, string id)
        {
            if (file.Read($"{folder}__substg1.0_{id}001F") is { } wide) return Encoding.Unicode.GetString(wide).TrimEnd('\0');
            return file.Read($"{folder}__substg1.0_{id}001E") is { } narrow ? Ansi.GetString(narrow).TrimEnd('\0') : "";
        }
        foreach (string id in new[] { "0037", "0C1A", "0E04", "0E03" })
            if (Property("", id) is { Length: > 0 } value) { output.Append(value); output.Line(); }
        string body = Property("", "1000");
        if (body.Length == 0 && file.Read("__substg1.0_10130102") is { } page)
            body = HtmlTextExtractor.Extract(MailText.Decode(page, null), maxChars, token).Text;
        output.Append(body.Replace("\r\n", "\n"));
        foreach (string folder in file.Names.Where(name => name.StartsWith("__attach_version1.0_", StringComparison.OrdinalIgnoreCase) && name.Contains('/'))
            .Select(name => name[..(name.IndexOf('/') + 1)]).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            string name = Property(folder, "3707") is { Length: > 0 } full ? full : Property(folder, "3704");
            if (name.Length > 0) { output.Line(); output.Append(name); }
        }
        return output;
    }
}
