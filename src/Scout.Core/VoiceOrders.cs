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
