namespace Scout.Core;

/// <summary>Actions the launcher offers for one selected result.</summary>
public enum ResultAction
{
    Open, Preview, Reveal, OpenWith, RunAsAdmin, SearchInside, OpenTerminal, OpenInBrowser,
    CopyPath, CopyFile, CopyName, CopyLink,
    Information, Properties, IndexState,
    Pin, RemoveFavorite, HideSuggestion
}

/// <param name="Gesture">Keyboard gesture in <c>Ctrl+Shift+C</c> form. Only gestures with a
/// modifier run directly from the launcher; <c>Enter</c> is shown, not intercepted.</param>
public sealed record ResultActionEntry(ResultAction Action, UiString Group, string Gesture = "");

/// <summary>What the selected result is, as far as choosing its actions needs to know.</summary>
public sealed record ResultActionSubject(string Kind, bool Favorite = false, bool Frequent = false, bool CanElevate = false);

/// <summary>
/// Orders a result's actions the way launchers present them: the Enter action first,
/// then what is done with the result, then copying, details and personalization. Global Scout actions are not part of a result's plan.
/// </summary>
public static class ResultActionPlan
{
    public const string RevealGesture = "Ctrl+Enter", ElevateGesture = "Ctrl+Shift+Enter",
        CopyGesture = "Ctrl+Shift+C", InformationGesture = "Ctrl+I", PreviewGesture = "Ctrl+Space";

    public static IReadOnlyList<ResultActionEntry> For(ResultActionSubject subject)
    {
        var plan = new List<ResultActionEntry>();
        void Add(ResultAction action, UiString group, string gesture = "") => plan.Add(new(action, group, gesture));
        var result = UiStrings.MenuResult; var copy = UiStrings.MenuCopy; var details = UiStrings.MenuDetails;
        Add(ResultAction.Open, result, "Enter");
        switch (subject.Kind)
        {
            case HitKinds.File:
                Add(ResultAction.Preview, result, PreviewGesture);
                Add(ResultAction.Reveal, result, RevealGesture);
                Add(ResultAction.OpenWith, result);
                Add(ResultAction.OpenTerminal, result);
                Add(ResultAction.CopyPath, copy, CopyGesture);
                Add(ResultAction.CopyFile, copy);
                Add(ResultAction.CopyName, copy);
                Add(ResultAction.Information, details, InformationGesture);
                Add(ResultAction.Properties, details);
                Add(ResultAction.IndexState, details);
                break;
            case HitKinds.Folder:
                Add(ResultAction.Preview, result, PreviewGesture);
                Add(ResultAction.Reveal, result, RevealGesture);
                Add(ResultAction.SearchInside, result);
                Add(ResultAction.OpenTerminal, result);
                Add(ResultAction.CopyPath, copy, CopyGesture);
                Add(ResultAction.CopyName, copy);
                Add(ResultAction.Information, details, InformationGesture);
                Add(ResultAction.Properties, details);
                break;
            case HitKinds.App:
                if (subject.CanElevate) Add(ResultAction.RunAsAdmin, result, ElevateGesture);
                Add(ResultAction.Preview, result, PreviewGesture);
                Add(ResultAction.Reveal, result, RevealGesture);
                Add(ResultAction.CopyPath, copy, CopyGesture);
                Add(ResultAction.Information, details, InformationGesture);
                break;
            case HitKinds.Web:
                Add(ResultAction.OpenInBrowser, result);
                Add(ResultAction.CopyLink, copy, CopyGesture);
                break;
        }
        var personalize = UiStrings.MenuPersonalize;
        Add(ResultAction.Pin, personalize);
        if (subject.Favorite) Add(ResultAction.RemoveFavorite, personalize);
        if (subject.Frequent) Add(ResultAction.HideSuggestion, personalize);
        return plan;
    }
}

/// <summary>Short location shown under a result's name in its action panel.</summary>
public static class ResultLocation
{
    /// <summary>The folder a file, folder or app lives in, keeping the drive and the last
    /// <paramref name="tail"/> folders (<c>C:\…\Libros\Robótica</c>). A web result shows its host.</summary>
    public static string Short(string kind, string path, int tail = 2)
    {
        if (kind == HitKinds.Web)
            return Uri.TryCreate(path, UriKind.Absolute, out var uri) ? uri.Host : "";
        if (kind is not (HitKinds.File or HitKinds.Folder or HitKinds.App) || !Path.IsPathFullyQualified(path))
            return "";
        var folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
        if (string.IsNullOrEmpty(folder)) return "";
        var root = Path.GetPathRoot(folder) ?? "";
        var parts = folder[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= tail) return folder;
        return root + "…" + Path.DirectorySeparatorChar + string.Join(Path.DirectorySeparatorChar, parts[^tail..]);
    }
}
