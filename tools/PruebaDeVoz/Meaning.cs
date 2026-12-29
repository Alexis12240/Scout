using System;
using System.Globalization;
using System.Linq;
using Scout.Core;

namespace Scout.VoiceTrial;

/// <summary>What Scout would do with some words, in one line: two sentences with the same line end in the same action.
/// It goes in the same order as the bar does with something that was said. The applications are a fixed list, so the
/// result does not depend on what each computer has installed.</summary>
internal static class Meaning
{
    internal static readonly string[] Applications =
        ["Spotify", "WhatsApp", "Bloc de notas", "Word", "Excel", "PowerPoint", "Outlook", "Visual Studio Code", "Configuración", "Discord", "Steam", "Terminal", "Google Chrome", "Microsoft Edge", "Antigravity", "Zoom", "Calculadora"];
    static readonly Hit[] Installed = [.. Applications.Select(name => new Hit(name, name, "", "", HitKinds.App))];
    /// <summary>Always the same, so that «mañana» is the same day for all.</summary>
    static readonly DateTime Now = new(2026, 12, 29, 10, 0, 0);
    static readonly VoiceIntentEngine Rules = new();
    static readonly OrderPlan Plans = new(name => VoiceOrders.Application(name, Installed) is not null);
    internal const string Search = "buscar";

    /// <summary>As Scout leaves what it heard: the names, and what was corrected while speaking.</summary>
    internal static string Fixed(string heard) => SpokenRepair.Clean(DictationText.FixOrders(heard, Applications), Applications);

    internal static string Of(string heard)
    {
        string text = DictationText.ForSearch(Fixed(heard));
        if (text.Length == 0) return "nada";
        if (Plans.Parse(text, Now) is { } plan) return "varias:" + string.Join("+", plan.Steps.Select(One)) + "@" + plan.At?.ToString("s");
        return One(text);
    }

    static string One(string text)
    {
        if (QuickCalculator.Evaluate(text.Trim(' ', '.', '¿', '?')) is { Status: QuickCalculationStatus.Success } sum) return "cuenta:" + sum.Format(CultureInfo.InvariantCulture);
        if (TimerText.Ordered(text) is { } timer) return "temporizador:" + timer.Time;
        if (MusicOrder.Parse(text) is { } song) return "música:" + DictationText.Letters(song.Song) + "@" + song.Page?.Id;
        if (WidgetOrders.Parse(text, Now) is { Whole: true } asked)
        {
            // The page of WhatsApp or its application: it opens either way.
            if (asked.Page is { } page) return "abrir:" + DictationText.Letters(page.Id.Replace("-web", ""));
            if (asked.Order is WidgetOrder.Remind or WidgetOrder.RemindWhen && ReminderText.Parse(text, Now) is { } reminder)
                return "recordar:" + reminder.At?.ToString("s") + ":" + DictationText.Letters(reminder.What);
            return asked.Order + ":" + DictationText.Letters(asked.Value ?? "");
        }

        var order = Rules.ResolveAsync(text).GetAwaiter().GetResult(); // Rules alone: nothing to wait for.
        if (VoiceOrders.Outcome(order) != VoiceOutcome.Leave)
        {
            if (order.Action != VoiceActionKind.OpenApp) return order.Action + ":" + (VoiceOrders.Level(order, 41)?.ToString() ?? order.Value ?? order.CommandId);
            if (VoiceOrders.Application(order.Target, Installed) is { } app) return "abrir:" + DictationText.Letters(app.Title);
        }

        var query = SearchQuery.Parse(text, DateOnly.FromDateTime(Now));
        return Search + ":" + query.AskedMode + ":" + DictationText.Letters(query.Text);
    }

    /// <summary>The words can already be carried out: how the larger engine is chosen in Scout.</summary>
    internal static bool Understood(string text)
    {
        string plain = DictationText.ForSearch(text);
        return VoiceOrders.Understood(plain, Applications) || WidgetOrders.Parse(plain) is { Whole: true } || MusicOrder.Parse(plain)?.Page is not null;
    }

    /// <summary>How long a silence Scout waits after these words, as MainWindow.WaitFor does.</summary>
    internal static int Pause(string heard)
    {
        string text = DictationText.ForSearch(heard);
        if (Plans.Parse(text, Now) is not null) return VoiceOrders.OpenEndedPause;
        if (MusicOrder.Parse(text) is { Page: not null }) return VoiceOrders.WholePause;
        if (WidgetOrders.Parse(text, Now) is { } usual && WidgetOrders.IsCommand(usual.Order))
        {
            if (usual.Order is WidgetOrder.Close or WidgetOrder.Switch or WidgetOrder.Arrange) return VoiceOrders.SearchPause;
            if (usual.Order is WidgetOrder.Remind or WidgetOrder.RemindWhen && ReminderText.Unfinished(text, Now)) return VoiceOrders.UnfinishedPause;
            if (usual.Order is WidgetOrder.Note or WidgetOrder.Remind or WidgetOrder.RemindWhen) return VoiceOrders.ReminderPause;
            return WidgetOrders.Delicate(usual) || usual.Order is WidgetOrder.Folder or WidgetOrder.TurnOffLater or WidgetOrder.Answer ? VoiceOrders.OpenEndedPause : VoiceOrders.WholePause;
        }

        return VoiceOrders.Pause(Rules.ResolveAsync(text).GetAwaiter().GetResult(), Installed);
    }
}
