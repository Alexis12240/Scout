#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Scout.Core;

namespace Scout.Setup;

internal enum SetupNoticeKind { Other, Requirement, Keyboard }

internal sealed record SetupNotice
{
    readonly Func<string, string> format;
    internal string Spanish => Text(false);
    internal string English => Text(true);
    internal bool BlocksLaunch { get; }
    /// <summary>What it is about, when the notice has a name of its own; the detail then goes below it.</summary>
    internal string? Title(bool english) => heading?.Invoke(english ? "en-US" : "es-MX").TrimEnd(' ', ':');
    internal string Detail(bool english) => (detail ?? format)(english ? "en-US" : "es-MX");
    /// <summary>Official page that solves it.</summary>
    internal string? Site { get; private init; }
    internal SetupNoticeKind Kind { get; init; }
    Func<string, string>? heading { get; init; }
    Func<string, string>? detail { get; init; }

    SetupNotice(Func<string, string> format, bool blocksLaunch = false)
    {
        this.format = format;
        BlocksLaunch = blocksLaunch;
    }

    internal SetupNotice(string spanish, string english, bool blocksLaunch = false)
        : this(lang => lang == "en-US" ? english : spanish, blocksLaunch) { }

    internal SetupNotice(UiString text, bool blocksLaunch = false, params object[] arguments)
        : this(lang => ScoutLocalization.Get(text, lang, arguments), blocksLaunch) { }

    /// <summary>A program Scout needs, by its own name and with the page to get it.</summary>
    internal static SetupNotice Missing(string name, UiString text, string site, bool blocksLaunch = false)
        => WithHeading(_ => name + ": ", lang => ScoutLocalization.Text(text, lang), blocksLaunch) with { Site = site, Kind = SetupNoticeKind.Requirement };

    static SetupNotice WithHeading(Func<string, string> heading, Func<string, string> detail, bool blocksLaunch = false)
        => new(lang => heading(lang) + detail(lang), blocksLaunch) { heading = heading, detail = detail };

    internal string Text(bool english) => format(english ? "en-US" : "es-MX");

    internal static SetupNotice Combine(IEnumerable<SetupNotice> notices)
    {
        var items = notices.ToList();
        return new(lang => string.Join("\n", items.Select(item => item.format(lang))));
    }

    internal static SetupNotice FromException(Exception error, UiString? prefix = null)
        => error is SetupIntegrationException localized
            ? (prefix is null ? localized.Notice : WithHeading(lang => ScoutLocalization.Text(prefix, lang), localized.Notice.format))
            : (prefix is null ? new(lang => error.Message) : WithHeading(lang => ScoutLocalization.Text(prefix, lang), _ => error.Message));

    internal static SetupNotice FromException(Exception error, string spanishPrefix, string englishPrefix = "")
        => error is SetupIntegrationException localized
            ? new(spanishPrefix + localized.Notice.Spanish, englishPrefix + localized.Notice.English)
            : new(spanishPrefix + error.Message, englishPrefix + error.Message);
}

internal sealed class SetupIntegrationException : IOException
{
    internal SetupNotice Notice { get; }

    internal SetupIntegrationException(string spanish, string english)
        : base(spanish)
        => Notice = new(spanish, english);

    internal SetupIntegrationException(UiString text, params object[] arguments)
        : base(ScoutLocalization.Get(text, ScoutLocalization.SystemLanguage(), arguments))
        => Notice = new(text, false, arguments);

    internal SetupIntegrationException(SetupNotice notice)
        : base(notice.Text(ScoutLocalization.SystemLanguage() == "en-US"))
        => Notice = notice;
}
