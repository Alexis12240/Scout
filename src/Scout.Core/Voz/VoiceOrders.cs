using System;
using System.Globalization;

namespace Scout.Core;

/// <summary>What Scout does with a voice order once it is understood.</summary>
public enum VoiceOutcome
{
    /// <summary>It is a search, or it was not understood well enough: the words stay in the bar with their results.</summary>
    Leave,
    /// <summary>Simple and easy to take back: it runs by itself.</summary>
    Run,
    /// <summary>It loses something or stops the computer: it is asked first, always.</summary>
    Ask,
    /// <summary>Not done by voice.</summary>
    Decline
}

/// <summary>Which voice orders run by themselves, which are asked and which are never done.</summary>
public static class VoiceOrders
{
    const int Step = 10;

    public static VoiceOutcome Outcome(VoiceIntentResult order)
    {
        // A rule recognizes the exact words. Anything else is a resemblance and has to be a close one.
        bool sure = order.Level == VoiceIntentLevel.Rule || order.Confidence >= VoiceIntentEngine.DefaultSemanticHighConfidence;
        if (!order.IsActionable || !sure || order.Action == VoiceActionKind.SearchFiles)
            return VoiceOutcome.Leave;
        if (order.Action is VoiceActionKind.DeleteFile or VoiceActionKind.SendMessage)
            return VoiceOutcome.Decline;
        if (VoiceIntentPolicy.IsDestructive(order.Action))
            return VoiceOutcome.Ask;
        if (order.RequiresConfirmation)
            return VoiceOutcome.Leave;
        return order.Action switch
        {
            // Without knowing which way, it could turn off what was asked to be on.
            VoiceActionKind.ToggleWifi or VoiceActionKind.ToggleBluetooth or VoiceActionKind.ToggleHotspot or VoiceActionKind.ToggleTheme => order.Value is null ? VoiceOutcome.Leave : VoiceOutcome.Run,
            VoiceActionKind.SetVolume or VoiceActionKind.SetBrightness => Level(order, 50) is null ? VoiceOutcome.Leave : VoiceOutcome.Run,
            VoiceActionKind.OpenApp => string.IsNullOrWhiteSpace(order.Target) ? VoiceOutcome.Leave : VoiceOutcome.Run,
            VoiceActionKind.WindowSnap => order.CommandId is null ? VoiceOutcome.Leave : VoiceOutcome.Run,
            _ => VoiceOutcome.Run
        };
    }

    /// <summary>An order left halfway, «abre…», or a reminder that still has no text or no hour, is given time to be thought; one that has both may still go on, «…y apagar la luz».</summary>
    public const int UnfinishedPause = 3500, ReminderPause = 2200;

    /// <summary>Silence that ends the dictation, in milliseconds. A search may go on after a pause to think; an order that is
    /// already whole does not need the wait.</summary>
    public const int SearchPause = 1800, OpenEndedPause = 1200, WholePause = 700;

    const int CalledPause = 1400, CalledLimit = 15000, CalledTalking = 30000, Limit = 58000, StillTalking = 2500;

    /// <summary>The silence that ends it. With «Hey Scout» nobody holds anything and the room goes on, so a search waits less;
    /// a phrase that was left halfway asks for more than a search and gets it either way.</summary>
    public static int Silence(int pause, bool called) => called && pause <= SearchPause ? Math.Min(pause, CalledPause) : pause;

    /// <summary>With a television or a song that does not play in this computer there is never silence. While something sounds
    /// and no new word is written for this long, whoever was talking has finished.</summary>
    /// <param name="sinceWords">Milliseconds since the last new word.</param>
    public static bool OutOfWords(int pause, long sinceWords) => sinceWords > pause + (pause <= WholePause ? 1300 : 2200);

    /// <summary>Sound, and nothing that could be written: nobody is talking to Scout.</summary>
    public const int NothingWritten = 10000;

    /// <summary>How long it may listen at most. With «Hey Scout» it is short because of the noise of the room, but whoever is
    /// still saying words is not cut in the middle.</summary>
    /// <param name="sinceWords">Milliseconds since the last new word.</param>
    public static int Longest(bool called, long sinceWords) => !called ? Limit : sinceWords < StillTalking ? CalledTalking : CalledLimit;

