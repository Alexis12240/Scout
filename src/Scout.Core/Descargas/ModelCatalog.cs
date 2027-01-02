using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Scout.Core;

/// <summary>Where a model is best used: a GPU model on CPU is impractically slow
/// (large-v3-turbo read 30 s of audio in ~65 s on the owner's CPU, ~2.5 s on GPU).</summary>
public enum ModelHardware { Any, Cpu, Gpu }

/// <summary>A model Scout can use. Bundled models ship with the installer; the others are
/// downloaded on request from a pinned URL and accepted only with the pinned SHA-256.</summary>
public sealed record CatalogModel(string Id, string Kind, string Name, string File, string? Url, string Sha256, long Bytes,
    ModelHardware Hardware, int Quality, bool Bundled, string License,
    int NativeDimension = 0, string Quantization = "", bool SupportsMultimodal = false)
{
    /// <summary>The smaller files that come with it. They are downloaded, verified and removed together.</summary>
    public IReadOnlyList<CatalogModel> Parts { get; init; } = [];
    public long TotalBytes => Bytes + Parts.Sum(part => part.Bytes);
}

/// <summary>Validated header facts read directly from a local GGUF v2/v3 file without loading weights.</summary>
public sealed record GgufModelInfo(
    uint Version,
    ulong TensorCount,
    string Architecture,
    string Name,
    int NativeDimension,
    int ContextLength,
    string Quantization,
    long Bytes);

public static class ModelCatalog
{
    public const string Speech = "speech";
    /// <summary>Only for dictating: it writes while the person speaks, in one language, and does not transcribe files.</summary>
    public const string Dictation = "dictation";
    public const string Embedding = "embedding";
    public const string Automatic = "auto";
    public const string BundledEmbeddingId = "embeddinggemma-2-q8_0";

    const string WhisperModels = "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/";
    const string EmbeddingGemma2Models = "https://huggingface.co/ggml-org/embeddinggemma-2-GGUF/resolve/bfcd298762cc34d0357ece5ebdd31791a3a374d8/";
    const string EmbeddingGemma300mModels = "https://huggingface.co/ggml-org/embeddinggemma-300M-GGUF/resolve/0f741b5a6585bd53aeb15cd1372c56f2a0f65e12/";
    const string NomicEmbedModels = "https://huggingface.co/nomic-ai/nomic-embed-text-v1.5-GGUF/resolve/0188c9bf409793f810680a5a431e7b899c46104c/";

    const string KrokoSpanish = "https://huggingface.co/csukuangfj/sherpa-onnx-streaming-zipformer-es-kroko-2025-08-06/resolve/20cf7a4921613397841d31168796cade5b866585/";

    static CatalogModel KrokoPart(string name, string sha256, long bytes) =>
        new("kroko-es-" + name, Dictation, "Kroko", "kroko-es-" + name, KrokoSpanish + name, sha256, bytes, ModelHardware.Any, 1, false, "CC-BY-SA");

    /// <summary>What wrote in Spanish before <see cref="SpanishDictation"/>. It is no longer offered; who has it keeps
    /// dictating with it until the new one is downloaded, and can remove it.</summary>
    public static readonly CatalogModel EarlierDictation = KrokoPart("encoder.onnx", "2d9f5ef87d1a5257f8a6687e21501c56f3aa2fcbfcfab9364dcc4ce4e06ae81b", 154878102) with
    {
        Id = "kroko-es",
        Parts =
        [
            KrokoPart("decoder.onnx", "d4ce176b94b25f7acc88717bc3f704fcf5d6e131aaac2e0cabab3885541181ee", 617488),
            KrokoPart("joiner.onnx", "dae35df88d676e320fcdb99217328e66dcf722bf11b0f2459e14ddb5b982ded5", 336817),
            KrokoPart("tokens.txt", "1be5e0a58e05d06d327df4c6b7b5e4f8aba01da6981eb016fcaceafc6a56680f", 6385),
        ]
    };

