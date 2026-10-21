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

int checks = 0;
void Check(bool condition, string message) { if (!condition) throw new Exception(message); checks++; }
var transcript = MediaTranscript.ParseWhisperJson("""{"transcription":[{"offsets":{"from":100,"to":1250},"text":" Documento científico "},{"offsets":{"from":1300,"to":2000},"text":"SCOUT 123"}]}""", 60);
Check(transcript.Text == "Documento científico\nSCOUT 123\n", "ASR text normalized");
Check(transcript.Evidence.Count == 2 && transcript.Evidence[0].StartSeconds == .1 && transcript.Evidence[1].EndSeconds == 2, "ASR timestamps mapped to source");
bool rejected = false;
try { MediaTranscript.ParseWhisperJson("""{"transcription":[{"offsets":{"from":900,"to":100},"text":"wrong"}]}""", 60); }
catch (InvalidDataException) { rejected = true; }
Check(rejected, "reversed timestamps rejected");
rejected = false;
try { MediaTranscript.ParseWhisperJson("""{"transcription":[{"offsets":{"from":0,"to":65000},"text":"outside"}]}""", 60); }
catch (InvalidDataException) { rejected = true; }
Check(rejected, "out of coverage timestamps rejected");
var limited = MediaTranscript.ParseWhisperJson("""{"transcription":[{"offsets":{"from":0,"to":1000},"text":"AB😀C"}]}""", 60, 4);
Check(limited.Text == "AB\n", "text quota preserves surrogate pairs");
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
    string artifactPath = Path.Combine(directory, "synthetic.artifact");
    await File.WriteAllTextAsync(artifactPath, "explicit local artifact");
    var artifact = new MediaArtifact { Path = artifactPath, Sha256 = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(artifactPath))), License = "synthetic-test-only", Build = "fixture-v1" };
    Check(await artifact.VerifyAsync(default), "explicit artifact pin accepted");
    await File.AppendAllTextAsync(artifactPath, " changed");
    Check(!await artifact.VerifyAsync(default), "tampered artifact rejected");
    var skipped = await MediaLocalAsr.ExtractAsync(Path.Combine(directory, "audio.wav"), options, default);
    Check(skipped.Coverage == ExtractionCoverage.Skipped && skipped.Reason == "asr_disabled", "ASR disabled does not launch process");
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
        string database = Path.Combine(directory, "index.sqlite");
        var index = new IndexStore(database);
        await index.IndexAsync([corpus], null, default);
        Check(index.SearchContent("SCOUT").Any(hit => hit.Path == indexedImage), "OCR reaches production FTS search");
        using var connection = new SqliteConnection("Data Source=" + database); connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = "SELECT media_json FROM catalog_extraction WHERE path=$path"; command.Parameters.AddWithValue("$path", indexedImage);
        Check((command.ExecuteScalar()?.ToString() ?? "").Contains("ocr"), "bbox evidence persisted with extraction");
        int prior = ContentReader.CurrentVersion(indexedImage); options.OcrLanguage = "en-US"; ConfigureReader();
        Check(ContentReader.CurrentVersion(indexedImage) != prior, "profile revision changes without changing file");
        await index.IndexAsync([corpus], null, default);
        command.CommandText = "SELECT body_version FROM files WHERE path=$path";
        Check(Convert.ToInt32(command.ExecuteScalar()) == ContentReader.CurrentVersion(indexedImage), "media revision repaired without file edit");
        }
    }
    else Check(recognized.Reason == "ocr_language_not_installed", "missing language reported explicitly");
    if (args.Contains("--repeat-ocr")) { options.OcrLanguage = "en-US"; ConfigureReader(); for (int i = 0; i < 3; i++) ContentReader.ReadDetailed(image); }
    options.MaxPixels = 1024; ConfigureReader();
    Check(ContentReader.ReadDetailed(image).Coverage == ExtractionCoverage.Skipped, "pixel bomb rejected before decoding");
    Console.WriteLine($"PASS {checks} checks; only synthetic files used; no external engines executed.");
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