    /// <summary>How long to wait after these words. An order that could still go on, «sube el brillo… al cien» or «abre Visual Studio… Code», waits a little more.</summary>
    public static int Pause(VoiceIntentResult order, IReadOnlyList<Hit> applications)
    {
        if (order.Level != VoiceIntentLevel.Rule || Outcome(order) != VoiceOutcome.Run) return SearchPause;
        switch (order.Action)
        {
            case VoiceActionKind.SetVolume or VoiceActionKind.SetBrightness:
                // The same from any level: one was named. A single figure may be the start of a longer number.
                return Level(order, 0) is { } level && level == Level(order, 100) && level is 0 or >= 10 ? WholePause : OpenEndedPause;
            case VoiceActionKind.OpenApp:
                if (Application(order.Target, applications) is not { } app) return SearchPause;
                string said = DictationText.Letters(order.Target!);
                bool longer = applications.Any(other => DictationText.Letters(other.Title) is var name && name != said && name.StartsWith(said, StringComparison.Ordinal));
                return longer || DictationText.Letters(app.Title) != said && !DictationText.Letters(app.Title).EndsWith(said, StringComparison.Ordinal) ? OpenEndedPause : WholePause;
            case VoiceActionKind.ToggleWifi or VoiceActionKind.ToggleBluetooth or VoiceActionKind.ToggleTheme or VoiceActionKind.ToggleMute or VoiceActionKind.MediaNext or VoiceActionKind.MediaPrevious or VoiceActionKind.LockScreen:
                return WholePause;
            default:
                return OpenEndedPause;
        }
    }

    /// <summary>Whether Scout can carry out these words as they are: an order it knows by rule and, if it opens something, something that is installed.</summary>
    public static bool Understood(string text, IReadOnlyCollection<string> applications)
    {
        var order = Rules.ResolveAsync(DictationText.ForSearch(text)).GetAwaiter().GetResult(); // Rules alone: nothing to wait for.
        return Outcome(order) != VoiceOutcome.Leave
            && (order.Action != VoiceActionKind.OpenApp || applications.Any(name => DictationText.Letters(name) == DictationText.Letters(order.Target ?? "")));
    }

    static readonly VoiceIntentEngine Rules = new();

    /// <summary>The exact level that was asked for, or one step from <paramref name="now"/>.</summary>
    public static int? Level(VoiceIntentResult order, int now)
    {
        if (int.TryParse(order.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int asked))
            return asked <= 100 ? asked : null;
        // «Un veinte por ciento más»
        if (order.Value is ['+' or '-', ..] && int.TryParse(order.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int change))
            return Math.Clamp(now + change, 0, 100);
        string way = order.Value ?? order.CommandId ?? "";
        if (way.EndsWith("up", StringComparison.Ordinal)) return Math.Min(100, now + Step);
        if (way.EndsWith("down", StringComparison.Ordinal)) return Math.Max(0, now - Step);
        return int.TryParse(way.AsSpan(way.LastIndexOf('-') + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int preset) && preset <= 100 ? preset : null;
    }

    /// <summary>The application that was named, among those installed: the whole name first, then one that contains it as whole words.</summary>
    /// <param name="applications">In the order in which they are preferred.</param>
    public static Hit? Application(string? named, IReadOnlyList<Hit> applications)
    {
        string wanted = Ranking.Normalize(named ?? "").Trim();
        if (wanted.Length == 0)
            return null;
        return applications.FirstOrDefault(app => Ranking.Normalize(app.Title).Trim() == wanted)
            ?? applications.FirstOrDefault(app => $" {Ranking.Normalize(app.Title).Trim()} ".Contains($" {wanted} ", StringComparison.Ordinal))
            // Heard in two words: «anti gravity».
            ?? applications.FirstOrDefault(app => DictationText.Letters(app.Title) is { Length: > 0 } letters && letters == DictationText.Letters(wanted));
    }
}