    const string TinyAsr = "https://huggingface.co/TelegramMessenger/TinyASR/resolve/0b8ad96c026b90e3d47e20fa2b3d7b0c87a68239/models/";

    /// <summary>Dictation in Spanish, while the person speaks. The files stay compressed, as they are published.</summary>
    public static readonly CatalogModel SpanishDictation = new("tinyasr-en-es-it-pt", Dictation, "TinyASR", "tinyasr-en-es-it-pt.tzf.gz",
        TinyAsr + "en-es-it-pt.tzf.gz", "7f2dcfcf16abd076769291aff538afa48ae08697c1ec69b90c7b9896f28b2e20", 32201841, ModelHardware.Any, 2, false, "Apache-2.0")
    {
        Parts =
        [
            new("tinyasr-silero-vad", Dictation, "Silero VAD", "tinyasr-silero-vad.onnx.gz", TinyAsr + "silero_vad.onnx.gz",
                "4f4fd094f7d05a852d037c5c190c91fd2c0b87047f4f788da63ad7322e7fbc13", 1936861, ModelHardware.Any, 2, false, "MIT"),
        ]
    };

    const string CohereTranscribe = "https://huggingface.co/ggml-org/cohere-transcribe-2.0-GGUF/resolve/b26fe47af11efd31155c56ae45299a56840fcfb8/";

    /// <summary>Hears the whole phrase again once the person stops speaking (<see cref="SecondHearing"/>). Nearly all of it is
    /// the part that listens, so that one is the main file. It needs a newer llama.cpp than the one that searches by meaning.</summary>
    public static readonly CatalogModel CarefulHearing = new("cohere-transcribe-2.0", Dictation, "Cohere Transcribe 2.0", "mmproj-cohere-transcribe-2.0-Q8_0.gguf",
        CohereTranscribe + "mmproj-cohere-transcribe-2.0-Q8_0.gguf", "0e454afa0be67a1bd0b9bd9ee04ddd3edaec613a0ba709d0ef9b067000b94a7a", 2105130240, ModelHardware.Any, 2, false, "Apache-2.0")
    {
        Parts =
        [
            new("cohere-transcribe-2.0-text", Dictation, "Cohere Transcribe 2.0", "cohere-transcribe-2.0-Q8_0.gguf", CohereTranscribe + "cohere-transcribe-2.0-Q8_0.gguf",
                "5f116bff673ecc27741874ee67d1a21e81afac19ea6bdf0444a49d91dbf1077b", 160930880, ModelHardware.Any, 2, false, "Apache-2.0"),
            new("llama-b13759", Dictation, "llama.cpp b13759", "llama-b13759-bin-win-vulkan-x64.zip", "https://github.com/ggml-org/llama.cpp/releases/download/b13759/llama-b13759-bin-win-vulkan-x64.zip",
                "fd87831806e9cfb0287c46d0d923fd31fc040abbc57b0e3c72177a800963d8b8", 31213082, ModelHardware.Any, 2, false, "MIT"),
        ]
    };

