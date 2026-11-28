#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Scout.Core;

namespace Scout.Setup;

internal sealed record SetupNotice
{
    readonly Func<string, string> format;
    internal string Spanish => Text(false);
    internal string English => Text(true);
    internal bool BlocksLaunch { get; }

    SetupNotice(Func<string, string> format, bool blocksLaunch = false)
    {
        this.format = format;
        BlocksLaunch = blocksLaunch;
    }

    internal SetupNotice(string spanish, string english, bool blocksLaunch = false)
        : this(lang => lang == "en-US" ? english : spanish, blocksLaunch) { }

    internal SetupNotice(UiString text, bool blocksLaunch = false, params object[] arguments)
        : this(lang => ScoutLocalization.Get(text, lang, arguments), blocksLaunch) { }

    internal string Text(bool english) => format(english ? "en-US" : "es-MX");

    internal static SetupNotice Combine(IEnumerable<SetupNotice> notices)
    {
        var items = notices.ToList();
        return new(lang => string.Join("\n", items.Select(item => item.format(lang))));
    }

    internal static SetupNotice FromException(Exception error, UiString? prefix = null)
        => error is SetupIntegrationException localized
            ? (prefix is null ? localized.Notice : new(lang => ScoutLocalization.Text(prefix, lang) + localized.Notice.format(lang)))
            : (prefix is null ? new(lang => error.Message) : new(lang => ScoutLocalization.Text(prefix, lang) + error.Message));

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
