using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Scout;

/// <summary>x64 ABI wrapper pinned to whisper.cpp b5454 (d1be6fde11ac6e0407606b4e42fe72d34add8037).
/// Lives exclusively inside the isolated --dictation-worker process. Uses explicit NativeLibrary
/// handles and export resolution so it never collides with NativeLlamaApi's DllImportResolver.</summary>
internal sealed class NativeWhisperApi : IDisposable
{
    const int SamplingGreedy = 0;
    const int LayersOfSmall = 12;

    static readonly object InitLock = new();
    static IntPtr baseModule;
    static IntPtr ggmlModule;
    static IntPtr whisperModule;
    static string? loadedDirectory;
    static bool backendsLoaded;
    static bool logCallbackInstalled;

    // Pinned static delegate so GC never collects the native log callback.
    static readonly WhisperLogCallback SilentLogCallback = static (_, _, _) => { };

    readonly WhisperInitFromFileWithParamsDelegate initFromFile;
    readonly WhisperContextDefaultParamsDelegate contextDefaultParams;
    readonly WhisperFullDefaultParamsDelegate fullDefaultParams;
    readonly WhisperFullDelegate fullDecode;
    readonly WhisperFullNSegmentsDelegate fullNSegments;
    readonly WhisperFullGetSegmentTextDelegate fullGetSegmentText;
    readonly WhisperFullGetSegmentNoSpeechProbDelegate? fullGetSegmentNoSpeechProb;
    readonly WhisperFreeDelegate freeContext;
    readonly WhisperPcmToMelDelegate pcmToMel;
    readonly WhisperLangAutoDetectDelegate detectLanguage;
    readonly WhisperLangIdDelegate languageId;
    readonly WhisperLangMaxIdDelegate maxLanguageId;

    IntPtr context;
    bool disposed;

    internal bool UsingGpu { get; }

    /// <summary>Base and small get the same words right with a short window, in a third of the time. The large ones
    /// repeat themselves without end ("a, a, a, a…"): measured in Spanish, they need their 30 s.</summary>
    readonly bool shortWindow;

