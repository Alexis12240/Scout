using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Scout.Core;

namespace Scout;

/// <summary>The search inside a document: what is looked for, which match is on screen and how to reach the others.
/// It is the same piece, at the right of the tools, whatever the document is.</summary>
internal sealed class FindBar : Border
{
    /// <summary>1 for the next match, -1 for the previous one.</summary>
    internal event Action<int>? Step;
    /// <summary>Another text was written. It waits for a pause in the typing.</summary>
    internal event Action<string>? TermChanged;

    readonly TextBox term = new() { Width = 116, Padding = new Thickness(6, 0, 6, 0), VerticalContentAlignment = VerticalAlignment.Center, FontSize = 12.5, FontWeight = FontWeights.Medium, MaxLength = 200 };
    readonly TextBlock count = new() { FontSize = 12.5, MinWidth = 46, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    readonly Button previous = Arrow("ArrowUpMaterialIcon", UiStrings.PreviewPreviousMatch, "Shift+F3");
    readonly Button next = Arrow("ArrowDownMaterialIcon", UiStrings.PreviewNextMatch, "F3");
    readonly DispatcherTimer pause = new() { Interval = TimeSpan.FromMilliseconds(220) };
    bool writing;

    internal FindBar()
    {
        Height = 34;
        CornerRadius = new CornerRadius(17);
        Padding = new Thickness(10, 0, 1, 0);
        BorderThickness = new Thickness(1);
        SetResourceReference(BackgroundProperty, "ButtonFill");
        SetResourceReference(BorderBrushProperty, "ButtonLine");

        term.Template = BareText();
        term.SetResourceReference(TextBox.CaretBrushProperty, "Ink");
        Glass.ScrollEdge.SetSize(term, 0);
        UiText.Bind(term, AutomationProperties.NameProperty, UiStrings.PreviewFindInDocument);
        count.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        System.Windows.Documents.Typography.SetNumeralAlignment(count, FontNumeralAlignment.Tabular);
        AutomationProperties.SetLiveSetting(count, AutomationLiveSetting.Polite);

        var line = new Rectangle { Width = 1, Height = 18, Margin = new Thickness(9, 0, 3, 0), IsHitTestVisible = false };
        line.SetResourceReference(Shape.FillProperty, "LineBrush");
        Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { Symbol("FindInPageMaterialIcon"), term, count, line, previous, next } };

        previous.Click += (_, _) => Step?.Invoke(-1);
        next.Click += (_, _) => Step?.Invoke(1);
        pause.Tick += (_, _) => Search();
        term.TextChanged += (_, _) => { if (!writing) { pause.Stop(); pause.Start(); } };
        term.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (pause.IsEnabled) Search();
            else Step?.Invoke(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
        };
        // The line is what tells a field from a button.
        term.IsKeyboardFocusedChanged += (_, _) => SetResourceReference(BorderBrushProperty, term.IsKeyboardFocused ? "PlaceholderBrush" : "ButtonLine");
        MouseLeftButtonDown += (_, e) => { term.Focus(); e.Handled = true; };
        Unloaded += (_, _) => pause.Stop();
    }

    void Search() { pause.Stop(); TermChanged?.Invoke(term.Text.Trim()); }

    /// <summary>What was searched in Scout, written without starting another search.</summary>
    internal string Term
    {
        get => term.Text.Trim();
        set { writing = true; term.Text = value; writing = false; pause.Stop(); }
    }

    /// <param name="current">The one on screen, or -1 when the document opened somewhere else.</param>
    /// <param name="partial">There may be more in the part of the document that is not shown, or that is still being read.</param>
    /// <param name="within">How much of the document was read, when it was not all of it.</param>
    internal void Show(int current, int total, bool partial = false, string within = "")
    {
        count.Text = total == 0
            ? Term.Length == 0 ? "" : "0"
            : current < 0 ? total + (partial ? "…" : "")
            : $"{current + 1} {UiText.Get(UiStrings.PageCountOf, total)}{(partial ? "…" : "")}";
        if (within.Length > 0 && total > 0) count.Text += " " + within;
        previous.IsEnabled = next.IsEnabled = total > 0;
    }

    internal void FocusTerm() { term.Focus(); term.SelectAll(); }

    /// <summary>A filled Material icon of 20, in the ink of the glass.</summary>
    internal static FrameworkElement Symbol(string key)
    {
        var path = new Path { IsHitTestVisible = false };
        path.SetResourceReference(Path.DataProperty, key);
        path.SetResourceReference(Shape.FillProperty, "Ink");
        return new Viewbox { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center, Child = new Canvas { Width = 24, Height = 24, Children = { path } } };
    }

    static Button Arrow(string icon, UiString name, string key)
    {
        var button = new Button { Margin = new Thickness(0) };
        button.SetResourceReference(StyleProperty, "IconButton");
        button.SetResourceReference(ContentControl.ContentTemplateProperty, "MaterialSymbolIconTemplate");
        button.SetResourceReference(ContentControl.ContentProperty, icon);
        UiText.Bind(button, AutomationProperties.NameProperty, name);
        button.ToolTip = UiText.Get(name) + " (" + key + ")";
        return button;
    }

    static ControlTemplate BareText()
    {
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        return new ControlTemplate(typeof(TextBox)) { VisualTree = host };
    }
}
