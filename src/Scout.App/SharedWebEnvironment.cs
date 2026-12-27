using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Scout.Core;

namespace Scout;

/// <summary>Shares initialized WebView2 environments per normalized profile directory
/// across the built-in browser and local HTML previews, recovering cleanly on failure.</summary>
internal static class SharedWebEnvironment
{
    /// <summary>The one of Scout, not the one of Windows, for the pages and for what the browser itself says. It is the same until
    /// Scout closes: two browsers with a different one cannot share a session.</summary>
    static readonly Lazy<string> Language = new(() => ScoutLocalization.CurrentLanguage);

    static readonly object Gate = new();
    static readonly Dictionary<string, Task<CoreWebView2Environment>> Cache = new(StringComparer.OrdinalIgnoreCase);

    // Called by App, not on module load: naming HtmlPreview brings in all of WPF, which helper processes never use.
    internal static void RegisterHtmlPreviewProvider()
    {
        HtmlPreview.EnvironmentProvider = GetAsync;
    }

    internal static Task<CoreWebView2Environment> GetAsync(string profileDirectory)
    {
        var normalized = Path.GetFullPath(profileDirectory);
        lock (Gate)
        {
            if (Cache.TryGetValue(normalized, out var existing) && !existing.IsFaulted && !existing.IsCanceled)
                return existing;

            Task<CoreWebView2Environment> created = null!;
            created = CreateCoreAsync(normalized, () => created);
            Cache[normalized] = created;
            return created;
        }
    }

    static async Task<CoreWebView2Environment> CreateCoreAsync(string normalizedProfileDirectory, Func<Task<CoreWebView2Environment>> self)
    {
        try
        {
            Directory.CreateDirectory(normalizedProfileDirectory);
            // Cap Chromium renderer processes to keep RAM bounded while enabling
            // smooth HTML5/YouTube/music widget playback inside the embedded browser.
            var options = new CoreWebView2EnvironmentOptions(
                additionalBrowserArguments: "--renderer-process-limit=2 --autoplay-policy=no-user-gesture-required")
            {
                // A thin line over the page only while it moves, like the lists of Scout. It is the browser's own; the page is not touched.
                ScrollBarStyle=CoreWebView2ScrollbarStyle.FluentOverlay,
                Language=Language.Value
            };
            return await CoreWebView2Environment.CreateAsync(null, normalizedProfileDirectory, options).ConfigureAwait(false);
        }
        catch
        {
            lock (Gate)
            {
                if (Cache.TryGetValue(normalizedProfileDirectory, out var current) && ReferenceEquals(current, self()))
                    Cache.Remove(normalizedProfileDirectory);
            }
            throw;
        }
    }

    /// <summary>Drops a cached environment reference after idle WebView2 teardown so no stale
    /// environment task outlives the disposed browser profile.</summary>
    internal static void Release(string profileDirectory)
    {
        var normalized = Path.GetFullPath(profileDirectory);
        lock (Gate)
        {
            Cache.Remove(normalized);
        }
    }
}
