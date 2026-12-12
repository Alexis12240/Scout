using System.Drawing;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Scout;
using Scout.Core;
using Microsoft.Data.Sqlite;

var workerExit = MediaOcrWorker.TryRun(args);
if (workerExit.HasValue) return workerExit.Value;

if(args is ["--verify-reopened",var reopenedDb,var reopenedQuery,var expectedPath,var evidenceKind])
{
    var hit=new IndexStore(reopenedDb,true).SearchContent(reopenedQuery).SingleOrDefault(h=>h.Path==expectedPath);
    bool ok=evidenceKind switch {"image"=>hit?.Media?.Region is not null,"pdf"=>hit?.Media?.Page==1,"speech"=>hit?.Media?.StartSeconds is not null,_=>false};
    Console.WriteLine(ok?"PASS separate process persisted "+evidenceKind:"FAIL separate process "+evidenceKind);return ok?0:1;
}
async Task VerifyInNewProcess(string db,string query,string path,string kind)
{
    var start=new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,WindowStyle=System.Diagnostics.ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true};
    foreach(var value in new[]{"--verify-reopened",db,query,path,kind})start.ArgumentList.Add(value);
    using var child=System.Diagnostics.Process.Start(start)!;var output=child.StandardOutput.ReadToEndAsync();var error=child.StandardError.ReadToEndAsync();
    await child.WaitForExitAsync();Console.Write(await output);if(child.ExitCode!=0)throw new Exception("Reopened retrieval failed: "+await error);
}
int checks = 0;
void Check(bool condition, string message) { if (!condition) throw new Exception(message); checks++; }
var transcript = MediaTranscript.ParseWhisperJson("""{"transcription":[{"offsets":{"from":100,"to":1250},"text":" Documento científico "},{"offsets":{"from":1300,"to":2000},"text":"SCOUT 123"}]}""", 60);
Check(transcript.Text == "Documento científico\nSCOUT 123\n", "ASR text normalized");
Check(transcript.Evidence.Count == 2 && transcript.Evidence[0].StartSeconds == .1 && transcript.Evidence[1].EndSeconds == 2, "ASR timestamps mapped to source");
bool rejected = false;
try { MediaTranscript.ParseWhisperJson("""{"transcription":[{"offsets":{"from":900,"to":100},"text":"wrong"}]}""", 60); }
catch (InvalidDataException) { rejected = true; }
Check(rejected, "reversed timestamps rejected");
// whisper.cpp decodes in 30 s frames and routinely closes the last segment past the
// end of a shorter window (31.84 s for a 30 s window on a real video). Rejecting that
// discarded the whole video's transcript; the evidence is clamped to the window and a
// segment that only starts after the audio ends carries no audio and is dropped.
var overshoot = MediaTranscript.ParseWhisperJson("""{"transcription":[{"offsets":{"from":25840,"to":29840},"text":"dentro"},{"offsets":{"from":29840,"to":31840},"text":"cola"},{"offsets":{"from":30500,"to":32000},"text":"después"}]}""", 30);
Check(overshoot.Text == "dentro\ncola\n" && overshoot.Evidence.Count == 2 && overshoot.Evidence[1].EndSeconds == 30
    && overshoot.Evidence.All(e => e.EndSeconds <= 30), "ASR segments past the window end are clamped to it, never pointing outside the audio");
