using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Scout.Core;

namespace Scout;

/// <summary>Shares initialized WebView2 environments per normalized profile directory
/// across the built-in browser and local HTML previews, recovering cleanly on failure.</summary>
internal static class SharedWebEnvironment
{
    static readonly object Gate = new();
    static readonly Dictionary<string, Task<CoreWebView2Environment>> Cache = new(StringComparer.OrdinalIgnoreCase);

    [ModuleInitializer]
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
            return await CoreWebView2Environment.CreateAsync(null, normalizedProfileDirectory).ConfigureAwait(false);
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

    /// <summary>Starts warming a WebView2 environment in the background without blocking startup or throwing.</summary>
    internal static void Prewarm(string? profileDirectory = null)
    {
        try
        {
            string target = profileDirectory ?? Path.Combine(ScoutSettings.DataDirectory, "WebProfile");
            _ = GetAsync(target).ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        }
        catch (Exception)
        {
            // Prewarm is best-effort; explicit navigation/preview reports real environment errors.
        }
    }
}
