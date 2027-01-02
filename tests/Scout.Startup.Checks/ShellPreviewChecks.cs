using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Scout.Core;

internal static partial class Program
{
    static async Task RunShellPreviewChecks(IndexStore store, string library, string root)
    {
        // 1. Extension gating & normalization
        foreach (string sample in new[]
        {
            ".docx", ".DOCX", "report.docx", @"C:\docs\memo.doc", ".odt",
            "budget.xlsx", @"C:\sheets\legacy.xls", "deck.pptx", "slides.PPT", "xlsx"
        })
        {
            Check(Scout.ShellPreviewHost.IsSupportedExtension(sample), $"ShellPreviewHost accepts Office target: {sample}");
        }

        foreach (string rejected in new[]
        {
            "", "   ", ".pdf", ".txt", ".cs", ".html", ".png", "makefile", @"C:\folder\docx", "notes.md"
        })
        {
            Check(!Scout.ShellPreviewHost.IsSupportedExtension(rejected), $"ShellPreviewHost rejects non-Office target: '{rejected}'");
        }

        Check(
            Scout.ShellPreviewHost.IsLegacyBinaryOfficeExtension(".doc")
            && Scout.ShellPreviewHost.IsLegacyBinaryOfficeExtension("sheet.XLS")
            && Scout.ShellPreviewHost.IsLegacyBinaryOfficeExtension("slides.ppt")
            && !Scout.ShellPreviewHost.IsLegacyBinaryOfficeExtension(".docx")
            && !Scout.ShellPreviewHost.IsLegacyBinaryOfficeExtension(".odt")
            && !Scout.ShellPreviewHost.IsLegacyBinaryOfficeExtension(".xlsx")
            && !Scout.ShellPreviewHost.IsLegacyBinaryOfficeExtension(".pptx"),
            "ShellPreviewHost distinguishes legacy binary Office (.doc/.xls/.ppt) from OpenXML/ODT");

        // 2. Registry CLSID resolution: direct, ProgID fallback, SystemFileAssociations fallback, invalid CLSID rejection
        const string shellEx = @"\ShellEx\{8895b1c6-b41f-4c1c-a562-0d564250836f}";
        var wordClsid = new Guid("84F66100-FF7C-4fb4-B0C0-02CD7FB668FE");
        var excelClsid = new Guid("00020827-0000-0000-C000-000000000046");
        var pptClsid = new Guid("65235197-874B-4A07-BDC5-E65EA825B718");

        var directMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".docx" + shellEx] = wordClsid.ToString("B"),
            [".xlsx" + shellEx] = excelClsid.ToString("B"),
            [".pptx" + shellEx] = pptClsid.ToString("B")
        };
        Check(
            Scout.ShellPreviewHost.TryResolveHandlerClsid("plan.docx", out var resolvedWord, k => directMap.GetValueOrDefault(k))
            && resolvedWord == wordClsid
            && Scout.ShellPreviewHost.TryResolveHandlerClsid(".xlsx", out var resolvedExcel, k => directMap.GetValueOrDefault(k))
            && resolvedExcel == excelClsid
            && Scout.ShellPreviewHost.TryResolveHandlerClsid("deck.PPTX", out var resolvedPpt, k => directMap.GetValueOrDefault(k))
            && resolvedPpt == pptClsid,
            "TryResolveHandlerClsid resolves direct HKCR ShellEx GUIDs for Word/Excel/PowerPoint");

        var progIdMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".doc" + shellEx] = "not-a-guid",
            [".doc"] = "Word.Document.8",
            ["Word.Document.8" + shellEx] = wordClsid.ToString("B")
        };
        Check(
            Scout.ShellPreviewHost.TryResolveHandlerClsid("legacy.doc", out var progResolved, k => progIdMap.GetValueOrDefault(k))
            && progResolved == wordClsid,
            "TryResolveHandlerClsid falls back through ProgID when direct key is invalid or absent");

        var sysAssocMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".odt"] = "OpenOffice.Writer",
            ["SystemFileAssociations\\.odt" + shellEx] = wordClsid.ToString("B")
        };
        Check(
            Scout.ShellPreviewHost.TryResolveHandlerClsid("notes.odt", out var sysResolved, k => sysAssocMap.GetValueOrDefault(k))
            && sysResolved == wordClsid,
            "TryResolveHandlerClsid falls back to SystemFileAssociations when direct and ProgID handlers are missing");

        var emptyMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".xls" + shellEx] = Guid.Empty.ToString("B")
        };
        Check(
            !Scout.ShellPreviewHost.TryResolveHandlerClsid("sheet.xls", out var emptyResolved, k => emptyMap.GetValueOrDefault(k))
            && emptyResolved == Guid.Empty,
            "TryResolveHandlerClsid rejects Guid.Empty and missing registrations");

        bool queriedForNonOffice = false;
        Check(
            !Scout.ShellPreviewHost.TryResolveHandlerClsid("readme.txt", out _, _ => { queriedForNonOffice = true; return wordClsid.ToString("B"); })
            && !queriedForNonOffice,
            "TryResolveHandlerClsid gates non-Office extensions before registry lookup");

        var asyncUnsupported = await Scout.ShellPreviewHost.TryResolveHandlerClsidAsync("readme.txt");
        Check(!asyncUnsupported.Found && asyncUnsupported.Clsid == Guid.Empty,
            "TryResolveHandlerClsidAsync gates unsupported extensions without blocking UI");

        // 3. Out-of-proc activation fallback & disposal safety (no Office UI launched)
        Check(
            await Scout.ShellPreviewHost.TryActivateMarshaledAsync(Guid.Empty, CancellationToken.None) == IntPtr.Zero,
            "TryActivateMarshaledAsync returns IntPtr.Zero for Guid.Empty");

        using (var cancelledCts = new CancellationTokenSource())
        {
            cancelledCts.Cancel();
            Check(
                await Scout.ShellPreviewHost.TryActivateMarshaledAsync(wordClsid, cancelledCts.Token) == IntPtr.Zero,
                "TryActivateMarshaledAsync honors pre-cancelled token immediately");
        }

        var bogusClsid = new Guid("11111111-2222-3333-4444-555555555555");
        Check(
            await Scout.ShellPreviewHost.TryActivateMarshaledAsync(bogusClsid, CancellationToken.None, TimeSpan.FromMilliseconds(300)) == IntPtr.Zero,
            "TryActivateMarshaledAsync fails gracefully for unregistered CLSID");

        using (var host = new Scout.ShellPreviewHost())
        {
            Check(!host.AttachAndPreview(IntPtr.Zero, Path.Combine(library, "missing.docx")),
                "ShellPreviewHost.AttachAndPreview rejects zero marshaled stream safely");
            Check(!await host.ActivateAndPreviewAsync(Guid.Empty, Path.Combine(library, "missing.docx"), CancellationToken.None),
                "ShellPreviewHost.ActivateAndPreviewAsync rejects Guid.Empty and missing files safely");
            host.UnloadAndReleaseHandler();
            host.Dispose();
            host.Dispose();
        }

        // Verify slow/hung COM activation aborts within bounded timeout without blocking the UI thread
        {
            string probeDocx = Path.Combine(library, "timeout-probe.docx");
            File.WriteAllText(probeDocx, "probe");
            var prevHook = Scout.ShellPreviewHost.ActivationOverrideForTests;
            try
            {
                Scout.ShellPreviewHost.ActivationOverrideForTests = async (_, ct, _) =>
                {
                    await Task.Delay(3000, ct);
                    return IntPtr.Zero;
                };
                using var tempHost = new Scout.ShellPreviewHost();
                var tempWindow = new Window { Content = tempHost, Width = 400, Height = 300, ShowInTaskbar = false, ShowActivated = false, Opacity = 0 };
                tempWindow.Show();
                tempHost.UpdateLayout();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                bool ok = await tempHost.ActivateAndPreviewAsync(wordClsid, probeDocx, CancellationToken.None, TimeSpan.FromMilliseconds(120));
                sw.Stop();
                tempWindow.Close();
                Check(!ok && sw.ElapsedMilliseconds < 1500,
                    $"ShellPreviewHost.ActivateAndPreviewAsync returns false on timeout without blocking UI ({sw.ElapsedMilliseconds} ms)");
            }
            finally
            {
                Scout.ShellPreviewHost.ActivationOverrideForTests = prevHook;
                try { File.Delete(probeDocx); } catch { }
            }
        }

        // 4. ShellThumbnailLoader gating & safe fallback
        Check(
            Scout.ShellThumbnailLoader.IsSupported("doc.docx")
            && Scout.ShellThumbnailLoader.IsSupported("sheet.xls")
            && !Scout.ShellThumbnailLoader.IsSupported("photo.png")
            && !Scout.ShellThumbnailLoader.IsSupported("doc.pdf"),
            "ShellThumbnailLoader gates to Office extensions");

        Check(
            await Scout.ShellThumbnailLoader.LoadAsync(Path.Combine(library, "does-not-exist.docx")) is null
            && await Scout.ShellThumbnailLoader.LoadAsync(Path.Combine(library, "scoutprobe.txt")) is null,
            "ShellThumbnailLoader returns null safely for missing or non-Office files");

        using (var thumbCancel = new CancellationTokenSource())
        {
            thumbCancel.Cancel();
            bool thumbCancelled = false;
            try { await Scout.ShellThumbnailLoader.LoadAsync(Path.Combine(library, "scoutprobe.docx"), 256, thumbCancel.Token); }
            catch (OperationCanceledException) { thumbCancelled = true; }
            Check(thumbCancelled, "ShellThumbnailLoader honors CancellationToken");
        }

        // 5. MainWindow.IsPreviewableFile gating for OpenXML + legacy Office
        Check(
            Scout.MainWindow.IsPreviewableFile("a.docx")
            && Scout.MainWindow.IsPreviewableFile("a.odt")
            && Scout.MainWindow.IsPreviewableFile("a.pptx")
            && Scout.MainWindow.IsPreviewableFile("a.xlsx")
            && Scout.MainWindow.IsPreviewableFile("a.doc") == Scout.ShellPreviewHost.HasRegisteredHandler(".doc")
            && Scout.MainWindow.IsPreviewableFile("a.xls") == Scout.ShellPreviewHost.HasRegisteredHandler(".xls")
            && Scout.MainWindow.IsPreviewableFile("a.ppt") == Scout.ShellPreviewHost.HasRegisteredHandler(".ppt"),
            "MainWindow.IsPreviewableFile recognizes OpenXML/ODT and gates .doc/.xls/.ppt on Shell handler registration");
        Check(new[]{"a.docm","a.dotx","a.xlsm","a.pptm","a.ppsx","a.rtf","a.epub","a.ods","a.odp","a.eml","a.srt"}.All(Scout.MainWindow.IsPreviewableFile)&&!Scout.MainWindow.IsPreviewableFile("a.xlsb"),"what Scout reads since 0.14.0 is also seen in its preview");

        // 6. PreviewView automatic fallback to structured Word viewer when COM activation fails
        // Inside the folder that Scout has in its settings: anything outside it leaves the index, and stops
        // being readable, whenever Scout goes through its folders in the background.
        string officeDir = Path.Combine(library, "office-shell-checks");
        Directory.CreateDirectory(officeDir);
        string syntheticDocx = Path.Combine(officeDir, "presupuesto.docx");
        using (var fs = File.Create(syntheticDocx))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("word/document.xml");
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write("""
                <?xml version="1.0" encoding="utf-8"?>
                <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
                  <w:body>
                    <w:p><w:r><w:t>Presupuesto anual Scout 2026</w:t></w:r></w:p>
                  </w:body>
                </w:document>
                """);
        }

        string syntheticPptx = Path.Combine(officeDir, "resumen.pptx");
        using (var fs = File.Create(syntheticPptx))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("ppt/slides/slide1.xml");
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write("""
                <?xml version="1.0" encoding="utf-8"?>
                <p:presentation xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">
                  <p:cSld><p:spTree><p:sp><p:txBody><a:p><a:r><a:t>Diapositiva ejecutiva</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld>
                </p:presentation>
                """);
        }

        string syntheticDoc = Path.Combine(officeDir, "legacy.doc");
        File.WriteAllBytes(syntheticDoc, [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]);

        await store.UpdatePathsAsync([syntheticDocx, syntheticPptx, syntheticDoc], [library]);
        // The background pass may come at any moment. Here it always comes, so the documents have to survive it.
        await store.IndexMetadataAsync([library], null, CancellationToken.None);

        var previousOverride = Scout.ShellPreviewHost.ActivationOverrideForTests;
        Scout.ShellPreviewHost.ActivationOverrideForTests = (_, _, _) => Task.FromResult(IntPtr.Zero);
        using var preview = new Scout.PreviewView();
        try
        {
            var docxHit = new Hit("presupuesto.docx", syntheticDocx, "office", "Presupuesto anual Scout 2026", HitKinds.File);
            await preview.Load(docxHit, store, "Presupuesto");
            var shellSurface = (Border)preview.FindName("ShellSurface");
            var textPanel = (Grid)preview.FindName("TextPanel");
            var officePanel = (Grid)preview.FindName("OfficePanel");
            var toggleButton = (Button)preview.FindName("OfficeModeToggleButton");
            var richText = (RichTextBox)preview.FindName("Text");
            string renderedText = new TextRange(richText.Document.ContentStart, richText.Document.ContentEnd).Text;

            Check(
                shellSurface.Visibility == Visibility.Collapsed
                && textPanel.Visibility == Visibility.Visible
                && toggleButton.Visibility == Visibility.Collapsed
                && renderedText.Contains("Presupuesto anual Scout 2026", StringComparison.Ordinal),
                $"PreviewView automatically falls back to structured Word viewer without error dialog when Shell handler activation fails (shell {shellSurface.Visibility}, text {textPanel.Visibility}, toggle {toggleButton.Visibility}, indexed {store.CanAccessPath(syntheticDocx)}: {renderedText.Trim()})");

            var pptxHit = new Hit("resumen.pptx", syntheticPptx, "office", "[Diapositiva 1] Diapositiva ejecutiva", HitKinds.File);
            await preview.Load(pptxHit, store, "ejecutiva");
            Check(
                shellSurface.Visibility == Visibility.Collapsed
                && officePanel.Visibility == Visibility.Visible
                && toggleButton.Visibility == Visibility.Collapsed,
                "PreviewView automatically falls back to PowerPoint viewer when Shell handler activation fails");

            var docHit = new Hit("legacy.doc", syntheticDoc, "office", "Resumen legado", HitKinds.File);
            await preview.Load(docHit, store, "legado");
            string docFallbackText = new TextRange(richText.Document.ContentStart, richText.Document.ContentEnd).Text;
            Check(
                shellSurface.Visibility == Visibility.Collapsed
                && textPanel.Visibility == Visibility.Visible
                && docFallbackText.Contains("Resumen legado", StringComparison.Ordinal),
                $"PreviewView falls back gracefully for legacy .doc when Shell handler activation fails (shell {shellSurface.Visibility}, text {textPanel.Visibility}, indexed {store.CanAccessPath(syntheticDoc)}: {docFallbackText.Trim()})");
        }
        finally
        {
            Scout.ShellPreviewHost.ActivationOverrideForTests = previousOverride;
        }
    }
}
