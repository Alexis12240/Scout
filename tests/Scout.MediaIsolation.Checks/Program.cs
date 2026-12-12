using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using System.Text;
using Scout;
using Scout.Core;

// Fake worker modes exercise supervisor rejection without external binaries or models.
if (args.Length > 0 && args[0] == "--media-ocr-worker")
{
    if (args.Length == 2 && args[1] == "--server")
    {
        return await RunFakeOcrServerAsync();
    }

    var request = JsonSerializer.Deserialize<MediaOcrWorker.Request>(File.ReadAllText(args[1]))!;
    if (request.Path.EndsWith("fail.png"))
    {
        File.WriteAllText(args[2], JsonSerializer.Serialize(new MediaOcrWorker.Response(1, request.Nonce, request.Size, request.Stamp,
            new("MUST NEVER PUBLISH", "windows-ocr-v2", request.Options.Version(request.Path), ExtractionCoverage.Complete, "", []))));
        return 77;
    }
    if (request.Path.EndsWith("timeout.png")) { Thread.Sleep(10000); return 0; }
    if (request.Path.EndsWith("revision.png"))
    {
        File.WriteAllText(args[2], JsonSerializer.Serialize(new MediaOcrWorker.Response(1, "wrong", request.Size, request.Stamp,
            new("MUST NEVER PUBLISH", "windows-ocr-v2", request.Options.Version(request.Path), ExtractionCoverage.Complete, "", []))));
        return 0;
    }
    if (request.Path.EndsWith("changed.png"))
    {
        File.AppendAllText(request.Path, "changed");
        File.WriteAllText(args[2], JsonSerializer.Serialize(new MediaOcrWorker.Response(1, request.Nonce, request.Size, request.Stamp,
            new("MUST NEVER PUBLISH", "windows-ocr-v2", request.Options.Version(request.Path), ExtractionCoverage.Complete, "", []))));
        return 0;
    }
    return MediaOcrWorker.TryRun(args)!.Value;

    static async Task<int> RunFakeOcrServerAsync()
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        while (true)
        {
            byte[]? frame = await MediaWorkerFraming.ReadFrameAsync(input, MediaOcrWorker.RequestLimit, CancellationToken.None);
            if (frame is null)
            {
                return 0;
            }

            var request = JsonSerializer.Deserialize<MediaOcrWorker.Request>(frame)!;
            byte[] envelope;
            if (request.Path.EndsWith("crash0000005.png"))
            {
                Environment.Exit(unchecked((int)0xC0000005u));
                return 0;
            }
            if (request.Path.EndsWith("fail.png"))
            {
                envelope = MediaWorkerFraming.EncodeErrorEnvelope(77, "synthetic-fail");
            }
            else if (request.Path.EndsWith("timeout.png"))
            {
                await Task.Delay(10000);
                envelope = MediaWorkerFraming.EncodeErrorEnvelope(6, "timeout");
            }
            else if (request.Path.EndsWith("revision.png"))
            {
                byte[] bad = JsonSerializer.SerializeToUtf8Bytes(new MediaOcrWorker.Response(1, "wrong", request.Size, request.Stamp,
                    new("MUST NEVER PUBLISH", "windows-ocr-v2", request.Options.Version(request.Path), ExtractionCoverage.Complete, "", [])));
                envelope = MediaWorkerFraming.EncodeReplyEnvelope(0, bad);
            }
            else if (request.Path.EndsWith("changed.png"))
            {
                File.AppendAllText(request.Path, "changed");
                byte[] edited = JsonSerializer.SerializeToUtf8Bytes(new MediaOcrWorker.Response(1, request.Nonce, request.Size, request.Stamp,
                    new("MUST NEVER PUBLISH", "windows-ocr-v2", request.Options.Version(request.Path), ExtractionCoverage.Complete, "", [])));
                envelope = MediaWorkerFraming.EncodeReplyEnvelope(0, edited);
            }
            else
            {
                var (status, response, diagnostic) = MediaOcrWorker.ExecuteRequest(request);
                envelope = status == 0
                    ? MediaWorkerFraming.EncodeReplyEnvelope(0, response!)
                    : MediaWorkerFraming.EncodeErrorEnvelope((byte)status, diagnostic);
            }

            await MediaWorkerFraming.WriteFrameAsync(output, envelope, MediaWorkerFraming.MaxResponseBytes, CancellationToken.None);
        }
    }
}
int checks = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception(name); Console.WriteLine("PASS " + name); checks++; }
string dir = Path.Combine(Path.GetTempPath(), "Scout-media-isolation-checks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
try
{
    string image = Path.Combine(dir, "real.png");
    using (var bitmap = new Bitmap(1800, 250))
    {
        using var graphics = Graphics.FromImage(bitmap); graphics.Clear(Color.White);
        using var font = new Font("Arial", 55, FontStyle.Bold);
        graphics.DrawString("SCOUT LOCAL OCR 12345", font, Brushes.Black, 40, 70);
        bitmap.Save(image, ImageFormat.Png);
    }
    var options = new MediaOptions { OcrEnabled = true };
    var worker = new MediaOcrWorker(options);
    int appArgument = Array.IndexOf(args, "--app-exe");
    var realWorker = appArgument >= 0 ? new MediaOcrWorker(options, args[appArgument + 1]) : worker;
    for (int i = 0; i < 3; i++)
    {
        var result = realWorker.ReadDetailed(image, default)!;
        Check(result.Text.Contains("SCOUT", StringComparison.OrdinalIgnoreCase), $"real OCR child {i + 1}: {result.Reason}");
        Check(result.BodyVersion == options.Version(image) && result.Media is { Count: > 0 }, "revision and bbox");
    }
    using (var bitmap = new Bitmap(image))
    using (var memory = new MemoryStream())
    {
        bitmap.Save(memory, ImageFormat.Jpeg);
        string pdf = Path.Combine(dir, "scanned.pdf"); File.WriteAllBytes(pdf, ImagePdf(memory.ToArray()));
        var result = realWorker.ReadDetailed(pdf, default)!;
        Check(result.Text.Contains("SCOUT", StringComparison.OrdinalIgnoreCase) && result.Media!.All(e => e.Page == 1), "real scanned PDF child returns page evidence");
    }
    string fail = Path.Combine(dir, "fail.png"); File.Copy(image, fail);
    var failed = worker.ReadDetailed(fail, default)!;
    Check(failed.Text.Length == 0 && failed.Reason == "ocr_worker_failed", "valid output rejected on nonzero child exit");
    string revision = Path.Combine(dir, "revision.png"); File.Copy(image, revision);
    var stale = worker.ReadDetailed(revision, default)!;
    Check(stale.Text.Length == 0 && stale.Reason == "ocr_worker_invalid_response", "wrong request nonce rejected");
    string changed = Path.Combine(dir, "changed.png"); File.Copy(image, changed);
    var edited = worker.ReadDetailed(changed, default)!;
    Check(edited.Text.Length == 0 && edited.Reason == "source_changed", "changed source rejected after worker returns");
    string timeout = Path.Combine(dir, "timeout.png"); File.Copy(image, timeout);
    var timed = new MediaOcrWorker(new MediaOptions { OcrEnabled = true, TimeoutSeconds = 1 }).ReadDetailed(timeout, default)!;
    Check(timed.Text.Length == 0 && timed.Reason == "media_timeout", "timed out child killed without publication");
    using var cancellation = new CancellationTokenSource(); cancellation.Cancel(); bool canceled = false;
    try { worker.ReadDetailed(image, cancellation.Token); } catch (OperationCanceledException) { canceled = true; }
    Check(canceled, "caller cancellation propagates");
    Check(!new MediaOcrWorker(new()).ReadDetailed(image, default)!.Text.Any(), "OCR opt-in preserved");

    // Regression (#21): real --server process exiting with fatal 0xC0000005 must not immediately respawn,
    // invokes OnUnexpectedWorkerExit, activates 15s cooldown after 2 crashes, and blocks immediate 3rd request.
    {
        string crashPng = Path.Combine(dir, "crash0000005.png");
        File.Copy(image, crashPng);
        var exitEvents = new List<(int? Code, string Kind)>();
        var previousHook = PersistentMediaWorkerClient.OnUnexpectedWorkerExit;
        PersistentMediaWorkerClient.OnUnexpectedWorkerExit = (code, kind) => exitEvents.Add((code, kind));
        try
        {
            await using var persistent = new PersistentMediaWorkerClient(
                Environment.ProcessPath!,
                ["--media-ocr-worker", "--server"],
                dir,
                256L * 1024 * 1024,
                50,
                TimeSpan.FromSeconds(10),
                crashCooldown: TimeSpan.FromSeconds(15));

            byte[] frame = JsonSerializer.SerializeToUtf8Bytes(new MediaOcrWorker.Request(1, "crash-nonce", crashPng, 1, 1, new MediaOptions { OcrEnabled = true }));
            bool firstThrew = false;
            try { await persistent.RequestAsync(frame, default); }
            catch (IOException ex) when (ex.Message.Contains("0xC0000005", StringComparison.OrdinalIgnoreCase)) { firstThrew = true; }
            Check(firstThrew
                && persistent.RespawnCount == 0
                && persistent.SpawnCount == 1
                && persistent.ConsecutiveCrashFailures == 1
                && !persistent.CrashCooldownActive
                && exitEvents.Count == 1
                && exitEvents[0].Code == unchecked((int)0xC0000005u)
                && exitEvents[0].Kind == "media-worker-crash",
                "fatal 0xC0000005 server exit stops without immediate respawn and logs media-worker-crash");

            bool secondThrew = false;
            try { await persistent.RequestAsync(frame, default); }
            catch (IOException ex) when (ex.Message.Contains("0xC0000005", StringComparison.OrdinalIgnoreCase)) { secondThrew = true; }
            Check(secondThrew
                && persistent.RespawnCount == 0
                && persistent.SpawnCount == 2
                && persistent.ConsecutiveCrashFailures == 2
                && persistent.CrashCooldownActive,
                "second consecutive fatal 0xC0000005 exit activates 15s crash cooldown");

            bool cooldownBlocked = false;
            try { await persistent.RequestAsync(frame, default); }
            catch (IOException ex) when (ex.Message.Contains("pausa de recuperación", StringComparison.OrdinalIgnoreCase)) { cooldownBlocked = true; }
            Check(cooldownBlocked && persistent.SpawnCount == 2,
                "active crash cooldown rejects subsequent request without spawning a new process");
        }
        finally
        {
            PersistentMediaWorkerClient.OnUnexpectedWorkerExit = previousHook;
        }
    }

    Console.WriteLine($"PASS {checks} checks; parent completes normally after repeated real OCR and failed children.");
    return 0;
}
finally { Directory.Delete(dir, true); }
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

