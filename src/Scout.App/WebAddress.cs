using System;

namespace Scout;

/// <summary>What the address field shows of a page: its domain at rest, all of it while it is being edited.</summary>
static class WebAddress
{
    /// <summary>The real domain. Lookalike letters from other alphabets come out in their plain form.</summary>
    internal static string Domain(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var page) && page.Host.Length > 0 ? page.IdnHost : url;

    internal static bool IsSecure(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps;
}