rejected = false;
try { MediaTranscript.ParseWhisperJson("""{"transcription":[{"offsets":{"from":2000,"to":3000},"text":"b"},{"offsets":{"from":1000,"to":1500},"text":"a"}]}""", 60); }
catch (InvalidDataException) { rejected = true; }
Check(rejected, "nonmonotonic timestamps rejected");
var limited = MediaTranscript.ParseWhisperJson("""{"transcription":[{"offsets":{"from":0,"to":1000},"text":"AB😀C"}]}""", 60, 4);
Check(limited.Text == "AB\n", "text quota preserves surrogate pairs");
// OCR language per page: each recognizer's reading is scored against its own language.
// The English recognizer reading Spanish drops accents and finds no English common words.
string spanishAsEnglish = "El sistema de deteccion de incendios utiliza sensores que miden la temperatura y el humo en tiempo real para activar la alarma del edificio";
string spanishAsSpanish = "El sistema de detección de incendios utiliza sensores que miden la temperatura y el humo en tiempo real para activar la alarma del edificio";
string englishAsEnglish = "The controller uses a fuzzy gain scheduling approach to adjust the gains of the vehicle when the payload changes during the flight";
string englishAsSpanish = "The controller uses a fuzzy gain scheduling approach to adjust the gains of the vehicle when the payload changes during the flight";
Check(OcrLanguageChoice.Best([("en-US", spanishAsEnglish), ("es-MX", spanishAsSpanish)]) == 1, "a Spanish page keeps the Spanish recognizer's reading");
Check(OcrLanguageChoice.Best([("es-MX", englishAsSpanish), ("en-US", englishAsEnglish)]) == 1, "an English page keeps the English recognizer's reading");
Check(!OcrLanguageChoice.Settled(spanishAsEnglish, "en-US") && OcrLanguageChoice.Settled(spanishAsSpanish, "es-MX") && OcrLanguageChoice.Settled(englishAsEnglish, "en-US"),
    "a recognizer reading its own language settles the page; one reading another language asks for the others");
Check(OcrLanguageChoice.Settled("SCOUT 123", "en-US") && OcrLanguageChoice.Best([("en-US", "SCOUT 123"), ("es-MX", "SCOUT 123")]) == 0,
    "too few words to tell languages apart keep the preferred recognizer");
Check(MediaFormats.IsImage("IMG_4516.HEIC") && MediaFormats.IsImage("viaje.heif") && MediaFormats.IsImage("descarga.webp"),
    "phone and web photo formats (HEIC, HEIF, WebP) are images to analyse");