    public static readonly IReadOnlyList<CatalogModel> All =
    [
        SpanishDictation,
        EarlierDictation,
        CarefulHearing,
        new("whisper-base", Speech, "Whisper base", RuntimeLockCatalog.SpeechModel.File, null,
            RuntimeLockCatalog.SpeechModel.Sha256, 147951465, ModelHardware.Any, 1, true, RuntimeLockCatalog.SpeechModel.License),
        new("whisper-small-q5_1", Speech, "Whisper small", "ggml-small-q5_1.bin", WhisperModels + "ggml-small-q5_1.bin",
            "ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb", 190085487, ModelHardware.Cpu, 2, false, "MIT"),
        new("whisper-large-v3-turbo-q5_0", Speech, "Whisper large v3 turbo", "ggml-large-v3-turbo-q5_0.bin", WhisperModels + "ggml-large-v3-turbo-q5_0.bin",
            "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2", 574041195, ModelHardware.Gpu, 3, false, "MIT"),

        new(BundledEmbeddingId, Embedding, "EmbeddingGemma 2 (Q8_0)", RuntimeLockCatalog.Model.File, null,
            RuntimeLockCatalog.Model.Sha256, 309855456, ModelHardware.Any, 3, true, RuntimeLockCatalog.Model.License,
            NativeDimension: 768, Quantization: "Q8_0", SupportsMultimodal: true),
        new("embeddinggemma-2-bf16", Embedding, "EmbeddingGemma 2 (BF16)", "embeddinggemma-2-BF16.gguf", EmbeddingGemma2Models + "embeddinggemma-2-BF16.gguf",
            "68bae29d62fb8c7d23e98d21fd4662753ddd636e6b62b8a70dfe059a9844f216", 557950176, ModelHardware.Gpu, 4, false, "Gemma terms",
            NativeDimension: 768, Quantization: "BF16", SupportsMultimodal: true),
        new("embeddinggemma-300m-q8_0", Embedding, "EmbeddingGemma 300M (Q8_0)", "embeddinggemma-300M-Q8_0.gguf", EmbeddingGemma300mModels + "embeddinggemma-300M-Q8_0.gguf",
            "b5ce9d77a3fc4b3b39ccb5643c36777911cc4eb46a66962eadfa3f5f60490d63", 333590944, ModelHardware.Any, 2, false, "Gemma terms",
            NativeDimension: 768, Quantization: "Q8_0", SupportsMultimodal: false),
        new("nomic-embed-text-v1.5-q8_0", Embedding, "Nomic Embed v1.5 (Q8_0)", "nomic-embed-text-v1.5.Q8_0.gguf", NomicEmbedModels + "nomic-embed-text-v1.5.Q8_0.gguf",
            "3e24342164b3d94991ba9692fdc0dd08e3fd7362e0aacc396a9a5c54a544c3b7", 146146432, ModelHardware.Cpu, 2, false, "Apache-2.0",
            NativeDimension: 768, Quantization: "Q8_0", SupportsMultimodal: false),
        new("nomic-embed-text-v1.5-q4_k_m", Embedding, "Nomic Embed v1.5 (Q4_K_M)", "nomic-embed-text-v1.5.Q4_K_M.gguf", NomicEmbedModels + "nomic-embed-text-v1.5.Q4_K_M.gguf",
            "d4e388894e09cf3816e8b0896d81d265b55e7a9fff9ab03fe8bf4ef5e11295ac", 84106624, ModelHardware.Cpu, 1, false, "Apache-2.0",
            NativeDimension: 768, Quantization: "Q4_K_M", SupportsMultimodal: false),
    ];

    public static CatalogModel BundledEmbedding => All.First(m => m.Id == BundledEmbeddingId);

    public static CatalogModel? Find(string id) => All.FirstOrDefault(m => m.Id == id);

    public static CatalogModel? FindBySha256(string kind, string sha256) =>
        string.IsNullOrWhiteSpace(sha256)
            ? null
            : All.FirstOrDefault(m => m.Kind == kind && m.Sha256.Equals(sha256, StringComparison.OrdinalIgnoreCase));

    public static CatalogModel? FindByStorePath(string kind, string path, ModelStore store)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;
        string full = Path.GetFullPath(path);
        return All.FirstOrDefault(m => m.Kind == kind && !m.Bundled &&
            string.Equals(Path.GetFullPath(store.PathOf(m)), full, StringComparison.OrdinalIgnoreCase));
    }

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

/// <summary>Optional SHA-256 manifest contract for native runtime extensions such as CUDA or PDFium.</summary>
public sealed record RuntimeManifestContract(
    int SchemaVersion,
    string? ServerFile,
    string? ServerSha256,
    IReadOnlyDictionary<string, string> Files);

