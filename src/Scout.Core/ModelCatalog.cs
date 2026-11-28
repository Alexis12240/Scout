using System.Security.Cryptography;

namespace Scout.Core;

/// <summary>Where a model is best used: a GPU model on CPU is impractically slow
/// (large-v3-turbo read 30 s of audio in ~65 s on the owner's CPU, ~2.5 s on GPU).</summary>
public enum ModelHardware { Any, Cpu, Gpu }

/// <summary>A model Scout can use. Bundled models ship with the installer; the others are
/// downloaded on request from a pinned URL and accepted only with the pinned SHA-256.</summary>
public sealed record CatalogModel(string Id, string Kind, string Name, string File, string? Url, string Sha256, long Bytes,
    ModelHardware Hardware, int Quality, bool Bundled, string License);

public static class ModelCatalog
{
    public const string Speech = "speech";
    public const string Automatic = "auto";
    const string WhisperModels = "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/";

    public static readonly IReadOnlyList<CatalogModel> All =
    [
        new("whisper-base", Speech, "Whisper base", "ggml-base.bin", null,
            "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe", 147951465, ModelHardware.Any, 1, true, "MIT"),
        new("whisper-small-q5_1", Speech, "Whisper small", "ggml-small-q5_1.bin", WhisperModels + "ggml-small-q5_1.bin",
            "ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb", 190085487, ModelHardware.Cpu, 2, false, "MIT"),
        new("whisper-large-v3-turbo-q5_0", Speech, "Whisper large v3 turbo", "ggml-large-v3-turbo-q5_0.bin", WhisperModels + "ggml-large-v3-turbo-q5_0.bin",
            "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2", 574041195, ModelHardware.Gpu, 3, false, "MIT"),
    ];

    public static CatalogModel? Find(string id) => All.FirstOrDefault(m => m.Id == id);

    /// <summary>The model to use for a kind. A named choice wins when it is available and the
    /// path running it has the hardware for it; otherwise ("auto", or a choice that is missing
    /// or GPU-only on a CPU path) the best available model the hardware runs well. A GPU-only
    /// model never runs on CPU: the turbo read 30 s in ~65 s there, ~2.5 s on the GPU.
    /// Null only when nothing of the kind exists.</summary>
    public static CatalogModel? Choose(string kind, string? choice, bool gpu, Func<CatalogModel, bool> available)
    {
        var candidates = All.Where(m => m.Kind == kind && available(m)).ToArray();
        if (choice is not null && choice != Automatic && candidates.FirstOrDefault(m => m.Id == choice) is { } chosen
            && (gpu || chosen.Hardware != ModelHardware.Gpu)) return chosen;
        return candidates.Where(m => gpu || m.Hardware != ModelHardware.Gpu).OrderByDescending(m => m.Quality).FirstOrDefault()
            ?? candidates.OrderBy(m => m.Quality).FirstOrDefault();
    }

    /// <summary>The recommended download for this machine, or null when it already has it.</summary>
    public static CatalogModel? Recommended(string kind, bool gpu, Func<CatalogModel, bool> available)
    {
        var best = All.Where(m => m.Kind == kind && (gpu || m.Hardware != ModelHardware.Gpu)).OrderByDescending(m => m.Quality).FirstOrDefault();
        return best is null || available(best) ? null : best;
    }
}

/// <summary>Downloaded models in one folder under Scout's data directory. A download goes to
/// "&lt;file&gt;.partial", resumes from its length, is hashed while written and becomes the model
/// file only when its size and SHA-256 match the catalog; anything else is discarded.</summary>
public sealed class ModelStore(string directory)
{
    public string Directory { get; } = directory;
    public string PathOf(CatalogModel model) => System.IO.Path.Combine(Directory, model.File);
    string Partial(CatalogModel model) => PathOf(model) + ".partial";
    string Receipt(CatalogModel model) => PathOf(model) + ".sha256";

    /// <summary>Installed: present with the catalog size and a receipt of the verified hash for
    /// this exact file (length and write time); never re-hashes a model on every query.</summary>
    public bool Installed(CatalogModel model)
    {
        var file = new FileInfo(PathOf(model));
        if (!file.Exists || file.Length != model.Bytes) return false;
        try { return File.ReadAllText(Receipt(model)).Trim() == Stamp(model, file); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
    static string Stamp(CatalogModel model, FileInfo file) => model.Sha256 + " " + file.Length + " " + file.LastWriteTimeUtc.Ticks;

    public long PartialBytes(CatalogModel model) { var partial = new FileInfo(Partial(model)); return partial.Exists ? partial.Length : 0; }

    public async Task DownloadAsync(CatalogModel model, HttpClient client, IProgress<(long Done, long Total)>? progress, CancellationToken token)
    {
        if (model.Url is null) throw new InvalidOperationException("El modelo se instala con Scout, no se descarga.");
        System.IO.Directory.CreateDirectory(Directory);
        string partial = Partial(model);
        long have = PartialBytes(model);
        if (have > model.Bytes) { File.Delete(partial); have = 0; }
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (have > 0)
        {
            // Resume: the bytes already on disk are part of the hash.
            await using var existing = new FileStream(partial, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, true);
            var chunk = new byte[1 << 20]; int read;
            while ((read = await existing.ReadAsync(chunk, token).ConfigureAwait(false)) > 0) hash.AppendData(chunk, 0, read);
        }
        if (have < model.Bytes)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, model.Url);
            if (have > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (have > 0 && response.StatusCode != System.Net.HttpStatusCode.PartialContent)
            {
                // The server ignored the range: start over rather than append a second copy.
                hash.GetHashAndReset(); have = 0;
            }
            await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var output = new FileStream(partial, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, true);
            var buffer = new byte[1 << 20]; int count;
            while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                if (have + count > model.Bytes) throw new InvalidDataException("La descarga excede el tamaño fijado del modelo.");
                await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                hash.AppendData(buffer, 0, count); have += count;
                progress?.Report((have, model.Bytes));
            }
        }
        string actual = Convert.ToHexString(hash.GetHashAndReset());
        if (have != model.Bytes || !actual.Equals(model.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(partial);
            throw new InvalidDataException("La descarga no coincide con la huella fijada del modelo; se descartó.");
        }
        string target = PathOf(model);
        File.Move(partial, target, overwrite: true);
        File.WriteAllText(Receipt(model), Stamp(model, new FileInfo(target)));
        progress?.Report((model.Bytes, model.Bytes));
    }

    /// <summary>Removes a downloaded model and any partial download; bundled models are never here.</summary>
    public void Remove(CatalogModel model)
    {
        foreach (var path in new[] { PathOf(model), Partial(model), Receipt(model) })
            if (File.Exists(path)) File.Delete(path);
    }
}
