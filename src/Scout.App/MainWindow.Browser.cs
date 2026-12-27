using System;
using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Scout.Core;

namespace Scout;

/// <summary>The row above a page: back, reload, address and open outside.</summary>
public partial class MainWindow
{
    string pageUrl = "";

    void WatchAddress(CoreWebView2 core, WebView2 view)
    {
        // The view is created again after it has been idle; the field is always the same one.
        Address.GotKeyboardFocus -= Address_Focused; Address.GotKeyboardFocus += Address_Focused;
        Address.LostKeyboardFocus -= Address_Left; Address.LostKeyboardFocus += Address_Left;
        Address.PreviewMouseLeftButtonDown -= Address_Pressed; Address.PreviewMouseLeftButtonDown += Address_Pressed;
        core.SourceChanged += (_, _) => { if (ReferenceEquals(browser, view)) ShowPageAddress(view.Source?.ToString() ?? ""); };
    }

    void ShowPageAddress(string url)
    {
        pageUrl = url;
        AddressLock.Visibility = WebAddress.IsSecure(url) ? Visibility.Visible : Visibility.Hidden;
        // A page that moves on by itself does not erase what is being typed.
        if (!Address.IsKeyboardFocused) Address.Text = WebAddress.Domain(url);
    }

    void Address_Focused(object sender, KeyboardFocusChangedEventArgs e) { Address.Text = pageUrl; Address.SelectAll(); }

    void Address_Left(object sender, KeyboardFocusChangedEventArgs e) => Address.Text = WebAddress.Domain(pageUrl);

    void Address_Pressed(object sender, MouseButtonEventArgs e)
    {
        // The first click selects everything. Without this it would leave the caret where it fell.
        if (Address.IsKeyboardFocused) return;
        e.Handled = true; Address.Focus();
    }

    void Browser_Back(object sender, RoutedEventArgs e)
    {
        if (browser?.CanGoBack == true) browser.GoBack(); else ReturnToLauncher();
    }

    void Browser_Reload(object sender, RoutedEventArgs e) { if (browser?.CoreWebView2 is not null) browser.Reload(); }

    async void Browser_External(object sender, RoutedEventArgs e)
    {
        try { if (Queries.IsWeb(pageUrl)) { string page = pageUrl; await OffWindow.Run(() => Launcher.Open(page)); } }
        catch (Exception error) { SetWebStatus(PlainError.Text(error, UiText.Language)); }
    }

    async void Address_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        try
        {
            var text = Address.Text.Trim(); if (text.Length == 0) return;
            var url = Queries.IsWeb(text) ? text : Queries.Google(text);
            ShowPageAddress(url); browser?.Focus();
            await Navigate(url);
        }
        catch (Exception error) { FailureLog.RecordTolerated(error, "address-navigate"); }
    }
}
