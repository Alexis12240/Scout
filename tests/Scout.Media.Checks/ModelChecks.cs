using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Scout.Core;

/// <summary>Model downloads: only the pinned bytes become a model, an interrupted download
/// resumes, Scout always has a model to use with whatever is installed, and local GGUF headers
/// are strictly validated before launch.</summary>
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

        // A model of several files is one model: installed, and removed, with all of them.
        var several = model with { Id = "several", File = "several.bin", Parts = [model with { Id = "part", File = "part.bin" }] };
        using (var client = new HttpClient(new Server(body)))
        {
            var seen = new List<(long Done, long Total)>();
            await store.DownloadAsync(several, client, new SyncProgress(seen.Add), default);
            check(store.Installed(several) && seen[^1] == (body.Length * 2L, body.Length * 2L), "a model of several files is downloaded whole and its progress counts them all");
        }
        File.Delete(store.PathOf(several.Parts[0]));
        check(!store.Installed(several), "a model that lacks one of its files is not installed");
        store.Remove(several);
        check(!File.Exists(store.PathOf(several)), "removing a model of several files removes them all");

        // A model file changed after its verified download is no longer installed.
        using (var client = new HttpClient(new Server(body))) await store.DownloadAsync(model, client, null, default);
        File.SetLastWriteTimeUtc(store.PathOf(model), DateTime.UtcNow.AddMinutes(-5));
        check(!store.Installed(model), "a model file changed after verification is not trusted");
        var held = new FileStream(store.PathOf(model), FileMode.Open, FileAccess.Read, FileShare.Read);
        var letGo = Task.Run(async () => { await Task.Delay(400); held.Dispose(); });
        store.Remove(model); await letGo;
        check(!File.Exists(store.PathOf(model)), "a model whose program has just ended is removed as soon as Windows lets go of it");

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

        // Speech models remain pinned to whisper.cpp; embedding models are pinned to exact HuggingFace commit hashes.
        var speechModels = ModelCatalog.All.Where(m => m.Kind == ModelCatalog.Speech).ToArray();
        var embeddingModels = ModelCatalog.All.Where(m => m.Kind == ModelCatalog.Embedding).ToArray();
        var pinnedHfCommit = new Regex(@"^https://huggingface\.co/[^/]+/[^/]+/resolve/[0-9a-f]{40}/[^/]+\.gguf$", RegexOptions.CultureInvariant);
        check(speechModels.Length >= 3
            && speechModels.All(m => m.Bundled ? m.Url is null : m.Url!.StartsWith("https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c", StringComparison.Ordinal)),
            "every downloadable speech model is pinned to the whisper.cpp commit");
        check(embeddingModels.Length >= 4
            && ModelCatalog.BundledEmbedding.Id == ModelCatalog.BundledEmbeddingId
            && ModelCatalog.BundledEmbedding.Bundled
            && ModelCatalog.BundledEmbedding.Url is null
            && ModelCatalog.BundledEmbedding.SupportsMultimodal
            && embeddingModels.All(m => m.NativeDimension >= SemanticModelContract.Dimension && m.Quantization.Length > 0)
            && embeddingModels.All(m => m.Bundled ? m.Url is null : pinnedHfCommit.IsMatch(m.Url!)),
            "every embedding model has valid native dimension, quantization, and pinned HuggingFace commit URL");
        check(ModelCatalog.All.All(m => m.Sha256.Length == 64 && m.Sha256.All(Uri.IsHexDigit) && m.Bytes > 0)
            && ModelCatalog.All.Select(m => m.Id).Distinct(StringComparer.Ordinal).Count() == ModelCatalog.All.Count,
            "every catalog model has a unique id, exact byte length, and 64-hex SHA-256");

        // GGUF header validation: accepts valid v3 embedding headers and rejects bad magic, version, or <256D dimensions.
        string validGguf = Path.Combine(root, "valid-embed-Q8_0.gguf");
        WriteSyntheticGguf(validGguf, version: 3, arch: "gemma3", name: "Synthetic Embed", embeddingDim: 768, contextLen: 2048, fileType: 7);
        var info = GgufInspector.Inspect(validGguf);
        string computedSha = await GgufInspector.ComputeSha256Async(validGguf);
        check(info.Version == 3 && info.Architecture == "gemma3" && info.Name == "Synthetic Embed"
            && info.NativeDimension == 768 && info.ContextLength == 2048 && info.Quantization == "Q8_0"
            && computedSha.Length == 64 && computedSha == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(validGguf))).ToLowerInvariant(),
            "GgufInspector reads architecture, dimension, quantization, and exact SHA-256 from valid GGUF v3");

        string badMagic = Path.Combine(root, "not-gguf.gguf");
        File.WriteAllBytes(badMagic, new byte[64]);
        bool rejectedBadMagic = false;
        try { GgufInspector.Inspect(badMagic); } catch (InvalidDataException) { rejectedBadMagic = true; }
        check(rejectedBadMagic, "GgufInspector rejects files without GGUF magic");

        string smallDim = Path.Combine(root, "small-dim.gguf");
        WriteSyntheticGguf(smallDim, version: 3, arch: "bert", name: "Too Small", embeddingDim: 128, contextLen: 512, fileType: 7);
        bool rejectedSmallDim = false;
        try { GgufInspector.Inspect(smallDim); } catch (InvalidDataException) { rejectedSmallDim = true; }
        check(rejectedSmallDim, "GgufInspector rejects models with native dimension below 256D");

        string badVersion = Path.Combine(root, "v1.gguf");
        WriteSyntheticGguf(badVersion, version: 1, arch: "bert", name: "Old", embeddingDim: 768, contextLen: 512, fileType: 7);
        bool rejectedVersion = false;
        try { GgufInspector.Inspect(badVersion); } catch (InvalidDataException) { rejectedVersion = true; }
        check(rejectedVersion, "GgufInspector rejects unsupported GGUF version 1");
    }

    static void WriteSyntheticGguf(string path, uint version, string arch, string name, uint embeddingDim, uint contextLen, uint fileType)
    {
        using var ms = new MemoryStream();
        void WriteU32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); ms.Write(b); }
        void WriteU64(ulong v) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteUInt64LittleEndian(b, v); ms.Write(b); }
        void WriteStr(string s) { var bytes = Encoding.UTF8.GetBytes(s); WriteU64((ulong)bytes.Length); ms.Write(bytes); }

        ms.Write("GGUF"u8);
        WriteU32(version);
        WriteU64(1); // tensor count
        WriteU64(5); // metadata kv count

        WriteStr("general.architecture"); WriteU32(8); WriteStr(arch);
        WriteStr("general.name"); WriteU32(8); WriteStr(name);
        WriteStr("general.file_type"); WriteU32(4); WriteU32(fileType);
        WriteStr($"{arch}.embedding_length"); WriteU32(4); WriteU32(embeddingDim);
        WriteStr($"{arch}.context_length"); WriteU32(4); WriteU32(contextLen);

        File.WriteAllBytes(path, ms.ToArray());
    }

    sealed class SyncProgress(Action<(long Done, long Total)> report) : IProgress<(long Done, long Total)>
    { public void Report((long Done, long Total) value) => report(value); }
}
