using System.Text;

namespace Scout.Core;

/// <summary>The words of a rich text file (.rtf), without its formatting, images or lists of fonts.</summary>
internal static class RtfText
{
    static readonly HashSet<string> Hidden = new(StringComparer.Ordinal)
    {
        "fonttbl", "colortbl", "stylesheet", "info", "pict", "themedata", "colorschememapping", "datastore", "listtable", "listoverridetable",
        "rsidtbl", "generator", "xmlnstbl", "mmathPr", "latentstyles", "fldinst", "revtbl", "filetbl", "bkmkstart", "bkmkend", "objdata",
        "pgdsctbl", "listpicture", "pntext", "nonshppict", "template", "userprops", "wgrffmtfilter", "ftnsep", "ftnsepc", "aftnsep", "aftnsepc", "xe", "tc"
    };
    static readonly HashSet<string> OwnLine = new(StringComparer.Ordinal) { "header", "headerl", "headerr", "headerf", "footer", "footerl", "footerr", "footerf", "footnote", "annotation", "shptxt" };

    readonly record struct Group(bool Skip, int AfterUnicode);

    internal static BoundedText Extract(ReadOnlySpan<byte> file, int maxChars, CancellationToken token)
    {
        if (file.StartsWith("\uFEFF"u8)) file = file[3..];
        if (!file.StartsWith("{\\rtf"u8)) throw new InvalidDataException("Documento RTF inválido.");
        var output = new BoundedText(maxChars);
        var groups = new Stack<Group>();
        var now = new Group(false, 1);
        var encoding = MailText.Named("windows-1252")!;
        var bytes = new List<byte>();
        int ignore = 0;
        bool starred = false;

        void Flush()
        {
            if (bytes.Count == 0) return;
            output.Append(encoding.GetString(bytes.ToArray()));
            bytes.Clear();
        }
        void Byte(byte value)
        {
            if (ignore > 0) { ignore--; return; }
            if (!now.Skip) bytes.Add(value);
        }
        void Mark(char mark)
        {
            Flush();
            if (!now.Skip) output.Append(mark);
        }

        for (int i = 0; i < file.Length && !output.Full;)
        {
            if ((i & 0xFFF) == 0) token.ThrowIfCancellationRequested();
            byte c = file[i++];
            if (c == '{') { Flush(); groups.Push(now); starred = false; ignore = 0; continue; }
            if (c == '}')
            {
                Flush();
                ignore = 0;
                if (!groups.TryPop(out now) || groups.Count == 0) break;
                continue;
            }
            if (c is (byte)'\r' or (byte)'\n') continue;
            if (c != '\\') { Byte(c); continue; }
            if (i >= file.Length) break;
            c = file[i++];
            if (!char.IsAsciiLetter((char)c))
            {
                switch ((char)c)
                {
                    case '\'':
                        if (i + 2 <= file.Length && Hex(file[i]) is >= 0 and var high && Hex(file[i + 1]) is >= 0 and var low) Byte((byte)(high * 16 + low));
                        i += 2;
                        break;
                    case '*': starred = true; break;
                    case '~': Mark(' '); break;
                    case '_': Mark('-'); break;
                    case '\r' or '\n': Mark('\n'); break;
                    case '\\' or '{' or '}': Byte(c); break;
                }
                continue;
            }
            int start = i - 1;
            while (i < file.Length && char.IsAsciiLetter((char)file[i]) && i - start < 32) i++;
            string word = Encoding.ASCII.GetString(file[start..i]);
            bool negative = i < file.Length && file[i] == '-';
            if (negative) i++;
            long value = 0;
            bool hasValue = false;
            while (i < file.Length && char.IsAsciiDigit((char)file[i])) { value = Math.Min(value * 10 + file[i++] - '0', int.MaxValue); hasValue = true; }
            if (negative) value = -value;
            if (i < file.Length && file[i] == ' ') i++;

            if (starred && !OwnLine.Contains(word) && word != "shpinst") now = now with { Skip = true };
            starred = false;
            if (Hidden.Contains(word)) { Flush(); now = now with { Skip = true }; continue; }
            if (OwnLine.Contains(word)) { Flush(); if (!now.Skip) output.Line(); continue; }
            switch (word)
            {
                case "par" or "line" or "row" or "sect" or "page": Mark('\n'); break;
                case "tab" or "cell" or "nestcell": Mark('\t'); break;
                case "emdash": Mark('—'); break;
                case "endash": Mark('–'); break;
                case "bullet": Mark('•'); break;
                case "lquote": Mark('‘'); break;
                case "rquote": Mark('’'); break;
                case "ldblquote": Mark('“'); break;
                case "rdblquote": Mark('”'); break;
                case "ansicpg": encoding = MailText.Page((int)value) ?? encoding; break;
                case "uc": now = now with { AfterUnicode = (int)Math.Clamp(value, 0, 16) }; break;
                case "bin": i = (int)Math.Min(file.Length, i + Math.Max(0, value)); break;
                case "u" when hasValue:
                    Mark((char)(ushort)value);
                    ignore = now.AfterUnicode;
                    break;
            }
        }
        Flush();
        return output;
    }

    static int Hex(byte c) => char.IsAsciiHexDigit((char)c) ? Convert.ToInt32(((char)c).ToString(), 16) : -1;
}
