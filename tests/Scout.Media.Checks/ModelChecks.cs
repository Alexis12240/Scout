using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Scout.Core;

/// <summary>Model downloads: only the pinned bytes become a model, an interrupted download
/// resumes, and Scout always has a model to use with whatever is installed.</summary>
static class ModelChecks
{
    sealed class Server(byte[] body, bool ranges = true) : HttpMessageHandler
    {
        public int Requests; public long? LastFrom; public int FailAfter = -1;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            long from = ranges && request.Headers.Range?.Ranges.FirstOrDefault()?.From is long start ? start : 0;
            LastFrom = request.Headers.Range?.Ranges.FirstOrDefault()?.From;
            var slice = body.AsSpan((int)from).ToArray();
            if (FailAfter >= 0) { slice = slice[..FailAfter]; FailAfter = -1; }
            var response = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = new ByteArrayContent(slice) };
            if (FailAfter < 0 && slice.Length < body.Length - from) response.Content = new StreamContent(new BrokenStream(slice));
            return Task.FromResult(response);
        }
    }
    /// <summary>Delivers its bytes, then fails like a dropped connection.</summary>
    sealed class BrokenStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        { int read = base.Read(buffer.Span); return read > 0 ? ValueTask.FromResult(read) : ValueTask.FromException<int>(new IOException("connection reset")); }
    }

    public static async Task RunAsync(string root, Action<bool, string> check)
    {
        var body = new byte[300_000]; new Random(3).NextBytes(body);
        var model = new CatalogModel("fixture", ModelCatalog.Speech, "Fixture", "fixture.bin", "https://models.test/fixture.bin",
            Convert.ToHexString(SHA256.HashData(body)), body.Length, ModelHardware.Any, 5, false, "test");
        var store = new ModelStore(Path.Combine(root, "models"));
        check(!store.Installed(model), "a model is not installed before its download");

        // A connection dropped halfway leaves a partial file; the next attempt resumes it.
        var server = new Server(body) { FailAfter = 120_000 };
        using (var client = new HttpClient(server))
        {
            bool dropped = false;
            try { await store.DownloadAsync(model, client, null, default); } catch (IOException) { dropped = true; }
            check(dropped && store.PartialBytes(model) == 120_000 && !store.Installed(model), "a dropped download keeps its partial bytes and installs nothing");
            var reports = new List<long>();
            await store.DownloadAsync(model, client, new SyncProgress(p => reports.Add(p.Done)), default);
            check(server.LastFrom == 120_000 && store.Installed(model) && File.ReadAllBytes(store.PathOf(model)).SequenceEqual(body) && reports.Last() == body.Length,
                "the next download resumes from the partial bytes and installs the verified model");
        }

        // A server that ignores the range sends the whole file again: start over, never append.
        store.Remove(model);
        File.WriteAllBytes(Path.Combine(store.Directory, "fixture.bin.partial"), body[..50_000]);
        using (var client = new HttpClient(new Server(body, ranges: false)))
            await store.DownloadAsync(model, client, null, default);
        check(store.Installed(model) && File.ReadAllBytes(store.PathOf(model)).SequenceEqual(body), "a server ignoring the range restarts the download instead of appending a second copy");

        // Bytes that do not match the pinned hash never become a model.
        store.Remove(model);
        var tampered = (byte[])body.Clone(); tampered[1234] ^= 0xFF;
        bool rejected = false;
        using (var client = new HttpClient(new Server(tampered)))
            try { await store.DownloadAsync(model, client, null, default); } catch (InvalidDataException) { rejected = true; }
        check(rejected && !store.Installed(model) && !File.Exists(store.PathOf(model)) && store.PartialBytes(model) == 0,
            "a download that does not match the pinned hash is discarded");

        // A model file changed after its verified download is no longer installed.
        using (var client = new HttpClient(new Server(body))) await store.DownloadAsync(model, client, null, default);
        File.SetLastWriteTimeUtc(store.PathOf(model), DateTime.UtcNow.AddMinutes(-5));
        check(!store.Installed(model), "a model file changed after verification is not trusted");

        // Choice: the best model the hardware runs well, always falling back to the bundled one.
        var bundledOnly = new Func<CatalogModel, bool>(m => m.Bundled);
        var everything = new Func<CatalogModel, bool>(_ => true);
        check(ModelCatalog.Choose(ModelCatalog.Speech, ModelCatalog.Automatic, gpu: true, bundledOnly)?.Id == "whisper-base",
            "with nothing downloaded the bundled speech model is used");
        check(ModelCatalog.Choose(ModelCatalog.Speech, ModelCatalog.Automatic, gpu: true, everything)?.Id == "whisper-large-v3-turbo-q5_0"
            && ModelCatalog.Choose(ModelCatalog.Speech, ModelCatalog.Automatic, gpu: false, everything)?.Id == "whisper-small-q5_1",
            "automatic choice takes the GPU model only with a GPU, and the best CPU model without one");
        check(ModelCatalog.Choose(ModelCatalog.Speech, "whisper-large-v3-turbo-q5_0", gpu: true, everything)?.Id == "whisper-large-v3-turbo-q5_0"
            && ModelCatalog.Choose(ModelCatalog.Speech, "whisper-large-v3-turbo-q5_0", gpu: true, bundledOnly)?.Id == "whisper-base",
            "a named model is used when installed; when it is missing the best available model is used instead");
        // Live 0.13.36: with the turbo chosen by name, the CPU-only literal extraction path
        // ran it with -ng on a 16 s clip. A GPU-only model never runs on a CPU path.
        check(ModelCatalog.Choose(ModelCatalog.Speech, "whisper-large-v3-turbo-q5_0", gpu: false, everything)?.Id == "whisper-small-q5_1"
            && ModelCatalog.Choose(ModelCatalog.Speech, "whisper-large-v3-turbo-q5_0", gpu: false, m => m.Bundled || m.Hardware == ModelHardware.Gpu)?.Id == "whisper-base",
            "a GPU-only model chosen by name is not run on a CPU path; the best CPU model is used there");
        check(ModelCatalog.Recommended(ModelCatalog.Speech, gpu: true, bundledOnly)?.Id == "whisper-large-v3-turbo-q5_0"
            && ModelCatalog.Recommended(ModelCatalog.Speech, gpu: false, bundledOnly)?.Id == "whisper-small-q5_1"
            && ModelCatalog.Recommended(ModelCatalog.Speech, gpu: true, everything) is null,
            "the recommended download matches the hardware and disappears once installed");
        check(ModelCatalog.All.All(m => m.Bundled ? m.Url is null : m.Url!.StartsWith("https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c", StringComparison.Ordinal))
            && ModelCatalog.All.All(m => m.Sha256.Length == 64 && m.Bytes > 0),
            "every downloadable model is pinned to a commit, a size and a SHA-256");
    }

    sealed class SyncProgress(Action<(long Done, long Total)> report) : IProgress<(long Done, long Total)>
    { public void Report((long Done, long Total) value) => report(value); }
}
