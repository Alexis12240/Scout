using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Scout.Core;

namespace Scout;

// A saved page: as it is seen, or its code.
public partial class PreviewView
{
    Hit? htmlHit;
    string htmlQuery = "";
    HtmlMatches htmlMatches = HtmlMatches.None;
    string? htmlTyped;
    bool htmlCode, htmlOpened, htmlStay, htmlChanging;

    async Task LoadHtml(Hit hit, string query)
    {
        var page = html = new HtmlPreview();
        htmlHit = hit;
        htmlQuery = query;
        htmlMatches = HtmlMatches.None;
        htmlCode = htmlOpened = htmlStay = false;
        page.CloseRequested += () => CloseRequested?.Invoke();
        page.HistoryChanged += ShowHtmlTools;
        page.PageShown += HtmlPageShown;
        page.PageKeyDown += (sender, e) => { Find_Key(sender, e); Back_Key(sender, e); if (!e.Handled && e.Key != Key.Escape) PageKeyDown?.Invoke(sender, e); };
        HtmlHost.Children.Add(page);
        ShowSurface(PreviewSurface.Html);
        ShowHtmlTools();
        OpenFind(query, FindInPage);
        _ = ShowFileSize(hit.Path);
        await page.LoadAsync(hit.Path);
        if (suspended) page.Pause();
    }

    /// <summary>Takes the page away while something of Scout is drawn over it, and brings it back.</summary>
    internal void CoverPage(bool covered)
    {
        inside?.CoverPage(covered);
        if (covered) html?.Pause();
        else if (!suspended) html?.Resume();
    }

    /// <summary>A key pressed inside the page that the preview does not use: the page is a window of its own.</summary>
    internal event KeyEventHandler? PageKeyDown;

    void HtmlPageShown()
    {
        ShowHtmlTools();
        // The first page opens at its first match. After a link, the page stays where the link goes.
        htmlStay = htmlOpened;
        if (!htmlCode) SearchDocument(find.Term);
    }

    void ShowHtmlTools()
    {
        if (html is null) return;
        ShowPart(htmlPart, UiStrings.Document, UiStrings.PillReasonCode, htmlCode);
        htmlPart.IsEnabled = html.SourcePath is not null;
        HtmlBackButton.IsEnabled = html.CanGoBack;
        HtmlForwardButton.IsEnabled = html.CanGoForward;
        // Back and forward only mean something once a link was followed.
        HtmlBackButton.Visibility = HtmlForwardButton.Visibility = !htmlCode && (html.CanGoBack || html.CanGoForward) ? Visibility.Visible : Visibility.Collapsed;
        HtmlReloadButton.Visibility = htmlCode ? Visibility.Collapsed : Visibility.Visible;
    }

    async Task FindInPage(string? typed, CancellationToken token)
    {
        if (html is not { } page || htmlHit is not { } hit) return;
        bool go = !htmlStay;
        var found = await page.FindAsync(typed is null ? DocumentTerms(hit, htmlQuery, _ => true) : typed.Length > 0 ? [typed] : [], go);
        if (typed is null && found.Total == 0 && !token.IsCancellationRequested && DocumentTerms(hit, htmlQuery, _ => false) is { Count: > 0 } excerpt)
            found = await page.FindAsync(excerpt, go);
        // The first of the words may be in the menu of the page: where the result says is better.
        if (typed is null && go && !token.IsCancellationRequested && !string.IsNullOrWhiteSpace(hit.Preview))
        {
            string text = await page.TextAsync();
            var place = await Task.Run(() =>
            {
                var lines = text.Split('\n');
                if (PassageLocator.Find(lines, hit.Preview, htmlQuery, token) is not { } passage) return ((int, int, int)?)null;
                int LineStart(int line) { int at = 0; for (int i = 0; i < line; i++) at += lines[i].Length + 1; return at; }
                return (LineStart(passage.Piece) + passage.Start, LineStart(passage.First), LineStart(passage.Last) + lines[passage.Last].Length);
            }, token);
            if (token.IsCancellationRequested) return;
            if (place is var (at, from, to)) found = await page.GoAsync(at, from, to);
        }
        if (token.IsCancellationRequested) return;
        htmlOpened = true;
        htmlStay = false;
        htmlTyped = typed;
        htmlMatches = found;
        ShowCount();
    }

    async void StepInPage(int by)
    {
        if (html is not { } page) return;
        var found = await page.StepAsync(by);
        if (cancellation.IsCancellationRequested || currentSurface != PreviewSurface.Html) return;
        htmlMatches = found;
        ShowCount();
    }

    async void ChooseHtmlPart(bool code)
    {
        if (html is null) return;
        await ShowHtmlCode(code);
        ShowHtmlTools();
    }

    void HtmlBack_Click(object sender, RoutedEventArgs e) => html?.GoBack();
    void HtmlForward_Click(object sender, RoutedEventArgs e) => html?.GoForward();
    void HtmlReload_Click(object sender, RoutedEventArgs e) => html?.Reload();

    /// <summary>What was being looked for goes along from the page to its code and back.</summary>
    async Task ShowHtmlCode(bool code)
    {
        if (htmlChanging || code == htmlCode || html is not { } page || htmlHit is not { } hit) return;
        var token = cancellation.Token;
        htmlChanging = true;
        try
        {
            string term = find.Term;
            string? typed = term == searchedInScout ? null : term;
            if (code)
            {
                if (page.SourcePath is not { } path) return;
                string content = await Task.Run(() => ReadBoundedTextFallback(path, token), token);
                CloseFind();
                await searchDone;
                if (token.IsCancellationRequested) return;
                htmlCode = true;
                page.ShowPage(false);
                ShowSurface(PreviewSurface.Text);
                var file = hit with { Path = path };
                await RenderRichTextDocumentAsync(content, file, htmlQuery, typed, token);
                if (token.IsCancellationRequested) return;
                OpenFind(htmlQuery, (written, run) => RenderRichTextDocumentAsync(content, file, htmlQuery, written, run));
                find.Term = term;
                ShowCount();
            }
            else
            {
                CloseFind();
                await searchDone;
                if (token.IsCancellationRequested) return;
                htmlCode = false;
                Note.Text = "";
                ShowSurface(PreviewSurface.Html);
                page.ShowPage(true);
                OpenFind(htmlQuery, FindInPage);
                find.Term = term;
                // The page kept its place and its marks.
                if (typed == htmlTyped) ShowCount();
                else SearchDocument(term);
                _ = ShowFileSize(hit.Path);
            }
            ShowHtmlTools();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (token.IsCancellationRequested) return;
            Note.Text = PlainError.Text(error, UiText.Language);
        }
        finally { htmlChanging = false; }
    }
}
