using System.Text;

namespace Scout.Core;

/// <summary>Text that stops growing at a limit, and remembers that it was cut.</summary>
internal sealed class BoundedText(int maxChars)
{
    readonly StringBuilder text = new();
    internal bool Full { get; private set; }
    internal int Length => text.Length;

    internal void Append(char c)
    {
        if (text.Length >= maxChars) Full = true;
        else text.Append(c);
    }

    internal void Append(ReadOnlySpan<char> span)
    {
        int room = maxChars - text.Length;
        if (span.Length <= room) { text.Append(span); return; }
        Full = true;
        text.Append(span[..room]);
        if (text.Length > 0 && char.IsHighSurrogate(text[^1])) text.Length--;
    }

    /// <summary>Starts a new line, unless it is already at the start of one.</summary>
    internal void Line()
    {
        if (text.Length > 0 && text[^1] != '\n') Append('\n');
    }

    internal void Cut() => Full = true;
    public override string ToString() => text.ToString();
}
