using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Core;

namespace Scout.VoiceTrial;

/// <summary>One thing at a time in the same window: the models, each phrase and the result.</summary>
internal sealed class TrialWindow : Window
{
    static readonly Brush Ink = Frozen(0xF2, 0xF2, 0xF4), Quiet = Frozen(0xA8, 0xA8, 0xB0), Accent = Frozen(0x2F, 0x6F, 0xE0), Plain = Frozen(0x2A, 0x2A, 0x2E), Track = Frozen(0x33, 0x33, 0x38);
    static SolidColorBrush Frozen(byte r, byte g, byte b) { var brush = new SolidColorBrush(Color.FromRgb(r, g, b)); brush.Freeze(); return brush; }
    const double LowestLevel = .004; // Under it, the microphone was off or too far.

    readonly ModelStore store;
    readonly Recordings recordings;
    readonly AudioCaptureService microphone = new() { Untreated = true };
    readonly CancellationTokenSource closing = new();
    readonly List<(int At, float Level)> levels = [];
    readonly Stopwatch clock = new();
    readonly StackPanel body = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 780 };
    Action? space;
    Border? meter;
    bool recording, busy;
    int at;
    string? told;

    internal TrialWindow(ModelStore store, Recordings recordings)
    {
        (this.store, this.recordings) = (store, recordings);
        Title = "Prueba de voz de Scout";
        (Width, Height, MinWidth, MinHeight) = (940, 660, 720, 520);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new("Segoe UI Variable Display, Segoe UI");
        Foreground = Ink;
        Background = new LinearGradientBrush(Color.FromRgb(10, 10, 12), Color.FromRgb(24, 24, 28), 90);
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new Border { Padding = new(40, 32, 40, 32), Child = body } };
        microphone.AudioLevelChanged += Hear;
        microphone.DeviceInterrupted += _ => Dispatcher.BeginInvoke(() => { if (recording) { recording = false; Ask("El micrófono se desconectó. Conéctalo y repite la frase."); } });
        // The space bar does what the main button says, wherever the focus is.
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Space && !e.IsRepeat && space is { } act) { e.Handled = true; act(); } };
        Closed += (_, _) => { closing.Cancel(); microphone.Dispose(); };
        Models();
    }

    internal static string ScoutModels => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scout", "models");
    static CatalogModel[] Needed => [ModelCatalog.SpanishDictation, ModelCatalog.CarefulHearing];

    void Models()
    {
        var missing = Needed.Where(one => !store.Installed(one)).ToArray();
        if (missing.Length == 0) { Welcome(); return; }
        bool inScout = missing.All(one => one.Parts.Append(one).All(part => File.Exists(Path.Combine(ScoutModels, part.File))));
        string size = (missing.Sum(one => one.TotalBytes) / 1e9).ToString("0.0");
        Clear();
        Head("Primero, los modelos");
        Text($"Hacen falta Kroko y Cohere ({size} GB). TinyASR ya viene aquí. " + (inScout
            ? "Scout ya los tiene: puedo copiarlos de su carpeta. Solo los leo, no cambio nada en Scout."
            : "Se bajan de donde los publican sus autores. Si se corta, al volver a abrir sigue donde iba."));
        if (inScout) Buttons(Button("Copiar los de Scout", () => Fetch(missing, copy: true), main: true), Button("Bajarlos de internet", () => Fetch(missing, copy: false)));
        else Buttons(Button("Bajarlos", () => Fetch(missing, copy: false), main: true));
    }

    async void Fetch(CatalogModel[] missing, bool copy)
    {
        if (busy) return;
        busy = true;
        Clear();
        Head(copy ? "Copiando los modelos" : "Bajando los modelos");
        var (line, bar) = Progress();
        try
        {
            using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            double total = missing.Sum(one => one.TotalBytes), before = 0;
            foreach (var one in missing)
            {
                line.Text = one.Name;
                // A copy goes where an interrupted download would be: the store checks it whole before taking it.
                if (copy) await Task.Run(() =>
                {
                    Directory.CreateDirectory(store.Directory);
                    foreach (var part in one.Parts.Append(one)) if (!store.Installed(part)) File.Copy(Path.Combine(ScoutModels, part.File), store.PathOf(part) + ".partial", overwrite: true);
                }, closing.Token);
                double start = before;
                var progress = new Progress<(long Done, long Total)>(now => bar((start + now.Done) / total));
                await Task.Run(() => store.DownloadAsync(one, client, progress, closing.Token), closing.Token);
                before += one.TotalBytes;
            }

            busy = false;
            Welcome();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            busy = false;
            Clear();
            Head("No se pudo terminar");
            Text(error.Message);
            Buttons(Button("Intentar otra vez", Models, main: true));
        }
    }

    void Welcome()
    {
        int done = Phrases.Asked.Count(one => recordings.Has(one.Id));
        Clear();
        Head(done == 0 ? "Vas a leer unas frases en voz alta" : $"Llevas {done} de {Phrases.Asked.Length} frases");
        Text($"Son {Phrases.Asked.Length} frases cortas, unos tres minutos. Las grabas una sola vez y los tres modelos oyen la misma grabación. Usa el micrófono con el que le hablas siempre a Scout, y empieza a hablar como lo haces con él, sin esperar.\n\nTu voz se queda en la carpeta de este programa. Nada se manda a internet.");
        var buttons = new List<Button> { Button(done == 0 ? "Empezar" : done < Phrases.Asked.Length ? "Seguir" : "Ver el resultado", done < Phrases.Asked.Length ? Next : Finish, main: true) };
        if (done is > 0 && done < Phrases.Asked.Length) buttons.Add(Button("Ver el resultado con las que llevo", Finish));
        if (done > 0) buttons.Add(Button("Borrar mis grabaciones", Forget));
        Buttons([.. buttons]);
    }

    void Forget()
    {
        if (MessageBox.Show(this, "Todavía sirven para comprobar los arreglos sin que repitas nada. Si las borras, no se pueden recuperar.", Title, MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        recordings.Clear();
        told = null;
        Welcome();
    }

    /// <summary>The first one that is missing.</summary>
    void Next()
    {
        at = Array.FindIndex(Phrases.Asked, one => !recordings.Has(one.Id));
        if (at < 0) { Finish(); return; }
        if (Phrases.Asked[at].Group is var group && group != told) { told = group; Part(group); }
        else Ask();
    }

    void Part(string group)
    {
        int index = Array.FindIndex(Phrases.Groups, one => one.Group == group);
        string[] parts = [.. Phrases.Asked.Select(one => one.Group).Distinct()];
        Clear();
        Small($"Parte {Array.IndexOf(parts, group) + 1} de {parts.Length}");
        Head(group);
        Text(Phrases.Groups[index].Tell);
        Buttons(Button("Entendido  (espacio)", () => Ask(), main: true));
    }

    void Ask(string? trouble = null)
    {
        var phrase = Phrases.Asked[at];
        Clear();
        Small($"{at + 1} de {Phrases.Asked.Length} · {phrase.Group}");
        Say(phrase);
        if (trouble is not null) Text(trouble);
        var buttons = new List<Button> { Button("Grabar  (espacio)", Record, main: true) };
        int last = at - 1;
        if (last >= 0 && recordings.Has(Phrases.Asked[last].Id)) buttons.Add(Button("Repetir la anterior", () => { at = last; Ask(); }));
        buttons.Add(Button("Descansar", Welcome));
        Buttons([.. buttons]);
    }

    void Record()
    {
        if (recording) return;
        var phrase = Phrases.Asked[at];
        lock (levels) levels.Clear();
        try { microphone.Start(null, 40); }
        catch (Exception error) { Ask("No pude abrir el micrófono (" + error.Message + "). Revisa que esté conectado y que Windows lo permita."); return; }
        clock.Restart();
        recording = true;
        Clear();
        Small("Grabando");
        Say(phrase);
        meter = new Border { Height = 6, CornerRadius = new(3), Background = Accent, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        body.Children.Add(new Border { Height = 6, Width = 320, CornerRadius = new(3), Background = Track, Margin = new(0, 20, 0, 0), Child = meter });
        Buttons(Button("Ya la dije  (espacio)", Keep, main: true), Button("Otra vez", () => { recording = false; microphone.Cancel(); Ask(); }));
    }

    void Hear(float level)
    {
        lock (levels) levels.Add(((int)clock.ElapsedMilliseconds, level));
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () => { if (meter is { } bar) bar.Width = Math.Clamp((20 * Math.Log10(Math.Max(level, 1e-4)) + 60) / 50, 0, 1) * 320; });
    }

    async void Keep()
    {
        if (!recording) return;
        recording = false;
        space = null;
        await Task.Delay(250); // The end of the last word is still on its way.
        float[] samples = microphone.StopAndDrain();
        (int At, float Level)[] measured;
        lock (levels) measured = [.. levels];
        if (samples.Length < Recordings.Rate / 2 || samples.Max(Math.Abs) < LowestLevel) { Ask("Casi no se oyó nada. Dila otra vez, un poco más cerca."); return; }
        recordings.Save(Phrases.Asked[at].Id, samples, measured);
        Next();
    }

    async void Finish()
    {
        if (busy) return;
        busy = true;
        Clear();
        Head("Los modelos están oyendo tus frases");
        Text("Puede tardar unos minutos. No hace falta que hagas nada.");
        var (line, bar) = Progress();
        try
        {
            string report = await Trial.RunAsync(recordings, store, (text, part) => Dispatcher.BeginInvoke(() => { line.Text = text; bar(part); }), closing.Token);
            await File.WriteAllTextAsync(Path.Combine(recordings.Folder, "resultado.txt"), report);
            busy = false;
            Show(report);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            busy = false;
            Clear();
            Head("La prueba no pudo terminar");
            Text(error.Message);
            Buttons(Button("Volver", Welcome, main: true));
        }
    }

    void Show(string report)
    {
        Clear();
        Head("Resultado");
        Text("Copia el resultado y pégalo en el chat. Lleva solo texto, tu voz no.\n\nNo borres esta carpeta ni las grabaciones: con ellas se pueden comprobar los arreglos sin que repitas nada.");
        Button copy = null!;
        copy = Button("Copiar el resultado", () => { Clipboard.SetText(report); copy.Content = "Copiado"; }, main: true);
        Buttons(copy, Button("Volver", Welcome));
        body.Children.Add(new TextBox { Text = report, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Height = 300, Width = 780, Margin = new(0, 24, 0, 0), Padding = new(14), FontSize = 13, Background = Plain, Foreground = Ink, BorderThickness = new(0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
    }

    void Clear() { body.Children.Clear(); space = null; meter = null; }
    void Head(string text) => Add(text, 30, Ink, 0, FontWeights.SemiBold);
    void Small(string text) => Add(text, 14, Quiet, 0);
    void Text(string text) => Add(text, 17, Quiet, 14);
    void Add(string text, double size, Brush brush, double above, FontWeight? weight = null) =>
        body.Children.Add(new TextBlock { Text = text, FontSize = size, Foreground = brush, FontWeight = weight ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new(0, above, 0, 0), LineHeight = size * 1.4 });

    void Say(Phrase phrase)
    {
        Add("«" + phrase.Say + "»", 34, Ink, 16, FontWeights.SemiBold);
        if (phrase.Hint is { } hint) Add(hint, 18, Frozen(0x8F, 0xB8, 0xFF), 12);
        else if (phrase.Group is Phrases.Pauses) Add("En los tres puntos, cállate dos segundos", 18, Frozen(0x8F, 0xB8, 0xFF), 12);
        else if (phrase.Group is Phrases.Music) Add("Con la música sonando", 18, Frozen(0x8F, 0xB8, 0xFF), 12);
    }

    void Buttons(params Button[] buttons)
    {
        var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 30, 0, 0) };
        foreach (var one in buttons) row.Children.Add(one);
        body.Children.Add(row);
    }

    Button Button(string text, Action act, bool main = false)
    {
        var shape = new FrameworkElementFactory(typeof(Border));
        shape.SetValue(Border.CornerRadiusProperty, new CornerRadius(21));
        shape.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        shape.SetValue(Border.PaddingProperty, new Thickness(22, 0, 22, 0));
        var inside = new FrameworkElementFactory(typeof(ContentPresenter));
        inside.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        inside.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        shape.AppendChild(inside);
        var button = new Button { Content = text, Height = 42, FontSize = 16, Margin = new(6), Foreground = Ink, Background = main ? Accent : Plain, Cursor = Cursors.Hand, Template = new ControlTemplate(typeof(Button)) { VisualTree = shape } };
        button.Click += (_, _) => act();
        button.MouseEnter += (_, _) => button.Opacity = .88;
        button.MouseLeave += (_, _) => button.Opacity = 1;
        if (main) space = act;
        return button;
    }

    (TextBlock Line, Action<double> Bar) Progress()
    {
        Text("");
        var line = (TextBlock)body.Children[^1];
        var fill = new Border { Height = 8, CornerRadius = new(4), Background = Accent, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        body.Children.Add(new Border { Height = 8, Width = 420, CornerRadius = new(4), Background = Track, Margin = new(0, 18, 0, 0), Child = fill });
        return (line, part => fill.Width = Math.Clamp(part, 0, 1) * 420);
    }
}
