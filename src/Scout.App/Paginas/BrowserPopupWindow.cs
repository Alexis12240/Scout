using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Scout.Core;

namespace Scout;

/// <summary>
/// Lightweight child popup window for OAuth / 2FA / SSO flows (Google, Apple, Spotify,
/// Microsoft, WhatsApp) inside Scout's embedded WebView2 browser. Preserves window.opener,
/// shared cookies, and postMessage via CoreWebView2NewWindowRequestedEventArgs.NewWindow,
/// and closes automatically on WindowCloseRequested or Escape.
/// </summary>
internal sealed class BrowserPopupWindow : Window
{
    /// <summary>Those that are open: what one plays also stops the rest, and is stopped by it.</summary>
    internal static readonly System.Collections.Generic.List<CoreWebView2> Pages = [];
    internal static event Action<CoreWebView2>? Heard;

    readonly WebView2 webView;
    CoreWebView2? listed;
    bool closed;

    internal BrowserPopupWindow(Window? owner, string title)
    {
        Owner = owner;
        Title = string.IsNullOrWhiteSpace(title) ? "Scout · Iniciar sesión" : title;
        Width = 540;
        Height = 680;
        MinWidth = 380;
        MinHeight = 460;
        WindowStartupLocation = owner is not null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(32, 32, 34));
        ShowInTaskbar = true;

        webView = new WebView2
        {
            DefaultBackgroundColor = System.Drawing.Color.FromArgb(32, 32, 34)
        };
        Content = webView;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        };

        SourceInitialized += (_, _) => (owner as MainWindow)?.FollowPages();
        Closed += (_, _) =>
        {
            closed = true;
            if (listed is not null) Pages.Remove(listed);
            try { webView.Dispose(); } catch { }
        };
    }

    internal async void AttachNewWindow(CoreWebView2Environment environment, CoreWebView2NewWindowRequestedEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            Show();
            Activate();
            await webView.EnsureCoreWebView2Async(environment);
            if (closed || webView.CoreWebView2 is null)
            {
                args.Handled = true;
                return;
            }

            var core = webView.CoreWebView2;
            Pages.Add(listed = core);
            PageSound.Of(core).Heard += () => { if (!closed) Heard?.Invoke(core); };
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsWebMessageEnabled = false;
            PageDialogs.Watch(core, () => closed ? null : this);
            core.Settings.IsGeneralAutofillEnabled = true;
            core.Settings.IsPasswordAutosaveEnabled = true;
            core.Settings.AreDefaultContextMenusEnabled = true;

            core.DocumentTitleChanged += (_, _) =>
            {
                if (!closed && !string.IsNullOrWhiteSpace(core.DocumentTitle))
                {
                    Title = "Scout · " + core.DocumentTitle;
                }
            };
            core.NavigationStarting += (_, nav) =>
            {
                if (!IsAllowedPopupUri(nav.Uri))
                {
                    nav.Cancel = true;
                }
            };
            PagePermission.Watch(core, () => closed ? null : this);
            core.WindowCloseRequested += (_, _) =>
            {
                if (!closed)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!closed) Close();
                    }));
                }
            };

            args.NewWindow = core;
            args.Handled = true;
        }
        catch
        {
            args.Handled = true;
            if (!closed) Close();
        }
        finally
        {
            deferral.Complete();
        }
    }

    internal static bool IsAllowedPopupUri(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return false;
        return Queries.IsWeb(uri)
            || string.Equals(uri, "about:blank", StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri, "about:srcdoc", StringComparison.OrdinalIgnoreCase)
            || uri.StartsWith("blob:https://", StringComparison.OrdinalIgnoreCase);
    }
}
