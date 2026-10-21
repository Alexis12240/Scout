using System.Net;
using System.Text;

namespace Scout.Core;

/// <summary>
/// Bounded, passive HTML text channel. This tokenizer has no browser, script engine,
/// URI resolution or network API. It does not claim browser layout or CSS visibility.
/// </summary>
internal static class HtmlTextExtractor
{
    static readonly HashSet<string> Blocks = new(StringComparer.OrdinalIgnoreCase)
    { "address", "article", "aside", "blockquote", "br", "caption", "dd", "div", "dl", "dt", "fieldset", "figcaption", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "li", "main", "nav", "ol", "p", "pre", "section", "table", "tbody", "td", "th", "thead", "tr", "ul" };

    public static (string Text, bool Truncated) Extract(string html, int limit, CancellationToken token)
    {
        var output = new StringBuilder(Math.Min(html.Length, limit));
        bool space = false, line = false, truncated = false;
        void Boundary(bool block) { if (output.Length > 0) { space = true; line |= block; } }
        void Append(ReadOnlySpan<char> source)
        {
            // Decode only text nodes, after tokenization: &lt;script&gt; is text.
            var decoded = WebUtility.HtmlDecode(source.ToString());
            foreach (char value in decoded)
            {
                if (char.IsWhiteSpace(value)) { Boundary(false); continue; }
                if (space && output.Length < limit) output.Append(line ? '\n' : ' ');
                space = line = false;
                if (output.Length >= limit) { truncated = true; break; }
                output.Append(value);
            }
        }
        int i = 0;
        while (i < html.Length && !truncated)
        {
            token.ThrowIfCancellationRequested();
            if (html[i] != '<')
            {
                int end = html.IndexOf('<', i); if (end < 0) end = html.Length;
                Append(html.AsSpan(i, end - i)); i = end; continue;
            }
            if (html.AsSpan(i).StartsWith("<!--", StringComparison.Ordinal))
            {
                int end = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = end < 0 ? html.Length : end + 3; continue;
            }
            int start = i + 1; bool closing = start < html.Length && html[start] == '/';
            if (closing) start++;
            int nameEnd = start;
            while (nameEnd < html.Length && char.IsAsciiLetterOrDigit(html[nameEnd])) nameEnd++;
            if (nameEnd == start)
            {
                // Declarations are inert; a literal less-than sign remains text.
                if (start < html.Length && html[start] is '!' or '?')
                { int end = TagEnd(html, nameEnd); i = end < 0 ? html.Length : end + 1; }
                else { Append(html.AsSpan(i, 1)); i++; }
                continue;
            }
            string name = html[start..nameEnd];
            int tagEnd = TagEnd(html, nameEnd);
            if (tagEnd < 0) break; // Do not expose a malformed attribute tail as visible text.
            i = tagEnd + 1;
            if (!closing && (name.Equals("script", StringComparison.OrdinalIgnoreCase) || name.Equals("style", StringComparison.OrdinalIgnoreCase)))
            {
                // HTML raw text: '<' inside JS/CSS is not markup. Require an end-tag
                // delimiter so </scripture> cannot accidentally reveal script text.
                i = SkipRaw(html, i, name); continue;
            }
            if (!closing && name.Equals("template", StringComparison.OrdinalIgnoreCase))
            { i = SkipTemplate(html, i, token); continue; }
            if (Blocks.Contains(name)) Boundary(true);
        }
        token.ThrowIfCancellationRequested();
        // Avoid producing an isolated high surrogate at a character budget boundary.
        if (truncated && output.Length > 0 && char.IsHighSurrogate(output[^1])) output.Length--;
        return (output.ToString().Trim(), truncated);
    }

    static int TagEnd(string html, int start)
    {
        char quote = '\0';
        for (int i = start; i < html.Length; i++)
        {
            char value = html[i];
            if (quote != '\0') { if (value == quote) quote = '\0'; }
            else if (value is '\'' or '"') quote = value;
            else if (value == '>') return i;
        }
        return -1;
    }
    static int SkipRaw(string html, int start, string name)
    {
        string close = "</" + name;
        while (start < html.Length)
        {
            int end = html.IndexOf(close, start, StringComparison.OrdinalIgnoreCase);
            if (end < 0) return html.Length;
            int after = end + close.Length;
            if (after == html.Length || char.IsWhiteSpace(html[after]) || html[after] is '>' or '/')
            { int tagEnd = TagEnd(html, after); return tagEnd < 0 ? html.Length : tagEnd + 1; }
            start = after;
        }
        return html.Length;
    }
    static int SkipTemplate(string html, int start, CancellationToken token)
    {
        int depth = 1;
        while (start < html.Length)
        {
            token.ThrowIfCancellationRequested();
            int tag = html.IndexOf('<', start); if (tag < 0) break;
            if (html.AsSpan(tag).StartsWith("<!--", StringComparison.Ordinal))
            { int commentEnd = html.IndexOf("-->", tag + 4, StringComparison.Ordinal); start = commentEnd < 0 ? html.Length : commentEnd + 3; continue; }
            int nameStart = tag + 1; bool closing = nameStart < html.Length && html[nameStart] == '/';
            if (closing) nameStart++;
            int nameEnd = nameStart;
            while (nameEnd < html.Length && char.IsAsciiLetterOrDigit(html[nameEnd])) nameEnd++;
            int end = TagEnd(html, nameEnd); if (end < 0) break;
            string name = html[nameStart..nameEnd]; start = end + 1;
            if (name.Equals("template", StringComparison.OrdinalIgnoreCase))
            { depth += closing ? -1 : 1; if (depth == 0) return start; }
            else if (!closing && (name.Equals("script", StringComparison.OrdinalIgnoreCase) || name.Equals("style", StringComparison.OrdinalIgnoreCase))) start = SkipRaw(html, start, name);
        }
        return html.Length;
    }
}
