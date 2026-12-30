using System.Text;
using System.Text.RegularExpressions;

namespace Scout.Core;

/// <summary>The readable part of a saved message (.eml) or page (.mht): who, about what, the text and the names of the attachments.</summary>
internal static partial class MailText
{
    const int MaxDepth = 16, MaxParts = 1000;
    static readonly string[] Shown = ["subject", "from", "to", "cc", "date"];

    [GeneratedRegex(@"=\?([^?\s]+)\?([bBqQ])\?([^?]*)\?=(?:\s+(?==\?))?", RegexOptions.CultureInvariant)]
    private static partial Regex EncodedWord();

    internal static BoundedText Extract(byte[] file, int maxChars, CancellationToken token)
    {
        var output = new BoundedText(maxChars);
        int parts = 0;
        // One character for each byte, so that every part can be read later with its own alphabet.
        Part(Encoding.Latin1.GetString(file), 0);
        return output;

        void Part(string text, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth > MaxDepth || ++parts > MaxParts || output.Full) return;
            var (headers, body) = Split(text);
            if (depth == 0)
            {
                if (headers.Count == 0) throw new InvalidDataException("Correo inválido.");
                foreach (string name in Shown)
                    if (headers.TryGetValue(name, out string? value)) { output.Append(Words(value)); output.Line(); }
            }
            string type = headers.GetValueOrDefault("content-type", "text/plain");
            string kind = type.Split(';')[0].Trim().ToLowerInvariant();
            string disposition = headers.GetValueOrDefault("content-disposition", "");
            string attached = Parameter(disposition, "filename") ?? Parameter(type, "name") ?? "";
            if (kind.StartsWith("multipart/", StringComparison.Ordinal))
            {
                if (Parameter(type, "boundary") is not { Length: > 0 } boundary) return;
                var pieces = Pieces(body, boundary);
                if (kind == "multipart/alternative")
                {
                    // The same text said several ways: once is enough, and the plain one reads better.
                    string? best = pieces.FirstOrDefault(piece => Kind(piece) is "text/plain") ?? pieces.LastOrDefault();
                    if (best is not null) Part(best, depth + 1);
                    return;
                }
                foreach (string piece in pieces) Part(piece, depth + 1);
                return;
            }
            if (kind == "message/rfc822") { output.Line(); Part(body, 0 == depth ? 1 : depth + 1); return; }
            if (disposition.TrimStart().StartsWith("attachment", StringComparison.OrdinalIgnoreCase) || kind is not ("text/plain" or "text/html"))
            {
                if (attached.Length > 0 && disposition.TrimStart().StartsWith("attachment", StringComparison.OrdinalIgnoreCase)) { output.Line(); output.Append(Words(attached)); output.Line(); }
                return;
            }
            string said = Decode(Raw(body, headers.GetValueOrDefault("content-transfer-encoding", "")), Parameter(type, "charset"));
            output.Line();
            output.Append(kind == "text/html" ? HtmlTextExtractor.Extract(said, maxChars, token).Text : said.Replace("\r\n", "\n").TrimEnd());
            output.Line();
        }
    }

    static string Kind(string piece) => Split(piece).Headers.GetValueOrDefault("content-type", "text/plain").Split(';')[0].Trim().ToLowerInvariant();

    static (Dictionary<string, string> Headers, string Body) Split(string text)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? last = null;
        int at = 0;
        while (at < text.Length)
        {
            int end = text.IndexOf('\n', at);
            if (end < 0) end = text.Length;
            string line = text[at..end].TrimEnd('\r');
            int next = Math.Min(end + 1, text.Length);
            if (line.Length == 0) return (headers, text[next..]);
            if (line[0] is ' ' or '\t') { if (last is not null) headers[last] += " " + line.Trim(); }
            else if (line.IndexOf(':') is > 0 and var colon && !line.AsSpan(0, colon).Contains(' '))
            {
                last = line[..colon];
                headers[last] = line[(colon + 1)..].Trim();
            }
            else if (!line.StartsWith("From ", StringComparison.Ordinal)) return (headers, text[at..]);
            at = next;
        }
        return (headers, "");
    }

    static List<string> Pieces(string body, string boundary)
    {
        var pieces = new List<string>();
        string mark = "--" + boundary;
        int start = -1;
        for (int at = body.StartsWith(mark, StringComparison.Ordinal) ? 0 : Next(0); at >= 0 && pieces.Count < MaxParts; at = Next(at + mark.Length))
        {
            if (start >= 0) pieces.Add(body[start..at]);
            int after = at + mark.Length;
            if (string.CompareOrdinal(body, after, "--", 0, 2) == 0) return pieces;
            int line = body.IndexOf('\n', after);
            if (line < 0) return pieces;
            start = line + 1;
        }
        // A message cut short has no closing mark.
        if (start >= 0 && start < body.Length) pieces.Add(body[start..]);
        return pieces;

        int Next(int from) => from < body.Length && body.IndexOf("\n" + mark, from, StringComparison.Ordinal) is >= 0 and var found ? found + 1 : -1;
    }

    static string? Parameter(string header, string name)
    {
        foreach (Match found in ParameterRegex().Matches(header))
            if (found.Groups[1].Value.Equals(name, StringComparison.OrdinalIgnoreCase))
                return found.Groups[2].Success ? found.Groups[2].Value : found.Groups[3].Value;
        foreach (Match found in ParameterRegex().Matches(header))
            if (found.Groups[1].Value.Equals(name + "*", StringComparison.OrdinalIgnoreCase))
            {
                string value = found.Groups[2].Success ? found.Groups[2].Value : found.Groups[3].Value;
                int quote = value.LastIndexOf('\'');
                return Uri.UnescapeDataString(value[(quote + 1)..]);
            }
        return null;
    }

    [GeneratedRegex(@";\s*([\w\-*]+)\s*=\s*(?:""([^""]*)""|([^;\s]+))", RegexOptions.CultureInvariant)]
    private static partial Regex ParameterRegex();

    static string Words(string value)
    {
        // Without marks, the header may simply be written in UTF-8.
        if (!value.Contains("=?", StringComparison.Ordinal)) return Decode(Encoding.Latin1.GetBytes(value), null);
        return EncodedWord().Replace(value, word =>
        {
            string text = word.Groups[3].Value;
            byte[] raw = word.Groups[2].Value is "b" or "B" ? Base64(text) : Quoted(text.Replace('_', ' '));
            return Decode(raw, word.Groups[1].Value);
        });
    }

    static byte[] Raw(string body, string how) => how.Trim().ToLowerInvariant() switch
    {
        "base64" => Base64(body),
        "quoted-printable" => Quoted(body),
        _ => Encoding.Latin1.GetBytes(body)
    };

    static byte[] Base64(string text)
    {
        var clean = new StringBuilder(text.Length);
        foreach (char c in text) if (char.IsAsciiLetterOrDigit(c) || c is '+' or '/') clean.Append(c);
        clean.Length -= clean.Length % 4 == 1 ? 1 : 0;
        while (clean.Length % 4 != 0) clean.Append('=');
        return Convert.FromBase64String(clean.ToString());
    }

    static byte[] Quoted(string text)
    {
        var output = new List<byte>(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '=') { output.Add((byte)text[i]); continue; }
            if (i + 2 < text.Length + 0 && char.IsAsciiHexDigit(text[i + 1]) && char.IsAsciiHexDigit(text[i + 2]))
            {
                output.Add(Convert.ToByte(text.Substring(i + 1, 2), 16));
                i += 2;
            }
            // The line goes on in the next one.
            else if (i + 1 < text.Length && text[i + 1] == '\n') i++;
            else if (i + 2 < text.Length && text[i + 1] == '\r' && text[i + 2] == '\n') i += 2;
            else output.Add((byte)'=');
        }
        return [.. output];
    }

    internal static Encoding? Named(string? name)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try { return string.IsNullOrWhiteSpace(name) ? null : Encoding.GetEncoding(name.Trim()); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException) { return null; }
    }

    internal static Encoding? Page(int number)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try { return number > 0 ? Encoding.GetEncoding(number) : null; }
        catch (Exception error) when (error is ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>With the alphabet it says; without one, UTF-8 when it is, and the one of Western Windows otherwise.</summary>
    internal static string Decode(byte[] raw, string? charset)
    {
        if (Named(charset) is { } known) return known.GetString(raw);
        try { return new UTF8Encoding(false, true).GetString(raw); }
        catch (DecoderFallbackException) { return Named("windows-1252")!.GetString(raw); }
    }
}