var options = new MediaOptions();
Check(options.Version("image.png") == 0 && !options.AllowExternalProcesses, "capabilities default opt-in");
options.OcrEnabled = true;
int version = options.Version("image.png"); options.MaxPages = 10;
Check(options.Version("image.png") != version, "coverage change changes extraction version");
Check(JsonSerializer.Deserialize<MediaOptions>(JsonSerializer.Serialize(options))!.OcrEnabled, "settings round trip");
string directory = Path.Combine(Path.GetTempPath(), "Scout-media-checks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);
try
{
    await ModelChecks.RunAsync(directory, Check);
    // HEIC/HEIF decode through FFmpeg; the PNG size comes from its IHDR, never from a decoder.
    Check(HeifImage.IsHeif("IMG_4516.HEIC") && HeifImage.IsHeif("x.heif") && !HeifImage.IsHeif("x.jpg"), "HEIC and HEIF are routed to the FFmpeg decoder");
    string pngProbe = Path.Combine(directory, "probe.png");
    using (var bitmap = new Bitmap(37, 19)) bitmap.Save(pngProbe, ImageFormat.Png);
    File.WriteAllText(Path.Combine(directory, "not.png"), "not a png at all, padded to 24 bytes");
    Check(HeifImage.Size(pngProbe) == (37, 19) && HeifImage.Size(Path.Combine(directory, "not.png")) is null, "decoded size is read from the PNG header and anything else is rejected");
    string artifactPath = Path.Combine(directory, "synthetic.artifact");
    await File.WriteAllTextAsync(artifactPath, "explicit local artifact");
    var artifact = new MediaArtifact { Path = artifactPath, Sha256 = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(artifactPath))), License = "synthetic-test-only", Build = "fixture-v1" };
    Check(await artifact.VerifyAsync(default), "explicit artifact pin accepted");
    await File.AppendAllTextAsync(artifactPath, " changed");
    Check(!await artifact.VerifyAsync(default), "tampered artifact rejected");
    var skipped = await MediaLocalAsr.ExtractAsync(Path.Combine(directory, "audio.wav"), options, default);
    Check(skipped.Coverage == ExtractionCoverage.Skipped && skipped.Reason == "asr_disabled", "ASR disabled does not launch process");
    var missingAsr=new MediaOptions{AsrEnabled=true};
    var missing=await MediaLocalAsr.ExtractAsync(Path.Combine(directory,"audio.wav"),missingAsr,default);
    Check(missing.Reason=="asr_engine_not_configured","Enabled ASR without engines reports unavailable, not disabled");
    var independent=SpeechTools.ResolveLexical(new MediaOptions{AsrEnabled=true,TimelineManagedAsr=true},directory,"");
    Check(!independent.TimelineManagedAsr,"Literal transcription never waits for semantic timeline jobs");

    // Literal speech extraction GPU Vulkan selection + fallback safety (Whisper large v3 turbo on GPU).
    {
        var speechStore = new ModelStore(Path.Combine(directory, "speech-gpu-models"));
        var turbo = ModelCatalog.Find("whisper-large-v3-turbo-q5_0")!;
        var bundledBase = ModelCatalog.Find("whisper-base")!;
        Directory.CreateDirectory(speechStore.Directory);
        using (var f = File.Create(speechStore.PathOf(turbo))) f.SetLength(turbo.Bytes);
        var turboInfo = new FileInfo(speechStore.PathOf(turbo));
        File.WriteAllText(speechStore.PathOf(turbo) + ".sha256", $"{turbo.Sha256} {turboInfo.Length} {turboInfo.LastWriteTimeUtc.Ticks}");

        string fakeHash = new string('a', 64);
        MediaOptions MakeSpeechOptions(bool withVulkan) => new()
        {
            AsrEnabled = true,
            AllowExternalProcesses = true,
            Ffmpeg = new() { Path = Path.Combine(directory, "ffmpeg.exe"), Sha256 = fakeHash, Build = "test", License = "LGPL" },
            Whisper = new() { Path = Path.Combine(directory, "whisper-cli.exe"), Sha256 = fakeHash, Build = "test", License = "MIT" },
            WhisperModel = new() { Path = Path.Combine(directory, "ggml-base.bin"), Sha256 = bundledBase.Sha256, Build = "bundled", License = "MIT" },
            WhisperDependencies = withVulkan ? new Dictionary<string, string> { ["ggml-vulkan.dll"] = fakeHash } : new Dictionary<string, string>()
        };

        SpeechVulkanDevice[] dualGpu =
        [
            new("Vulkan0", "AMD Radeon(TM) Graphics", Integrated: true),
            new("Vulkan1", "NVIDIA GeForce RTX 3060 Laptop GPU", Integrated: false)
        ];

        var acGpu = SpeechTools.ConfigureLexical(MakeSpeechOptions(withVulkan: true), directory, "", ModelCatalog.Automatic, engineDevice: null, speechStore, discoveredDevices: dualGpu, nativeDevicePreference: NativeDevices.Auto, onBattery: false);
        Check(acGpu.AsrDevice == "Vulkan1"
            && acGpu.WhisperModel.Path == speechStore.PathOf(turbo)
            && acGpu.WhisperModel.Sha256 == turbo.Sha256
            && WhisperWindowSession.DecoderArguments(acGpu).Take(2).SequenceEqual(["-dev", "1"]),
            "Literal speech extraction selects RTX Vulkan GPU and Whisper large v3 turbo when installed");

        var fromActiveEngine = SpeechTools.ConfigureLexical(MakeSpeechOptions(withVulkan: true), directory, "", ModelCatalog.Automatic, engineDevice: "Vulkan1", speechStore);
        Check(fromActiveEngine.AsrDevice == "Vulkan1" && fromActiveEngine.WhisperModel.Sha256 == turbo.Sha256,
            "Literal speech extraction follows active semantic engine Vulkan GPU device");

        var fromActiveCudaEngine = SpeechTools.ConfigureLexical(MakeSpeechOptions(withVulkan: true), directory, "", ModelCatalog.Automatic, engineDevice: "CUDA0", speechStore, discoveredDevices: dualGpu, nativeDevicePreference: NativeDevices.Auto, onBattery: false);
        Check(fromActiveCudaEngine.AsrDevice == "Vulkan1" && fromActiveCudaEngine.WhisperModel.Sha256 == turbo.Sha256,
            "Literal speech extraction pairs CUDA semantic engine with enumerated Vulkan GPU and Whisper large v3 turbo");

        var batteryFallback = SpeechTools.ConfigureLexical(MakeSpeechOptions(withVulkan: true), directory, "", ModelCatalog.Automatic, engineDevice: null, speechStore, discoveredDevices: dualGpu, nativeDevicePreference: NativeDevices.Auto, onBattery: true);
        Check(batteryFallback.AsrDevice == "" && batteryFallback.WhisperModel.Sha256 == bundledBase.Sha256,
            "Literal speech extraction respects conservative battery policy and falls back to CPU model");

        var cpuPrefFallback = SpeechTools.ConfigureLexical(MakeSpeechOptions(withVulkan: true), directory, "", ModelCatalog.Automatic, engineDevice: null, speechStore, discoveredDevices: dualGpu, nativeDevicePreference: NativeDevices.Cpu, onBattery: false);
        Check(cpuPrefFallback.AsrDevice == "" && cpuPrefFallback.WhisperModel.Sha256 == bundledBase.Sha256,
            "Literal speech extraction respects explicit CPU preference");

        var noVulkanDllFallback = SpeechTools.ConfigureLexical(MakeSpeechOptions(withVulkan: false), directory, "", ModelCatalog.Automatic, engineDevice: "Vulkan1", speechStore, discoveredDevices: dualGpu, nativeDevicePreference: NativeDevices.Auto, onBattery: false);
        Check(noVulkanDllFallback.AsrDevice == "" && noVulkanDllFallback.WhisperModel.Sha256 == bundledBase.Sha256,
            "Without ggml-vulkan.dll literal speech extraction safely stays on CPU");

        var emptyDevicesFallback = SpeechTools.ConfigureLexical(MakeSpeechOptions(withVulkan: true), directory, "", ModelCatalog.Automatic, engineDevice: null, speechStore, discoveredDevices: [], nativeDevicePreference: NativeDevices.Auto, onBattery: false);
        Check(emptyDevicesFallback.AsrDevice == "" && emptyDevicesFallback.WhisperModel.Sha256 == bundledBase.Sha256,
            "With no enumerated Vulkan GPUs literal speech extraction safely falls back to CPU");

        var resolvedMedia = MakeSpeechOptions(withVulkan: true);
        Check(SpeechTools.ResolveAsrDevice(resolvedMedia, engineDevice: "CUDA0", dualGpu, NativeDevices.Auto, onBattery: false) == "Vulkan1"
            && SpeechTools.ResolveAsrDevice(resolvedMedia, engineDevice: "CUDA0", dualGpu, NativeDevices.Auto, onBattery: true) == ""
            && SpeechTools.ResolveAsrDevice(resolvedMedia, engineDevice: "CUDA0", dualGpu, NativeDevices.Nvidia, onBattery: true) == "Vulkan1"
            && SpeechTools.ResolveAsrDevice(resolvedMedia, engineDevice: null, dualGpu, NativeDevices.Auto, onBattery: false) == "Vulkan1"
            && SpeechTools.ResolveAsrDevice(MakeSpeechOptions(withVulkan: false), engineDevice: null, dualGpu, NativeDevices.Auto, onBattery: false) == "",
            "ResolveAsrDevice pairs resolved Vulkan runtime with idle/CUDA engine and respects battery/preference policy");
    }

    // Orphan PDF/media pruning in MultimodalStore + MediaWorkPlanner (restores PDF/media progress to 100%).
    {
        string pruneDir = Path.Combine(directory, "orphan-media-prune");
        string lib = Path.Combine(pruneDir, "library");
        Directory.CreateDirectory(lib);
        string keepPdf = Path.Combine(lib, "keep.pdf");
        string orphanPdf = Path.Combine(lib, "orphan.pdf");
        string orphanMp4 = Path.Combine(lib, "orphan.mp4");
        File.WriteAllText(keepPdf, "%PDF-1.4\nkeep");
        File.WriteAllText(orphanPdf, "%PDF-1.4\norphan");
        File.WriteAllText(orphanMp4, "fake-video");

        var pruneStore = new IndexStore(Path.Combine(pruneDir, "index.sqlite"));
        pruneStore.ConfigureAccess([lib]);
        await pruneStore.IndexMetadataAsync([lib], null, default);
        var mediaDocs = pruneStore.MediaDocuments().ToDictionary(d => d.Path, StringComparer.OrdinalIgnoreCase);
        var keepDoc = mediaDocs[keepPdf];
        var orphanPdfDoc = mediaDocs[orphanPdf];
        var orphanMp4Doc = mediaDocs[orphanMp4];

        string sidecarPath = Path.Combine(pruneDir, "semantic-multimodal.sqlite");
        var sidecar = new MultimodalStore(sidecarPath);
        const string mediaProfile = "prune-test-profile";
        const string pdfProc = "pdf-proc-v1";
        const string tlProc = "tl-proc-v1";
        var unitVec = new float[256];
        unitVec[0] = 1f;
        sidecar.Cache("preserved-cache-key", mediaProfile, unitVec);

        // Publish keep.pdf (2/2 complete), orphan.pdf (1/5 partial with pending OCR), and orphan.mp4 (10/60 timeline).
        var keepProof = sidecar.PrepareSourceProof(keepDoc, default);
        var orphanPdfProof = sidecar.PrepareSourceProof(orphanPdfDoc, default);
        var orphanMp4Proof = sidecar.PrepareSourceProof(orphanMp4Doc, default);
        var keepState = new MediaDocumentState(keepDoc.Path, keepDoc.Title, keepDoc.Root, keepDoc.Stamp, keepDoc.Bytes, mediaProfile, "complete", "ok", keepDoc.RevisionEpoch);
        sidecar.PublishPdfPage(keepState, 1, 2, [new("k1", "pdf_visual", 1, null, null, unitVec)], () => true, pdfProc, keepProof);
        sidecar.PublishPdfPage(keepState, 2, 2, [new("k2", "pdf_visual", 2, null, null, unitVec)], () => true, pdfProc, keepProof);

        var orphanPdfState = new MediaDocumentState(orphanPdfDoc.Path, orphanPdfDoc.Title, orphanPdfDoc.Root, orphanPdfDoc.Stamp, orphanPdfDoc.Bytes, mediaProfile, "partial", "partial", orphanPdfDoc.RevisionEpoch);
        sidecar.PublishPdfPage(orphanPdfState, 1, 5, [new("o1", "pdf_visual", 1, null, null, unitVec)], () => true, pdfProc, orphanPdfProof, ocrPending: "ocr_retry");

        var orphanMp4State = new MediaDocumentState(orphanMp4Doc.Path, orphanMp4Doc.Title, orphanMp4Doc.Root, orphanMp4Doc.Stamp, orphanMp4Doc.Bytes, mediaProfile, "partial", "partial", orphanMp4Doc.RevisionEpoch);
        sidecar.PublishTimeline(orphanMp4State, 0, 10, 60, [new("v1", "audio_native", null, 0, 10, unitVec)], () => true, tlProc, orphanMp4Proof);

        Check(sidecar.PdfState(mediaProfile, pdfProc) == (3, 7, 1) && sidecar.TimelineState(mediaProfile) == (10, 60, 1),
            "before pruning, orphan PDF and video keep PdfState/TimelineState incomplete");

        // Remove orphans from disk and catalog.
        File.Delete(orphanPdf);
        File.Delete(orphanMp4);
        await pruneStore.IndexMetadataAsync([lib], null, default);

        // Test bounded cursor-resumable PruneAbsentPaths (limit=1, maxDelete=1 across pages).
        int totalPruned = 0;
        bool reachedEnd = false;
        for (int iter = 0; iter < 10; iter++)
        {
            var step = sidecar.PruneAbsentPaths(paths =>
            {
                var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var d in pruneStore.MediaDocuments()) present.Add(d.Path);
                return paths.Where(present.Contains).ToHashSet(StringComparer.OrdinalIgnoreCase);
            }, limit: 1, maxDelete: 1);
            totalPruned += step.Pruned;
            if (step.Complete) { reachedEnd = true; break; }
        }
        Check(reachedEnd && totalPruned == 2
            && sidecar.PdfState(mediaProfile, pdfProc) == (2, 2, 0)
            && sidecar.TimelineState(mediaProfile) == (0, 0, 0)
            && sidecar.Cached("preserved-cache-key", mediaProfile) is not null,
            "PruneAbsentPaths boundedly removes orphan PDF/video across all tables and restores PdfState to 100% while preserving media_cache");

        using (var db = new SqliteConnection("Data Source=" + sidecarPath + ";Pooling=False"))
        {
            db.Open();
            long CountOrphans(string table)
            {
                using var cmd = db.CreateCommand();
                cmd.CommandText = $"SELECT count(*) FROM {table} WHERE path IN ($a, $b)";
                cmd.Parameters.AddWithValue("$a", orphanPdf);
                cmd.Parameters.AddWithValue("$b", orphanMp4);
                return Convert.ToInt64(cmd.ExecuteScalar());
            }
            string[] tables = ["media_documents", "pdf_progress", "media_timeline", "media_units", "pdf_ocr_pending", "derived_revision", "derived_source_proof"];
            Check(tables.All(t => CountOrphans(t) == 0),
                "PruneAbsentPaths cleans every path-keyed multimodal table for absent files");
        }

        // Verify MediaWorkPlanner.PrepareAsync also triggers sidecar.PruneAbsentPaths automatically.
        var orphanPdfState2 = new MediaDocumentState(orphanPdf, "orphan.pdf", lib, 123, 456, mediaProfile, "partial", "partial", 0);
        sidecar.PublishPdfPage(orphanPdfState2, 1, 4, [new("o2", "pdf_visual", 1, null, null, unitVec)], () => true, pdfProc);
        Check(sidecar.PdfState(mediaProfile, pdfProc) == (3, 6, 1), "re-seeded orphan PDF drops PdfState below 100%");
        using var mediaJobs = new SemanticJobStore(Path.Combine(pruneDir, "jobs.sqlite"));
        var mediaGraph = new DurableWorkGraph(pruneStore.WorkGraphPath);
        var mediaDispatcher = new DurableWorkDispatcher(mediaGraph);
        var mediaPlanner = new MediaWorkPlanner(pruneStore, mediaJobs, sidecar, mediaGraph, sidecarPath);
        await mediaPlanner.PrepareAsync(new MediaPlanDefinition("text-prof", mediaProfile, new MediaOptions(), 0, documentsOnly: false), mediaDispatcher);
        Check(sidecar.PdfState(mediaProfile, pdfProc) == (2, 2, 0),
            "MediaWorkPlanner.PrepareAsync prunes absent orphan PDFs from MultimodalStore alongside graph retirement");
    }
    string image = Path.Combine(directory, "ocr.png");
    byte[] jpeg;
    using (var bitmap = new Bitmap(1800, 250))
    {
        using var graphics = Graphics.FromImage(bitmap); graphics.Clear(Color.White);
        using var font = new Font("Arial", 55, FontStyle.Bold);
        graphics.DrawString("SCOUT LOCAL OCR 12345", font, Brushes.Black, 40, 70);
        bitmap.Save(image, ImageFormat.Png);
        using var memory = new MemoryStream(); bitmap.Save(memory, ImageFormat.Jpeg); jpeg = memory.ToArray();
    }
    void ConfigureReader()
    {
        if (args.Contains("--unsafe-native-repro"))
        {
            var media = new MediaContentReader(options);
            ContentReader.MediaReader = media.ReadDetailed; ContentReader.MediaVersion = media.Version;
        }
        else
        {
            var media = new MediaOcrWorker(options);
            ContentReader.MediaReader = media.ReadDetailed; ContentReader.MediaVersion = media.Version;
        }
    }
    ConfigureReader();
    var recognized = ContentReader.ReadDetailed(image);
    Console.WriteLine("Installed OCR languages: " + string.Join(", ", MediaContentReader.InstalledOcrLanguages));
    if (MediaContentReader.InstalledOcrLanguages.Length > 0)
    {
        Check(recognized.Text.Contains("SCOUT", StringComparison.OrdinalIgnoreCase), "native OCR recognizes synthetic image");
        Check(recognized.Media is { Count: > 0 } && recognized.Media.All(e => e.Region is { BitmapWidth: > 0 } && e.Confidence is null), "OCR has truthful bbox and no invented confidence");
        Check(recognized.BodyVersion == options.Version(image), "OCR publication version matches pending filter");
        string pdf = Path.Combine(directory, "scanned.pdf"); File.WriteAllBytes(pdf, ImagePdf(jpeg));
        var scanned = ContentReader.ReadDetailed(pdf);
        Check(scanned.Text.Contains("SCOUT", StringComparison.OrdinalIgnoreCase) && scanned.Media!.All(e => e.Page == 1), "scanned PDF uses page-bound OCR fallback");
        if (!args.Contains("--skip-index"))
        {
        string corpus = Path.Combine(directory, "corpus"); Directory.CreateDirectory(corpus);
        string indexedImage = Path.Combine(corpus, "scan.png"); File.Copy(image, indexedImage);
        string indexedPdf=Path.Combine(corpus,"scan.pdf");File.Copy(pdf,indexedPdf);
        string database = Path.Combine(directory, "index.sqlite");
        var index = new IndexStore(database);
        await index.IndexMetadataAsync([corpus], null, default);
        while (await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256) > 0) { }
        Check(index.SearchContent("SCOUT").Any(hit => hit.Path == indexedImage), "OCR reaches production FTS search");
        await VerifyInNewProcess(database,"SCOUT",indexedImage,"image");await VerifyInNewProcess(database,"SCOUT",indexedPdf,"pdf");
        var reopened=new IndexStore(database);
        Check(reopened.SearchContent("SCOUT").Any(hit=>hit.Path==indexedImage&&hit.Media?.Region is not null),"Reopened index retrieves image OCR with region");
        Check(reopened.SearchContent("SCOUT").Any(hit=>hit.Path==indexedPdf&&hit.Media?.Page==1),"Reopened index retrieves scanned PDF OCR with page");
        using var connection = new SqliteConnection("Data Source=" + database); connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = "SELECT media_json FROM catalog_extraction WHERE path=$path"; command.Parameters.AddWithValue("$path", indexedImage);
        Check((command.ExecuteScalar()?.ToString() ?? "").Contains("ocr"), "bbox evidence persisted with extraction");
        int prior = ContentReader.CurrentVersion(indexedImage); options.OcrLanguage = "en-US"; ConfigureReader();
        Check(ContentReader.CurrentVersion(indexedImage) != prior, "profile revision changes without changing file");
        await index.IndexMetadataAsync([corpus], null, default);
        while (await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30), 256) > 0) { }
        command.CommandText = "SELECT body_version FROM files WHERE path=$path";
        Check(Convert.ToInt32(command.ExecuteScalar()) == ContentReader.CurrentVersion(indexedImage), "media revision repaired without file edit");
        }
    }
    else Check(recognized.Reason == "ocr_language_not_installed", "missing language reported explicitly");
    if (args.Contains("--repeat-ocr")) { options.OcrLanguage = "en-US"; ConfigureReader(); for (int i = 0; i < 3; i++) ContentReader.ReadDetailed(image); }
    int speechArg=Array.IndexOf(args,"--speech-runtime");
    if(speechArg>=0)
    {
        string appBase=Path.GetFullPath(args[speechArg+1]),sourceWave=Path.GetFullPath(args[speechArg+2]);
        var speech=SpeechTools.ResolveLexical(new MediaOptions{AsrEnabled=true,TimelineManagedAsr=true,AsrLanguage="en"},appBase,"");
        Check(speech.AllowExternalProcesses&&speech.Whisper.IsConfigured&&!speech.TimelineManagedAsr,"Installed speech manifest resolves without loading a semantic model");
        string corpus=Path.Combine(directory,"speech");Directory.CreateDirectory(corpus);string wave=Path.Combine(corpus,"voice.wav");File.Copy(sourceWave,wave);
        var reader=new MediaOcrWorker(speech);ContentReader.ConfigureMedia(reader.ReadDetailed,reader.Version);
        string db=Path.Combine(directory,"speech.sqlite");var index=new IndexStore(db);await index.IndexMetadataAsync([corpus],null,default);while(await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
        await VerifyInNewProcess(db,"purple telescope",wave,"speech");
        var hits=new IndexStore(db).SearchContent("purple telescope");
        Check(hits.Any(hit=>hit.Path==wave&&hit.Media?.StartSeconds is not null),"Real local speech is searchable with timestamp after reopening the index");
        Console.WriteLine("PASS real speech extraction + persisted retrieval: purple telescope");
    }
    options.MaxPixels = 1024; ConfigureReader();
    Check(ContentReader.ReadDetailed(image).Coverage == ExtractionCoverage.Skipped, "pixel bomb rejected before decoding");
    Console.WriteLine($"PASS {checks} checks; only synthetic files used; "+(speechArg>=0?"verified local FFmpeg/whisper executed.":"no speech engines executed."));
}
finally
{
    ContentReader.MediaReader = null; ContentReader.MediaVersion = null;
    Console.WriteLine("Synthetic fixture: " + directory);
}
return 0;

static byte[] ImagePdf(byte[] jpeg)
{
    using var result = new MemoryStream();
    void Write(string text) => result.Write(Encoding.ASCII.GetBytes(text));
    Write("%PDF-1.4\n"); var offsets = new List<long> { 0 };
    void Obj(int id, string body) { offsets.Add(result.Position); Write($"{id} 0 obj\n{body}\nendobj\n"); }
    Obj(1, "<< /Type /Catalog /Pages 2 0 R >>");
    Obj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
    Obj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 900 125] /Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >>");
    offsets.Add(result.Position); Write($"4 0 obj\n<< /Type /XObject /Subtype /Image /Width 1800 /Height 250 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n");
    result.Write(jpeg); Write("\nendstream\nendobj\n");
    string content = "q 900 0 0 125 0 0 cm /Im0 Do Q";
    Obj(5, $"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
    long xref = result.Position; Write("xref\n0 6\n0000000000 65535 f \n");
    foreach (long offset in offsets.Skip(1)) Write(offset.ToString("D10") + " 00000 n \n");
    Write($"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    return result.ToArray();
}
