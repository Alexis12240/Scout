using Scout.Core;
using Microsoft.Data.Sqlite;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

int checks = 0;
void Check(bool pass, string name) { if (!pass) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); }
var workspace = Path.Combine(Path.GetTempPath(), "Scout-Extraction-Checks-" + Guid.NewGuid().ToString("N"));
// The index store and its sidecars live beside the indexed corpus, as in production;
// inside it, the sweep would try to extract its own locked SQLite files.
var root = Path.Combine(workspace, "corpus");
var indexDb = Path.Combine(workspace, "fixture.sqlite");
Directory.CreateDirectory(root);
string Write(string name, string content) { var path = Path.Combine(root, name); File.WriteAllText(path, content); return path; }
try
{
    var html = Write("note.html", """
        <!doctype html><html><head><title>Nota ficticia</title>
        <script src="https://example.invalid/a.js">contraseña de ignis invisible; if (a < b) { x = '</scripture>'; }</script>
        <style>.x:after { content: "contraseña de ignis"; }</style></head><body>
        <!-- secreto ficticio -->
        <template><p>contenido plantilla</p><template>anidada</template><script>'</template>'</script></template>
        <p data-example="a > b">Un <strong>error</strong> &amp; una soluci&#243;n.</p>
        <p>Ignis &lt;script&gt; es texto visible.</p><img src="https://example.invalid/image.png">
        </body></html>
        """);
    var extraction = ContentReader.ReadDetailed(html);
    Check(extraction.Text.Contains("Un error & una solución.") && extraction.Text.Contains("Ignis <script> es texto visible."), "HTML visible text, entities and inline word boundaries");
    Check(!extraction.Text.Contains("contraseña") && !extraction.Text.Contains("plantilla") && !extraction.Text.Contains("anidada") && !extraction.Text.Contains("ficticio"), "comments, nested templates, scripts and styles never become body text");
    Check(!extraction.Text.Contains("https://") && !extraction.Text.Contains("data-example"), "HTML attributes and remote resource URIs are not indexed");
    Check(extraction.Coverage == ExtractionCoverage.Complete && extraction.ExtractorProfile == "html-passive-v2" && extraction.BodyVersion == 2, "versioned coverage for passive HTML text channel");
    Check(extraction.Units is [var unit] && unit.Kind == "html_document" && unit.StartUtf16 == 0 && unit.LengthUtf16 == extraction.Text.Length && unit.Page is null, "HTML evidence offsets are extracted UTF-16 text without fabricated page or source coordinates");
    Check(ContentReader.Read(html) == extraction.Text && ContentReader.CurrentVersion("x.htm") == 2 && ContentReader.CurrentVersion("x.pdf") == 1 && ContentReader.CurrentVersion("x.cs") == 0, "legacy Read API preserved with selective format versions");
    var htm = Write("upper.HTM", "<P>uno</P><P>dos</P><TABLE><TR><TD>tres</TD><TD>cuatro</TD></TR></TABLE>");
    Check(ContentReader.Read(htm) == "uno\ndos\ntres\ncuatro", "HTM, uppercase tags and block/table boundaries remain searchable words");
    var longScript = Write("large-script.html", "<script>" + new string('x', ContentReader.MaxTextChars + 100) + "</script><p>contenido posterior</p>");
    Check(ContentReader.ReadDetailed(longScript).Text == "contenido posterior", "script bytes do not consume extracted text quota");
    var big = ContentReader.ReadDetailed(Write("long.html", "<p>" + new string('x', ContentReader.MaxTextChars + 1) + "</p>"));
    Check(big.Coverage == ExtractionCoverage.Partial && big.Reason == "char_limit" && big.Text.Length == ContentReader.MaxTextChars, "HTML output quota is explicit partial coverage");
    var binary = ContentReader.ReadDetailed(Write("binary.txt", "prefix\0suffix"));
    Check(binary.Text == "" && binary.Reason == "binary" && binary.Coverage == ExtractionCoverage.Empty, "binary-like input not published as text");
    var lines = ContentReader.ReadDetailed(Write("source.cs", "// usuario\nvar señal = \"😀\";\n"));
    Check(lines.Coverage == ExtractionCoverage.Complete && lines.Text.Contains("señal") && lines.Units.Single().LastLine == 3, "own source code retained with UTF-16 line evidence");
    var lineEvidence = ContentEvidence.ForRange(lines, lines.Text.IndexOf("var", StringComparison.Ordinal), lines.Text.IndexOf('\n', lines.Text.IndexOf("var", StringComparison.Ordinal)) - lines.Text.IndexOf("var", StringComparison.Ordinal)).Single();
    Check(lineEvidence.FirstLine == 2 && lineEvidence.LastLine == 2, "known text span maps to exact source line without UTF-8/UTF-16 confusion");
    bool splitRejected = false;
    try { ContentEvidence.ForRange(lines, lines.Text.IndexOf("😀", StringComparison.Ordinal) + 1, 1); } catch (ArgumentException) { splitRejected = true; }
    Check(splitRejected, "evidence range refuses split surrogate pairs");
    var longText = ContentReader.ReadDetailed(Write("long.txt", new string('x', ContentReader.MaxTextChars - 1) + "😀"));
    Check(longText.Coverage == ExtractionCoverage.Partial && longText.Reason == "char_limit" && !char.IsHighSurrogate(longText.Text[^1]), "plain text quota preserves valid Unicode and explicit partial state");
    var oversized = Path.Combine(root, "oversized.txt");
    using (var stream = File.Create(oversized)) stream.SetLength(ContentReader.MaxFileBytes + 1);
    Check(ContentReader.ReadDetailed(oversized).Coverage == ExtractionCoverage.Skipped && ContentReader.ReadDetailed(oversized).Reason == "file_limit", "file quota distinguished from empty content");
    Check(ContentReader.ReadDetailed(Write("recording.mp3", "fixture")).Coverage == ExtractionCoverage.Unsupported, "audio remains unsupported rather than falsely transcribed");
    await MoreDocumentChecks.Run(workspace, Check);
    using (var cancel = new CancellationTokenSource())
    {
        cancel.Cancel(); bool cancelled = false;
        try { ContentReader.ReadDetailed(html, cancel.Token); } catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled, "extraction accepts cancellation before reading");
    }
    var pdf = new PdfDocumentBuilder(); var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
    var first = pdf.AddPage(PageSize.A4);
    first.AddText("un", 12, new PdfPoint(50, 700), font); first.AddText("error", 12, new PdfPoint(80, 700), font);
    var second = pdf.AddPage(PageSize.A4); second.AddText("evidencia", 12, new PdfPoint(50, 700), font);
    string pdfPath = Path.Combine(root, "Reporte_Practica_01_Mamdani.pdf"); File.WriteAllBytes(pdfPath, pdf.Build());
    var pages = ContentReader.ReadDetailed(pdfPath);
    Check(pages.Coverage == ExtractionCoverage.Complete && pages.TotalPages == 2 && pages.ProcessedPages == 2 && pages.Units.Count == 2, "PDF digital text coverage and real page count retained");
    Check(pages.Units[0].Page == 1 && pages.Text.Substring(pages.Units[0].StartUtf16, pages.Units[0].LengthUtf16).Contains("un error"), "geometric PDF evidence maps query text to page one");
    Check(ContentEvidence.ForRange(pages, pages.Text.IndexOf("un error", StringComparison.Ordinal), "un error".Length).Single().Page == 1, "known PDF text span navigates to its actual extraction page");
    var scanned = new PdfDocumentBuilder(); scanned.AddPage(PageSize.A4); var emptyPdf = Path.Combine(root, "scan.pdf"); File.WriteAllBytes(emptyPdf, scanned.Build());
    var empty = ContentReader.ReadDetailed(emptyPdf);
    Check(empty.Coverage == ExtractionCoverage.Empty && empty.Reason == "no_text", "PDF without text is explicitly empty; page markers do not imply OCR");
    var tooMany = new PdfDocumentBuilder(); for (int i = 0; i < ContentReader.MaxPdfPages + 1; i++) tooMany.AddPage(PageSize.A4);
    string cappedPdf = Path.Combine(root, "page-limit.pdf"); File.WriteAllBytes(cappedPdf, tooMany.Build());
    var capped = ContentReader.ReadDetailed(cappedPdf);
    Check(capped.Coverage == ExtractionCoverage.Partial && capped.Reason == "page_limit" && capped.ProcessedPages == 500 && capped.TotalPages == 501, "PDF page quota cannot be reported as complete coverage");

    // Synthetic, explicitly fictional query regressions. No personal base/model is opened.
    var ignis = Write("ignis-note.htm", "<h1>Nota ficticia</h1><p>La contraseña de ignis está descrita en este ejemplo, sin credenciales reales.</p>");
    var library = Write("library.html", "<script>contraseña de ignis</script><p>Manual de biblioteca</p>");
    var index = new IndexStore(indexDb);
    await index.UpdatePathsAsync([pdfPath, html, ignis, library], [root]);
    await index.IndexMetadataAsync([root], null, CancellationToken.None);
    while (await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256, CancellationToken.None) > 0) { }
    var lexical = index.SearchContent("contraseña de ignis");
    Check(lexical.Any(h => h.Path == ignis) && lexical.All(h => h.Path != library && h.Path != html), "contraseña de ignis: visible-text candidate recovered, script-only candidates removed");
    var merged = HybridSearch.Fuse("contraseña de ignis", lexical, index.SearchNames("contraseña de ignis"));
    Check(merged.First().Hit.Path == ignis && merged.First().Hit.Preview.Contains("ignis") && !merged.First().Hit.Preview.Contains("<p>"), "contraseña de ignis: fictional expected document first with readable evidence");
    Check(index.SearchContent("un error").Any(h => h.Path == pdfPath), "un error: PDF with independently positioned words enters content candidates");
    using (var db = new SqliteConnection("Data Source=" + indexDb))
    {
        db.Open(); using var seed = db.CreateCommand();
        seed.CommandText = "UPDATE files SET body='<script>credential noise</script><p>old raw</p>',body_stamp=stamp,body_version=0 WHERE path=$p";
        seed.Parameters.AddWithValue("$p", ignis); seed.ExecuteNonQuery();
    }
    await index.IndexMetadataAsync([root], null, CancellationToken.None);
    while (await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256, CancellationToken.None) > 0) { }
    Check(index.Documents().Single(d => d.Path == ignis).ContentVersion == 2 && index.DocumentBody(ignis) == ContentReader.Read(ignis), "unchanged legacy HTML body repaired selectively to extraction version two");
    string emptyRepair = Write("empty-repair.html", "<script>solo contenido activo</script>");
    await index.UpdatePathsAsync([emptyRepair], [root]);
    using (var db = new SqliteConnection("Data Source=" + indexDb))
    {
        db.Open(); using var seed = db.CreateCommand();
        seed.CommandText = "UPDATE files SET body='texto histórico conservado',body_stamp=stamp,body_version=0 WHERE path=$p";
        seed.Parameters.AddWithValue("$p", emptyRepair); seed.ExecuteNonQuery();
    }
    int repairErrors = 0;
    await index.IndexMetadataAsync([root], new InlineProgress(value => repairErrors = value.Errors), CancellationToken.None);
    while (await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256, CancellationToken.None) > 0) { }
    Check(index.DocumentBody(emptyRepair) == "texto histórico conservado" && index.Documents().Single(d => d.Path == emptyRepair).ContentVersion == 0 && repairErrors == 0 && index.RetainedRepairCount() > 0,
        "empty repair preserves old body/version and records a retained attempt without a decoder error");
    string coordinated=Write("coordinated.txt","a revision guarded by the coordinator");
    await index.UpdatePathsAsync([coordinated],[root]);
    var revision=index.CaptureExtractionRevision(coordinated,0,false)!;
    await using(var owner=new ExtractionCoordinator(index))
    {
        var committed=await owner.ExtractAsync(revision);
        Check(committed.State==ExtractionCommitState.Published && index.DocumentBody(coordinated).Contains("revision guarded"),"coordinator commits real source body and searchable state");
        Check(owner.Persistence.Completed==1 && owner.Persistence.BufferedBytes==0,"persistence releases payload after physical commit");
    }
    string extractionSource;
    using(var db=new SqliteConnection("Data Source="+index.WorkGraphPath))
    {db.Open();using var c=db.CreateCommand();c.CommandText="SELECT source FROM work_source WHERE path=$p";c.Parameters.AddWithValue("$p",coordinated);extractionSource=(string)c.ExecuteScalar()!;}
    var recoveryGraph=new DurableWorkGraph(index.WorkGraphPath);recoveryGraph.InvalidateMaterialization(extractionSource+"/publish");
    await using(var maintenance=new ExtractionCoordinator(index))
    {
        for(int i=0;i<32;i++)if(maintenance.RecoverCommitted().SweepComplete)break;
    }
    Check(recoveryGraph.Completed(extractionSource+"/publish"),"maintenance recovers extraction publication without scheduling a parser");
    var persisted=index.CaptureExtractionRevision(coordinated,0,false)!;
    var noParser=new ContentReaderSnapshot((path,ct)=>throw new Exception("already committed source must not reparse"),_=>0);
    await using(var owner=new ExtractionCoordinator(index,noParser))
        Check((await owner.ExtractAsync(persisted)).State==ExtractionCommitState.AlreadyCurrent,"durable extraction receipt reopens without rerunning the parser");
    using(var db=new SqliteConnection("Data Source="+index.WorkGraphPath))
    {
        db.Open();using var c=db.CreateCommand();c.CommandText="SELECT count(*) FROM work_node n JOIN work_source s ON s.source=n.source WHERE s.path=$p AND n.state='completed' AND n.stage IN ('observe','extract','publish')";c.Parameters.AddWithValue("$p",coordinated);
        Check(Convert.ToInt32(c.ExecuteScalar())==3,"real catalog-to-extraction-to-publication traversal has durable completed dependencies");
    }
    using(var db=new SqliteConnection("Data Source="+indexDb))
    {db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE files SET body='',body_stamp=-1 WHERE path=$p";c.Parameters.AddWithValue("$p",coordinated);c.ExecuteNonQuery();}
    await using(var maintenance=new ExtractionCoordinator(index))
    {
        for(int i=0;i<32;i++)if(maintenance.RecoverCommitted().SweepComplete)break;
    }
    Check(!recoveryGraph.Completed(extractionSource+"/extract")&&recoveryGraph.Completed(extractionSource+"/observe"),"family maintenance reopens lost extraction output while preserving observation");
    var missing=index.CaptureExtractionRevision(coordinated,0,false)!;
    await using(var owner=new ExtractionCoordinator(index))
        Check((await owner.ExtractAsync(missing)).State==ExtractionCommitState.Published && index.DocumentBody(coordinated).Contains("revision guarded"),"missing body reopens materialization despite a completed extraction receipt");
    var digital=index.CaptureExtractionRevision(pdfPath,1001,false)!;
    await using(var owner=new ExtractionCoordinator(index,noParser))
        Check((await owner.ExtractAsync(digital)).State==ExtractionCommitState.AlreadyCurrent,"existing digital PDF materialization recovers receipts without confusing OCR capability version");
    var stale=index.CaptureExtractionRevision(coordinated,0,false)!;
    using(var db=new SqliteConnection("Data Source="+indexDb))
    {db.Open();using var c=db.CreateCommand();c.CommandText="UPDATE files SET content_epoch=content_epoch+1 WHERE path=$p";c.Parameters.AddWithValue("$p",coordinated);c.ExecuteNonQuery();}
    await using(var owner=new ExtractionCoordinator(index))
        Check((await owner.ExtractAsync(stale)).State==ExtractionCommitState.RevisionChanged,"stale extraction cannot commit after replacement epoch advances");
    string image=Write("capability.png","synthetic image bytes");
    ContentReader.ConfigureMedia((path,ct)=>new("captured OCR","test-ocr",7,ExtractionCoverage.Complete,"",[new("image",0,12)]),_=>7);
    var snapshot=ContentReader.Capture();
    ContentReader.ConfigureMedia((path,ct)=>throw new Exception("new config must not enter old snapshot"),_=>999);
    Check(snapshot.Read(image).Text=="captured OCR" && snapshot.Version(image)==7,"reader captures capability configuration for its operation");
    ContentReader.ConfigureMedia(null,null);
    await CrossDomainIntegration.Run(root,index,Check);
    await PagingChecks.Run(root,Check);
    await ConcurrencyChecks.Run(root,Check);
    await LeftWhileReadChecks.Run(workspace,Check);
    await MalformedSourceChecks.Run(workspace,Check);
    await OversizedPdfChecks.Run(workspace,Check);
    await PriorityQueuePlanChecks.Run(workspace,Check);
    await RetainedAndBlockedAccountingChecks.Run(workspace,Check);
    // Unsupported extensions skip exclusive Read sharing open (avoids IOException on locked .xlsb/.vsdx).
    string lockedXlsb = Write("locked-workbook.xlsb", "binary-xlsb-placeholder");
    string lockedVsdx = Write("Diagrama_Posicionamiento.vsdx", "binary-vsdx-placeholder");
    string lockedMp4 = Write("video-no-media-reader.mp4", "synthetic-mp4-bytes");
    using (var holdXlsb = new FileStream(lockedXlsb, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
    using (var holdVsdx = new FileStream(lockedVsdx, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
    using (var holdMp4 = new FileStream(lockedMp4, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
    {
        await index.UpdatePathsAsync([lockedXlsb, lockedVsdx, lockedMp4], [root]);
        ContentReader.ConfigureMedia(null, null);
        await using var owner = new ExtractionCoordinator(index, ContentReader.Capture());
        foreach (string p in new[] { lockedXlsb, lockedVsdx, lockedMp4 })
        {
            var rev = index.CaptureExtractionRevision(p, 0, false)!;
            var res = await owner.ExtractAsync(rev);
            Check(res.State == ExtractionCommitState.Published, $"locked unsupported/unconfigured extension {Path.GetFileName(p)} publishes metadata without IOException");
        }
    }
    // Same-revision hash mismatch inside ExtractionCoordinator rebases CAS onto replacement revision without self-invalidation.
    string rebasePath = Write("rebased-proof.txt", "alpha replacement proof v1");
    await index.UpdatePathsAsync([rebasePath], [root]);
    {
        var rev0 = index.CaptureExtractionRevision(rebasePath, 0, false)!;
        using (var db = new SqliteConnection("Data Source=" + indexDb))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "INSERT OR IGNORE INTO catalog_content VALUES('STALE-PROOF','local-user','SHA-256','0000',24); INSERT OR IGNORE INTO catalog_revision_content VALUES($r,'STALE-PROOF');";
            cmd.Parameters.AddWithValue("$r", rev0.RevisionId);
            cmd.ExecuteNonQuery();
        }
        await using var owner = new ExtractionCoordinator(index, ContentReader.Capture());
        var res = await owner.ExtractAsync(rev0);
        var after = index.Documents().Single(d => d.Path == rebasePath);
        Check(res.State == ExtractionCommitState.Published && after.RevisionEpoch == rev0.Document.RevisionEpoch + 1 && index.DocumentBody(rebasePath) == "alpha replacement proof v1" && index.VerifiedContent(after, "local-user") is not ("STALE-PROOF" or null),
            "ExtractionCoordinator rebases CAS cleanly when precomputed/open verification detects verified_changed");
    }
    // Single-pass Loop Fusion commits exact SHA-256 content proof during extraction read (UTF-8, Windows-1252 rewind, and truncated Partial fallback).
    System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
    string fusedUtf8 = Write("loop-fusion-utf8.txt", "single pass loop fusion sha256 verification");
    string fusedWin1252 = Path.Combine(root, "loop-fusion-1252.txt");
    File.WriteAllBytes(fusedWin1252, System.Text.Encoding.GetEncoding(1252).GetBytes("café con bucle fusionado\n"));
    string fusedLarge = Write("loop-fusion-large.txt", new string('x', ContentReader.MaxTextChars + 2048));
    await index.UpdatePathsAsync([fusedUtf8, fusedWin1252, fusedLarge], [root]);
    await using (var owner = new ExtractionCoordinator(index))
    {
        foreach (string p in new[] { fusedUtf8, fusedWin1252, fusedLarge })
        {
            var rev = index.CaptureExtractionRevision(p, 0, false)!;
            var res = await owner.ExtractAsync(rev);
            var doc = index.Documents().Single(d => d.Path == p);
            string? expectedProof = null;
            using (var raw = File.OpenRead(p))
            {
                string fileSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw));
                using var ms = new MemoryStream();
                using (var bw = new BinaryWriter(ms, System.Text.Encoding.UTF8, true))
                {
                    bw.Write("scout.content.v1"); bw.Write("local-user"); bw.Write("SHA-256"); bw.Write(fileSha); bw.Write(new FileInfo(p).Length);
                }
                expectedProof = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(ms.ToArray()));
            }
            Check(res.State == ExtractionCommitState.Published && index.VerifiedContent(doc, "local-user") == expectedProof,
                $"Loop Fusion commits exact SHA-256 content proof for {Path.GetFileName(p)}");
        }
    }

    // Legacy dead_letter unsupported formats recover cleanly via metadata verification without stream I/O, while supported dead_letter files remain blocked.
    string legacyVsdx = Write("legacy-deadletter.vsdx", "binary visio fixture");
    string legacyDocx = Write("legacy-deadletter.docx", "supported docx fixture");
    await index.UpdatePathsAsync([legacyVsdx, legacyDocx], [root]);
    await using (var owner = new ExtractionCoordinator(index, ContentReader.Capture()))
    {
        var initVsdx = index.CaptureExtractionRevision(legacyVsdx, 0, false)!;
        var initDocx = index.CaptureExtractionRevision(legacyDocx, 0, false)!;
        await owner.ExtractAsync(initVsdx);
        await owner.ExtractAsync(initDocx);
        using (var db = new SqliteConnection("Data Source=" + index.DatabasePath))
        {
            db.Open();
            foreach (string p in new[] { legacyVsdx, legacyDocx })
            {
                using var cmd = db.CreateCommand();
                cmd.CommandText = "DELETE FROM catalog_extraction WHERE path=$p; UPDATE files SET body_stamp=0, body='', body_has_text=0 WHERE path=$p;";
                cmd.Parameters.AddWithValue("$p", p);
                cmd.ExecuteNonQuery();
            }
        }
        using (var wdb = new SqliteConnection("Data Source=" + index.WorkGraphPath))
        {
            wdb.Open();
            foreach (string p in new[] { legacyVsdx, legacyDocx })
            {
                using var cmd = wdb.CreateCommand();
                cmd.CommandText = """
                    UPDATE work_node SET state='dead_letter', attempts=8, error='extraction-failed:IOException'
                    WHERE stage='extract' AND source IN (SELECT source FROM work_source WHERE path=$p);
                    UPDATE work_node SET state='ready'
                    WHERE stage='publish' AND source IN (SELECT source FROM work_source WHERE path=$p);
                    """;
                cmd.Parameters.AddWithValue("$p", p);
                cmd.ExecuteNonQuery();
            }
        }
        var revVsdx = index.CaptureExtractionRevision(legacyVsdx, 0, false)!;
        var revDocx = index.CaptureExtractionRevision(legacyDocx, 0, false)!;
        using (var exclusiveLock = new FileStream(legacyVsdx, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var recovered = await owner.ExtractAsync(revVsdx);
            var blockedDocx = await owner.ExtractAsync(revDocx);
            using var wdb = new SqliteConnection("Data Source=" + index.WorkGraphPath);
            wdb.Open();
            string docxState;
            using (var q = wdb.CreateCommand())
            {
                q.CommandText = "SELECT state FROM work_node WHERE stage='extract' AND source IN (SELECT source FROM work_source WHERE path=$p)";
                q.Parameters.AddWithValue("$p", legacyDocx);
                docxState = (string)q.ExecuteScalar()!;
            }
            string? vsdxState;
            using (var q = wdb.CreateCommand())
            {
                q.CommandText = "SELECT state FROM work_node WHERE stage='publish' AND source IN (SELECT source FROM work_source WHERE path=$p)";
                q.Parameters.AddWithValue("$p", legacyVsdx);
                vsdxState = q.ExecuteScalar() as string;
            }
            Check(recovered.State == ExtractionCommitState.Published && vsdxState == "completed",
                "ExtractionCoordinator re-arms legacy dead_letter on unsupported format (.vsdx) and publishes without opening stream");
            Check(blockedDocx.State == ExtractionCommitState.Deferred && docxState == "dead_letter",
                "ExtractionCoordinator preserves existing dead_letter isolation for supported formats (.docx)");
        }
    }
    Console.WriteLine($"{checks}/{checks} checks passed (synthetic corpus; no real-world relevance claim)");
}
finally
{
    SqliteConnection.ClearAllPools();
    string resolved = Path.GetFullPath(workspace), parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
    if (Path.GetDirectoryName(resolved) == parent && Path.GetFileName(resolved).StartsWith("Scout-Extraction-Checks-", StringComparison.Ordinal)) Directory.Delete(resolved, true);
}

sealed class InlineProgress(Action<IndexProgress> action) : IProgress<IndexProgress>
{
    public void Report(IndexProgress value) => action(value);
}
