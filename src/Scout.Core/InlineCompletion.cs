using System.Globalization;

namespace Scout.Core;

/// <summary>The rest of the word being typed, to show in gray right after the caret.
/// Only what continues the text exactly as it was written: initials and typing errors already find their result in the list.</summary>
public static class InlineCompletion
{
    /// <summary>One letter continues in too many ways to be of help.</summary>
    public const int FewestLetters = 2;

    /// <param name="used">Applications the user opens, most used first. One of them wins over a shorter name never opened.</param>
    public static string Rest(string typed, IEnumerable<string> used, IEnumerable<string> applications, IEnumerable<string> commands, IEnumerable<string> documents)
    {
        if (typed.Length < FewestLetters || char.IsWhiteSpace(typed[0]))
            return "";
        return Continue(typed, PrefixAutocomplete.Suggest(typed, applications: used)) is { Length: > 0 } usual
            ? usual
            : Continue(typed, PrefixAutocomplete.Suggest(typed, applications: applications, commands: commands, documentNames: documents));
    }

    static string Continue(string typed, IReadOnlyList<PrefixCompletion> found)
    {
        foreach (var one in found)
        {
            string name = one.DisplayText;
            if (name.Length > typed.Length
                && string.Compare(name[..typed.Length], typed, CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) == 0)
                return name[typed.Length..];
        }
        return "";
    }
}