    internal NativeWhisperApi(string whisperDllPath, string modelPath, bool useGpu, int gpuDevice, bool requireGpu = false)
    {
        if (!Environment.Is64BitProcess)
        {
            throw new PlatformNotSupportedException("whisper.cpp requires x64.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(whisperDllPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);

        string directory = Path.GetDirectoryName(Path.GetFullPath(whisperDllPath))
            ?? throw new InvalidDataException("Invalid whisper.dll directory.");

        IntPtr module = InitializeModules(directory, whisperDllPath, useGpu);

        contextDefaultParams = GetRequiredExport<WhisperContextDefaultParamsDelegate>(module, "whisper_context_default_params");
        initFromFile = GetRequiredExport<WhisperInitFromFileWithParamsDelegate>(module, "whisper_init_from_file_with_params");
        fullDefaultParams = GetRequiredExport<WhisperFullDefaultParamsDelegate>(module, "whisper_full_default_params");
        fullDecode = GetRequiredExport<WhisperFullDelegate>(module, "whisper_full");
        fullNSegments = GetRequiredExport<WhisperFullNSegmentsDelegate>(module, "whisper_full_n_segments");
        fullGetSegmentText = GetRequiredExport<WhisperFullGetSegmentTextDelegate>(module, "whisper_full_get_segment_text");
        fullGetSegmentNoSpeechProb = TryGetExport<WhisperFullGetSegmentNoSpeechProbDelegate>(module, "whisper_full_get_segment_no_speech_prob");
        freeContext = GetRequiredExport<WhisperFreeDelegate>(module, "whisper_free");

        var audioLayers = GetRequiredExport<WhisperModelAudioLayersDelegate>(module, "whisper_model_n_audio_layer");
        pcmToMel = GetRequiredExport<WhisperPcmToMelDelegate>(module, "whisper_pcm_to_mel");
        detectLanguage = GetRequiredExport<WhisperLangAutoDetectDelegate>(module, "whisper_lang_auto_detect");
        languageId = GetRequiredExport<WhisperLangIdDelegate>(module, "whisper_lang_id");
        maxLanguageId = GetRequiredExport<WhisperLangMaxIdDelegate>(module, "whisper_lang_max_id");

        VerifyAbiLayout();

        // Without a graphics card whisper.cpp goes on with the processor and says nothing.
        useGpu = useGpu && CountGpus() != 0;
        if (requireGpu && !useGpu)
        {
            throw new InvalidOperationException("whisper_init_failed");
        }

        var ctxParams = contextDefaultParams();
        ctxParams.UseGpu = useGpu ? (byte)1 : (byte)0;
        ctxParams.FlashAttn = 1;
        ctxParams.GpuDevice = !useGpu ? 0 : gpuDevice >= 0 ? gpuDevice : FindPreferredGpu();

        context = initFromFile(modelPath, ctxParams);
        if (context != IntPtr.Zero)
        {
            UsingGpu = useGpu;
            shortWindow = audioLayers(context) <= LayersOfSmall;
            return;
        }

        if (useGpu && !requireGpu)
        {
            // Automatic safe fallback to CPU if Vulkan/GPU init fails on this machine.
            ctxParams = contextDefaultParams();
            ctxParams.UseGpu = 0;
            ctxParams.FlashAttn = 1;
            ctxParams.GpuDevice = 0;
            context = initFromFile(modelPath, ctxParams);
            if (context != IntPtr.Zero)
            {
                UsingGpu = false;
                shortWindow = audioLayers(context) <= LayersOfSmall;
                return;
            }
        }

        throw new InvalidOperationException("whisper_init_failed");
    }

    /// <summary>Transcribes in-memory 16 kHz mono float32 PCM audio. Never writes to disk.</summary>
    internal string Transcribe(float[] pcm16kMono, string language, int threads, string? vadModelPath = null, string? initialPrompt = null, bool partial = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (pcm16kMono is null || pcm16kMono.Length == 0)
        {
            return string.Empty;
        }

        var fullParams = fullDefaultParams(SamplingGreedy);
        fullParams.Threads = Math.Clamp(threads, 1, Math.Max(1, Environment.ProcessorCount));
        fullParams.Translate = 0;
        fullParams.NoContext = 1;
        fullParams.NoTimestamps = 1;
        fullParams.SingleSegment = 0;
        fullParams.PrintSpecial = 0;
        fullParams.PrintProgress = 0;
        fullParams.PrintRealtime = 0;
        fullParams.PrintTimestamps = 0;
        fullParams.DetectLanguage = 0;
        fullParams.SuppressBlank = 1;
        fullParams.SuppressNst = 1;
        fullParams.NoSpeechThreshold = 0.6f;
        if (partial && shortWindow)
        {
            // Whisper always encodes 30 s (1500 steps of 20 ms). For live text what has been said is enough, with room
            // to spare: below about 10 s it starts to invent words. The final text keeps it all: a quiet phrase needs it.
            fullParams.AudioContext = Math.Clamp((pcm16kMono.Length / 320) + 128, 512, 1500);
        }

        if (partial)
        {
            // A doubtful piece is not worth up to five more tries: the next one arrives in a moment.
            fullParams.TemperatureIncrement = 0f;
        }

        IntPtr languagePtr = IntPtr.Zero;
        IntPtr vadPathPtr = IntPtr.Zero;
        IntPtr promptPtr = IntPtr.Zero;
        GCHandle pcmPin = default;
        try
        {
            string effectiveLanguage = string.IsNullOrWhiteSpace(language) ? "auto" : language.Trim().ToLowerInvariant();
            if (effectiveLanguage is "auto-es" or "auto-en")
            {
                effectiveLanguage = ChooseLanguage(pcm16kMono, effectiveLanguage[5..], fullParams.Threads);
            }

            languagePtr = Marshal.StringToCoTaskMemUTF8(effectiveLanguage);
            fullParams.Language = languagePtr;

            if (!string.IsNullOrWhiteSpace(initialPrompt))
            {
                promptPtr = Marshal.StringToCoTaskMemUTF8(initialPrompt);
                fullParams.InitialPrompt = promptPtr;
            }

            if (!string.IsNullOrWhiteSpace(vadModelPath) && File.Exists(vadModelPath))
            {
                vadPathPtr = Marshal.StringToCoTaskMemUTF8(vadModelPath);
                fullParams.Vad = 1;
                fullParams.VadModelPath = vadPathPtr;
            }
            else
            {
                fullParams.Vad = 0;
                fullParams.VadModelPath = IntPtr.Zero;
            }

            pcmPin = GCHandle.Alloc(pcm16kMono, GCHandleType.Pinned);
            int status = fullDecode(context, fullParams, pcmPin.AddrOfPinnedObject(), pcm16kMono.Length);
            if (status != 0)
            {
                throw new InvalidOperationException($"whisper_full_failed:{status}");
            }

            int segments = fullNSegments(context);
            if (segments <= 0)
            {
                return string.Empty;
            }

            var builder = new StringBuilder();
            for (int i = 0; i < segments; i++)
            {
                if (fullGetSegmentNoSpeechProb is not null)
                {
                    float noSpeech = fullGetSegmentNoSpeechProb(context, i);
                    if (float.IsFinite(noSpeech) && noSpeech >= 0.90f)
                    {
                        continue;
                    }
                }

                IntPtr textPtr = fullGetSegmentText(context, i);
                if (textPtr == IntPtr.Zero)
                {
                    continue;
                }

                string segment = (Marshal.PtrToStringUTF8(textPtr) ?? string.Empty).Trim();
                if (segment.Length == 0)
                {
                    continue;
                }

                if (builder.Length > 0)
                {
                    builder.Append(' ');
                }

                builder.Append(segment);
            }

            return builder.ToString();
        }
        finally
        {
            if (pcmPin.IsAllocated)
            {
                pcmPin.Free();
            }

            if (languagePtr != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(languagePtr);
            }

            if (promptPtr != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(promptPtr);
            }

            if (vadPathPtr != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(vadPathPtr);
            }
        }
    }

    /// <summary>Spanish or English: the expected one, unless the other is clearly what is heard.</summary>
    string ChooseLanguage(float[] pcm16kMono, string expected, int threads)
    {
        string other = expected == "es" ? "en" : "es";
        var probabilities = new float[maxLanguageId() + 1];
        int expectedId = languageId(expected), otherId = languageId(other);
        return pcmToMel(context, pcm16kMono, pcm16kMono.Length, threads) == 0
            && detectLanguage(context, 0, threads, probabilities) >= 0
            && probabilities[otherId] > 0.5f
            && probabilities[otherId] > probabilities[expectedId] * 2f
                ? other
                : expected;
    }

    /// <summary>Adapters whisper.cpp can use; -1 when this build cannot tell.</summary>
    static int CountGpus()
    {
        var count = TryGetExport<GgmlDevCountDelegate>(ggmlModule, "ggml_backend_dev_count");
        var get = TryGetExport<GgmlDevGetDelegate>(ggmlModule, "ggml_backend_dev_get");
        var type = TryGetExport<GgmlDevTypeDelegate>(baseModule, "ggml_backend_dev_type");
        if (count is null || get is null || type is null)
        {
            return -1;
        }

        int found = 0;
        for (nuint i = 0; i < count(); i++)
        {
            IntPtr device = get(i);
            if (device != IntPtr.Zero && type(device) is 1 or 2)
            {
                found++;
            }
        }

        return found;
    }

    /// <summary>First discrete adapter, as an index in whisper.cpp's own GPU numbering; 0 if there is none.
    /// That numbering includes integrated GPUs, which ggml reports as a separate device type.</summary>
    static int FindPreferredGpu()
    {
        var count = TryGetExport<GgmlDevCountDelegate>(ggmlModule, "ggml_backend_dev_count");
        var get = TryGetExport<GgmlDevGetDelegate>(ggmlModule, "ggml_backend_dev_get");
        var type = TryGetExport<GgmlDevTypeDelegate>(baseModule, "ggml_backend_dev_type");
        if (count is null || get is null || type is null)
        {
            return 0;
        }

        const int discreteGpu = 1; // GGML_BACKEND_DEVICE_TYPE_GPU
        const int integratedGpu = 2; // GGML_BACKEND_DEVICE_TYPE_IGPU
        int gpuIndex = 0;
        for (nuint i = 0; i < count(); i++)
        {
            IntPtr device = get(i);
            int kind = device == IntPtr.Zero ? 0 : type(device);
            if (kind == discreteGpu)
            {
                return gpuIndex;
            }

            if (kind == integratedGpu)
            {
                gpuIndex++;
            }
        }

        return 0;
    }

    void VerifyAbiLayout()
    {
        // Sanity-check key defaults against verified whisper.cpp b5454 x64 layout
        // (sizeof(whisper_context_params)=48, sizeof(whisper_full_params)=304).
        var ctx = contextDefaultParams();
        var full = fullDefaultParams(SamplingGreedy);
        string? defaultLang = full.Language != IntPtr.Zero ? Marshal.PtrToStringUTF8(full.Language) : null;
        if (ctx.UseGpu > 1
            || full.Threads < 1
            || full.Threads > 1024
            || !string.Equals(defaultLang, "en", StringComparison.Ordinal)
            || !float.IsFinite(full.NoSpeechThreshold)
            || full.NoSpeechThreshold < 0.1f
            || full.NoSpeechThreshold > 0.99f
            || full.TemperatureIncrement is not (> 0.19f and < 0.21f))
        {
            throw new InvalidDataException("whisper_abi_mismatch");
        }
    }

    static IntPtr InitializeModules(string directory, string whisperDllPath, bool useGpu)
    {
        lock (InitLock)
        {
            SetDefaultDllDirectories(0x1000 | 0x400);
            AddDllDirectory(directory);

            if (baseModule == IntPtr.Zero)
            {
                string basePath = Path.Combine(directory, "ggml-base.dll");
                if (File.Exists(basePath))
                {
                    baseModule = NativeLibrary.Load(basePath);
                }
            }

            if (ggmlModule == IntPtr.Zero)
            {
                string ggmlPath = Path.Combine(directory, "ggml.dll");
                if (File.Exists(ggmlPath))
                {
                    ggmlModule = NativeLibrary.Load(ggmlPath);
                }
            }

            if (whisperModule == IntPtr.Zero)
            {
                whisperModule = NativeLibrary.Load(whisperDllPath);
                loadedDirectory = directory;
            }
            else if (!string.Equals(loadedDirectory, directory, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("whisper_directory_mismatch");
            }

            if (!logCallbackInstalled)
            {
                var setLog = TryGetExport<WhisperLogSetDelegate>(whisperModule, "whisper_log_set");
                setLog?.Invoke(SilentLogCallback, IntPtr.Zero);
                logCallbackInstalled = true;
            }

            if (!backendsLoaded && ggmlModule != IntPtr.Zero)
            {
                LoadGgmlBackends(ggmlModule, directory, useGpu);
                backendsLoaded = true;
            }

            return whisperModule;
        }
    }

    static void LoadGgmlBackends(IntPtr ggml, string directory, bool useGpu)
    {
        if (!useGpu)
        {
            var loadOne = TryGetExport<GgmlBackendLoadDelegate>(ggml, "ggml_backend_load");
            if (loadOne is not null)
            {
                string? best = null;
                int bestScore = 0;
                foreach (string path in Directory.EnumerateFiles(directory, "ggml-cpu-*.dll").Order(StringComparer.Ordinal))
                {
                    IntPtr candidate = NativeLibrary.Load(path);
                    try
                    {
                        if (!NativeLibrary.TryGetExport(candidate, "ggml_backend_score", out IntPtr scorePtr))
                        {
                            continue;
                        }

                        int score = Marshal.GetDelegateForFunctionPointer<GgmlBackendScoreDelegate>(scorePtr)();
                        if (score > bestScore)
                        {
                            bestScore = score;
                            best = path;
                        }
                    }
                    finally
                    {
                        NativeLibrary.Free(candidate);
                    }
                }

                if (best is not null && loadOne(best) != IntPtr.Zero)
                {
                    return;
                }
            }
        }

        var loadAll = TryGetExport<GgmlBackendLoadAllFromPathDelegate>(ggml, "ggml_backend_load_all_from_path");
        loadAll?.Invoke(directory);
    }

    static T GetRequiredExport<T>(IntPtr module, string name) where T : Delegate
    {
        if (!NativeLibrary.TryGetExport(module, name, out IntPtr ptr))
        {
            throw new EntryPointNotFoundException($"Missing whisper.dll export: {name}");
        }

        return Marshal.GetDelegateForFunctionPointer<T>(ptr);
    }

    static T? TryGetExport<T>(IntPtr module, string name) where T : Delegate =>
        NativeLibrary.TryGetExport(module, name, out IntPtr ptr)
            ? Marshal.GetDelegateForFunctionPointer<T>(ptr)
            : null;

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        if (context != IntPtr.Zero)
        {
            freeContext(context);
            context = IntPtr.Zero;
        }
    }

    // Verified against whisper.cpp b5454 x64 (sizeof = 48).
    [StructLayout(LayoutKind.Explicit, Size = 48)]
    internal struct WhisperContextParams
    {
        [FieldOffset(0)] public byte UseGpu;
        [FieldOffset(1)] public byte FlashAttn;
        [FieldOffset(4)] public int GpuDevice;
    }

    // Verified against whisper.cpp b5454 x64 (sizeof = 304).
    [StructLayout(LayoutKind.Explicit, Size = 304)]
    internal struct WhisperFullParams
    {
        [FieldOffset(4)] public int Threads;
        [FieldOffset(20)] public byte Translate;
        [FieldOffset(21)] public byte NoContext;
        [FieldOffset(22)] public byte NoTimestamps;
        [FieldOffset(23)] public byte SingleSegment;
        [FieldOffset(24)] public byte PrintSpecial;
        [FieldOffset(25)] public byte PrintProgress;
        [FieldOffset(26)] public byte PrintRealtime;
        [FieldOffset(27)] public byte PrintTimestamps;
        [FieldOffset(56)] public int AudioContext;
        [FieldOffset(72)] public IntPtr InitialPrompt;
        [FieldOffset(104)] public IntPtr Language;
        [FieldOffset(112)] public byte DetectLanguage;
        [FieldOffset(113)] public byte SuppressBlank;
        [FieldOffset(114)] public byte SuppressNst;
        [FieldOffset(128)] public float TemperatureIncrement;
        [FieldOffset(140)] public float NoSpeechThreshold;
        [FieldOffset(268)] public byte Vad;
        [FieldOffset(272)] public IntPtr VadModelPath;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void WhisperLogCallback(int level, IntPtr text, IntPtr userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void WhisperLogSetDelegate(WhisperLogCallback callback, IntPtr userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate WhisperContextParams WhisperContextDefaultParamsDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate IntPtr WhisperInitFromFileWithParamsDelegate([MarshalAs(UnmanagedType.LPUTF8Str)] string pathModel, WhisperContextParams parameters);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate WhisperFullParams WhisperFullDefaultParamsDelegate(int strategy);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int WhisperFullDelegate(IntPtr ctx, WhisperFullParams parameters, IntPtr samples, int nSamples);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int WhisperFullNSegmentsDelegate(IntPtr ctx);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate IntPtr WhisperFullGetSegmentTextDelegate(IntPtr ctx, int iSegment);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate float WhisperFullGetSegmentNoSpeechProbDelegate(IntPtr ctx, int iSegment);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void WhisperFreeDelegate(IntPtr ctx);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int WhisperModelAudioLayersDelegate(IntPtr ctx);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int WhisperPcmToMelDelegate(IntPtr ctx, float[] samples, int nSamples, int nThreads);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int WhisperLangAutoDetectDelegate(IntPtr ctx, int offsetMs, int nThreads, [Out] float[] langProbs);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int WhisperLangIdDelegate([MarshalAs(UnmanagedType.LPUTF8Str)] string lang);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int WhisperLangMaxIdDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int GgmlBackendScoreDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate IntPtr GgmlBackendLoadDelegate([MarshalAs(UnmanagedType.LPUTF8Str)] string path);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate nuint GgmlDevCountDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate IntPtr GgmlDevGetDelegate(nuint index);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int GgmlDevTypeDelegate(IntPtr device);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void GgmlBackendLoadAllFromPathDelegate([MarshalAs(UnmanagedType.LPUTF8Str)] string dirPath);

    [DllImport("kernel32.dll")]
    static extern bool SetDefaultDllDirectories(uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr AddDllDirectory(string path);
}