/// <summary>Well-known optional runtime package folder and manifest names.</summary>
public static class RuntimePackageNames
{
    public const string CudaDirectory = "llama-b11671-cuda";
    public const string CudaManifestFile = "cuda-manifest.json";
    public const string CudaBackendDll = "ggml-cuda.dll";
    public const string PdfiumDll = "pdfium.dll";
    public const string PdfiumManifestFile = "pdfium-manifest.json";
}

/// <summary>Bounded pure-managed GGUF v2/v3 header reader. Validates magic, version, and
/// embedding dimensions before Scout passes a user-selected GGUF to the native worker.</summary>
public static class GgufInspector
{
    const uint GgufMagic = 0x46554747; // "GGUF" little-endian
    const int MaxMetadataEntries = 4096;
    const int MaxKeyBytes = 1024;
    const int MaxReadStringBytes = 1024;
    const int MaxNativeDimension = 8192;

    public static GgufModelInfo Inspect(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("Se requiere una ruta absoluta al archivo GGUF.", nameof(path));
        string fullPath = Path.GetFullPath(path);
        var file = new FileInfo(fullPath);
        if (!file.Exists) throw new FileNotFoundException("No se encontró el archivo GGUF.", fullPath);
        if (file.Length < 24) throw new InvalidDataException("El archivo es demasiado pequeño para ser un GGUF válido.");

        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
        var header = new byte[24];
        ReadExact(stream, header);

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0, 4));
        if (magic != GgufMagic) throw new InvalidDataException("La cabecera del archivo no corresponde al formato GGUF.");
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
        if (version is not (2 or 3)) throw new InvalidDataException($"Versión GGUF no compatible: {version}.");
        ulong tensorCount = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(8, 8));
        ulong kvCount = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(16, 8));
        if (kvCount > 1_000_000) throw new InvalidDataException("Metadatos GGUF fuera de rango.");

        string architecture = "";
        string name = "";
        int embeddingLength = 0;
        int embeddingLengthOut = 0;
        int contextLength = 0;
        int? fileType = null;

        ulong limit = Math.Min(kvCount, (ulong)MaxMetadataEntries);
        for (ulong i = 0; i < limit; i++)
        {
            string key = ReadString(stream, MaxKeyBytes);
            uint valueType = ReadUInt32(stream);

            if (key == "general.architecture" && valueType == 8)
            {
                architecture = ReadString(stream, MaxReadStringBytes).Trim();
            }
            else if (key == "general.name" && valueType == 8)
            {
                name = ReadString(stream, MaxReadStringBytes).Trim();
            }
            else if (key == "general.file_type" && IsIntegerType(valueType))
            {
                fileType = checked((int)ReadInteger(stream, valueType));
            }
            else if (key.EndsWith(".embedding_length_out", StringComparison.Ordinal) && IsIntegerType(valueType))
            {
                long value = ReadInteger(stream, valueType);
                if (value is >= SemanticModelContract.Dimension and <= MaxNativeDimension)
                    embeddingLengthOut = (int)value;
            }
            else if (key.EndsWith(".embedding_length", StringComparison.Ordinal) && IsIntegerType(valueType))
            {
                long value = ReadInteger(stream, valueType);
                if (value is >= 1 and <= MaxNativeDimension)
                    embeddingLength = (int)value;
            }
            else if (key.EndsWith(".context_length", StringComparison.Ordinal) && IsIntegerType(valueType))
            {
                long value = ReadInteger(stream, valueType);
                if (value is >= 1 and <= 1_048_576)
                    contextLength = (int)value;
            }
            else
            {
                SkipValue(stream, valueType);
            }

            // Stop before large tokenizer arrays once core model metadata has been read.
            if (architecture.Length > 0 && embeddingLength > 0 && contextLength > 0 && fileType.HasValue && name.Length > 0
                && (key.StartsWith("tokenizer.", StringComparison.Ordinal) || i >= 32))
                break;
        }

        int nativeDim = embeddingLengthOut > 0 ? embeddingLengthOut : embeddingLength;
        if (nativeDim < SemanticModelContract.Dimension || nativeDim > MaxNativeDimension)
            throw new InvalidDataException(nativeDim > 0
                ? $"La dimensión nativa ({nativeDim}D) no es compatible con Scout (requiere entre {SemanticModelContract.Dimension}D y {MaxNativeDimension}D)."
                : "El archivo GGUF no declara dimensión de embedding (*.embedding_length).");

        string quantization = MapQuantization(fileType, Path.GetFileNameWithoutExtension(fullPath));
        string displayName = name.Length > 0 ? name : Path.GetFileNameWithoutExtension(fullPath);
        string arch = architecture.Length > 0 ? architecture : "gguf";
        return new GgufModelInfo(version, tensorCount, arch, displayName, nativeDim, contextLength, quantization, file.Length);
    }

    public static async Task<string> ComputeSha256Async(string path, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("Se requiere una ruta absoluta al archivo GGUF.", nameof(path));
        await using var stream = new FileStream(Path.GetFullPath(path), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    static bool IsIntegerType(uint valueType) => valueType is 0 or 1 or 2 or 3 or 4 or 5 or 10 or 11;

    static long ReadInteger(Stream stream, uint valueType) => valueType switch
    {
        0 => ReadByteChecked(stream),
        1 => unchecked((sbyte)ReadByteChecked(stream)),
        2 => ReadUInt16(stream),
        3 => unchecked((short)ReadUInt16(stream)),
        4 => ReadUInt32(stream),
        5 => unchecked((int)ReadUInt32(stream)),
        10 => checked((long)ReadUInt64(stream)),
        11 => unchecked((long)ReadUInt64(stream)),
        _ => throw new InvalidDataException($"Tipo entero GGUF inesperado: {valueType}.")
    };

    static void SkipValue(Stream stream, uint valueType)
    {
        switch (valueType)
        {
            case 0: case 1: case 7: SkipBytes(stream, 1); break;
            case 2: case 3: SkipBytes(stream, 2); break;
            case 4: case 5: case 6: SkipBytes(stream, 4); break;
            case 10: case 11: case 12: SkipBytes(stream, 8); break;
            case 8:
                ulong strLen = ReadUInt64(stream);
                SkipBytes(stream, strLen);
                break;
            case 9:
                uint elemType = ReadUInt32(stream);
                ulong count = ReadUInt64(stream);
                int scalarSize = ScalarSize(elemType);
                if (scalarSize > 0)
                {
                    SkipBytes(stream, checked(count * (ulong)scalarSize));
                }
                else if (elemType == 8)
                {
                    if (count > 2_000_000) throw new InvalidDataException("Arreglo de cadenas GGUF fuera de rango.");
                    for (ulong j = 0; j < count; j++)
                    {
                        ulong itemLen = ReadUInt64(stream);
                        SkipBytes(stream, itemLen);
                    }
                }
                else
                {
                    if (count > 65_536) throw new InvalidDataException("Arreglo anidado GGUF fuera de rango.");
                    for (ulong j = 0; j < count; j++) SkipValue(stream, elemType);
                }
                break;
            default:
                throw new InvalidDataException($"Tipo de metadato GGUF desconocido: {valueType}.");
        }
    }

    static int ScalarSize(uint valueType) => valueType switch
    {
        0 or 1 or 7 => 1,
        2 or 3 => 2,
        4 or 5 or 6 => 4,
        10 or 11 or 12 => 8,
        _ => 0
    };

    static string ReadString(Stream stream, int maxBytes)
    {
        ulong rawLen = ReadUInt64(stream);
        if (rawLen > (ulong)maxBytes) throw new InvalidDataException("Cadena de metadatos GGUF excede el límite seguro.");
        int len = (int)rawLen;
        if (len == 0) return "";
        var bytes = new byte[len];
        ReadExact(stream, bytes);
        return Encoding.UTF8.GetString(bytes);
    }

    static void SkipBytes(Stream stream, ulong count)
    {
        if (count == 0) return;
        if (count > long.MaxValue) throw new InvalidDataException("Desplazamiento GGUF fuera de rango.");
        long target = checked(stream.Position + (long)count);
        if (target > stream.Length) throw new EndOfStreamException("El archivo GGUF está truncado.");
        stream.Position = target;
    }

    static void ReadExact(Stream stream, Span<byte> buffer)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = stream.Read(buffer[offset..]);
            if (read <= 0) throw new EndOfStreamException("El archivo GGUF está truncado.");
            offset += read;
        }
    }

    static byte ReadByteChecked(Stream stream)
    {
        int value = stream.ReadByte();
        if (value < 0) throw new EndOfStreamException("El archivo GGUF está truncado.");
        return (byte)value;
    }

    static ushort ReadUInt16(Stream stream)
    {
        Span<byte> buf = stackalloc byte[2];
        ReadExact(stream, buf);
        return BinaryPrimitives.ReadUInt16LittleEndian(buf);
    }

    static uint ReadUInt32(Stream stream)
    {
        Span<byte> buf = stackalloc byte[4];
        ReadExact(stream, buf);
        return BinaryPrimitives.ReadUInt32LittleEndian(buf);
    }

    static ulong ReadUInt64(Stream stream)
    {
        Span<byte> buf = stackalloc byte[8];
        ReadExact(stream, buf);
        return BinaryPrimitives.ReadUInt64LittleEndian(buf);
    }

    static string MapQuantization(int? fileType, string fileName) => fileType switch
    {
        0 => "F32",
        1 => "F16",
        2 => "Q4_0",
        3 => "Q4_1",
        7 => "Q8_0",
        8 => "Q5_0",
        9 => "Q5_1",
        10 => "Q2_K",
        11 => "Q3_K_S",
        12 => "Q3_K_M",
        13 => "Q3_K_L",
        14 => "Q4_K_S",
        15 => "Q4_K_M",
        16 => "Q5_K_S",
        17 => "Q5_K_M",
        18 => "Q6_K",
        32 => "BF16",
        _ => InferQuantizationFromName(fileName)
    };

    static string InferQuantizationFromName(string fileName)
    {
        foreach (string token in new[] { "BF16", "F16", "F32", "Q8_0", "Q6_K", "Q5_K_M", "Q5_K_S", "Q5_1", "Q5_0", "Q4_K_M", "Q4_K_S", "Q4_1", "Q4_0", "Q3_K_L", "Q3_K_M", "Q3_K_S", "Q2_K" })
            if (fileName.Contains(token, StringComparison.OrdinalIgnoreCase)) return token;
        return "GGUF";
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
        if (!model.Parts.All(Installed)) return false;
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
        long before = 0;
        foreach (var part in model.Parts)
        {
            if (!Installed(part)) await DownloadFileAsync(part, client, null, token).ConfigureAwait(false);
            before += part.Bytes;
        }
        await DownloadFileAsync(model, client, progress is null || before == 0 ? progress : new Shifted(progress, before, model.TotalBytes), token).ConfigureAwait(false);
    }

    sealed class Shifted(IProgress<(long Done, long Total)> inner, long before, long total) : IProgress<(long Done, long Total)>
    {
        public void Report((long Done, long Total) value) => inner.Report((before + value.Done, total));
    }

    async Task DownloadFileAsync(CatalogModel model, HttpClient client, IProgress<(long Done, long Total)>? progress, CancellationToken token)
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
            Delete(path);
        foreach (var part in model.Parts) Remove(part);
    }

    /// <summary>Windows lets go of the files of a program a moment after it has ended. One that is really in use still fails.</summary>
    static void Delete(string path)
    {
        for (int attempt = 0; File.Exists(path); attempt++)
        {
            try { File.Delete(path); return; }
            catch (Exception error) when (attempt < 8 && (error is IOException or UnauthorizedAccessException)) { Thread.Sleep(200); }
        }
    }
}
