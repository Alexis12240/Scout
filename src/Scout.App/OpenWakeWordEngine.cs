using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using Scout.Core;

namespace Scout;

/// <summary>Self-contained neural wake-word engine implementing <see cref="IWakeWordEngine"/> for
/// openWakeWord ONNX pipelines (<c>melspectrogram.onnx</c> -&gt; <c>embedding_model.onnx</c> -&gt;
/// phrase classifier heads such as <c>hey_scout.onnx</c> and <c>oye_scout.onnx</c>) under
/// <c>ModelsDirectory/wakeword/</c>. Dynamically probes <c>Microsoft.ML.OnnxRuntime</c> via
/// reflection with zero hard NuGet dependency, and falls back cleanly when models or runtime are
/// not installed yet.</summary>
public sealed class OpenWakeWordEngine : IWakeWordEngine, IDisposable
{
    public const string SubdirectoryName = "wakeword";
    public const string MelSpectrogramFileName = "melspectrogram.onnx";
    public const string EmbeddingModelFileName = "embedding_model.onnx";

    public static readonly string[] DefaultPhraseHeadFileNames =
    [
        "hey_scout.onnx",
        "oye_scout.onnx"
    ];

    const int ChunkSamples = 1280; // 80 ms at 16 kHz (standard openWakeWord step)
    const int MelBins = 32;
    const int MelWindowFrames = 76;
    const int EmbeddingDim = 96;
    const int EmbeddingWindowFrames = 16;
    const int SpeakerWindowSamples = 24000; // 1.5 s rolling buffer for speaker verification

    public const float DefaultMinSpeakerMatchThreshold = 0.58f;

    readonly object sync = new();
    readonly IWakeWordEngine? fallbackEngine;
    readonly OpenWakeWordOnnxPipeline? pipeline;
    readonly BoundedPcmRingBuffer recentAudio = new(SpeakerWindowSamples);
    SpeakerVoiceprintProfile? speakerVoiceprint;
    float minSpeakerMatchThreshold;
    bool disposed;

    public OpenWakeWordEngine(
        string? modelsDirectory = null,
        IWakeWordEngine? fallbackEngine = null,
        SpeakerVoiceprintProfile? speakerVoiceprint = null,
        float minSpeakerMatchThreshold = DefaultMinSpeakerMatchThreshold)
    {
        this.fallbackEngine = fallbackEngine;
        this.speakerVoiceprint = speakerVoiceprint is { IsValid: true } ? speakerVoiceprint : null;
        this.minSpeakerMatchThreshold = float.IsFinite(minSpeakerMatchThreshold)
            ? Math.Clamp(minSpeakerMatchThreshold, 0.10f, 0.95f)
            : DefaultMinSpeakerMatchThreshold;
        WakeWordDirectory = ResolveWakeWordDirectory(modelsDirectory);
        PhraseHeadPaths = DiscoverPhraseHeads(modelsDirectory);

        if (!IsModelAvailable(modelsDirectory))
        {
            FallbackReason = "models_not_found";
            return;
        }

        string melPath = Path.Combine(WakeWordDirectory!, MelSpectrogramFileName);
        string embPath = Path.Combine(WakeWordDirectory!, EmbeddingModelFileName);

        if (OpenWakeWordOnnxPipeline.TryCreate(
                WakeWordDirectory!,
                melPath,
                embPath,
                PhraseHeadPaths,
                out OpenWakeWordOnnxPipeline? created,
                out string? failureReason)
            && created is not null)
        {
            pipeline = created;
            IsUsingOnnxModels = true;
            FallbackReason = null;
        }
        else
        {
            FallbackReason = failureReason ?? "onnx_runtime_unavailable";
        }
    }

    public bool IsUsingOnnxModels { get; }
    public string? WakeWordDirectory { get; }
    public IReadOnlyList<string> PhraseHeadPaths { get; }
    public string? FallbackReason { get; }
    public string? LastDetectedPhrase { get; private set; }
    public float LastSpeakerMatchScore { get; private set; }

    /// <summary>Optional text-independent speaker voiceprint gate applied to ONNX KWS triggers
    /// so even neural phrase heads verify the enrolled speaker's identity.</summary>
    public SpeakerVoiceprintProfile? SpeakerVoiceprint
    {
        get
        {
            lock (sync)
            {
                return speakerVoiceprint;
            }
        }
        set
        {
            lock (sync)
            {
                speakerVoiceprint = value is { IsValid: true } ? value : null;
            }
        }
    }

    public float MinSpeakerMatchThreshold
    {
        get
        {
            lock (sync)
            {
                return minSpeakerMatchThreshold;
            }
        }
        set
        {
            lock (sync)
            {
                minSpeakerMatchThreshold = float.IsFinite(value)
                    ? Math.Clamp(value, 0.10f, 0.95f)
                    : DefaultMinSpeakerMatchThreshold;
            }
        }
    }

    /// <summary>Gently adapts the attached speaker voiceprint memory from a verified 16 kHz clip.</summary>
    public bool TryAdaptSpeakerMemory(
        ReadOnlySpan<float> pcm16kMono,
        float alpha = SpeakerVoiceprintProfile.DefaultAdaptationAlpha)
    {
        lock (sync)
        {
            if (speakerVoiceprint is not { IsValid: true })
            {
                return false;
            }

            if (!SpeakerVoiceprintExtractor.TryExtractEmbedding(pcm16kMono, out float[]? embedding)
                || embedding is null)
            {
                return false;
            }

            return speakerVoiceprint.Adapt(embedding, alpha);
        }
    }

    /// <summary>Applies the optional speaker-voiceprint verification gate to a raw ONNX KWS score
    /// using the provided 16 kHz mono speech window.</summary>
    public float ApplySpeakerVerificationGate(float kwsScore, ReadOnlySpan<float> recentPcm16k)
    {
        lock (sync)
        {
            return ApplySpeakerVerificationGateLocked(kwsScore, recentPcm16k);
        }
    }

    public string EngineId => IsUsingOnnxModels
        ? "openwakeword-onnx-v1"
        : (fallbackEngine is not null
            ? $"openwakeword-fallback:{fallbackEngine.EngineId}"
            : "openwakeword-unavailable");

    /// <summary>Resolves the <c>wakeword/</c> model directory under <paramref name="modelsDir"/>.</summary>
    public static string? ResolveWakeWordDirectory(string? modelsDir)
    {
        if (string.IsNullOrWhiteSpace(modelsDir))
        {
            return null;
        }

        string trimmed = Path.GetFullPath(modelsDir.Trim());
        string leaf = Path.GetFileName(trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.Equals(leaf, SubdirectoryName, StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        return Path.Combine(trimmed, SubdirectoryName);
    }

    /// <summary>Returns true when <c>melspectrogram.onnx</c>, <c>embedding_model.onnx</c>, and at least
    /// one phrase head (<c>hey_scout.onnx</c> or <c>oye_scout.onnx</c>) exist in
    /// <c>modelsDir/wakeword/</c>.</summary>
    public static bool IsModelAvailable(string? modelsDir)
    {
        string? wakeDir = ResolveWakeWordDirectory(modelsDir);
        if (string.IsNullOrWhiteSpace(wakeDir) || !Directory.Exists(wakeDir))
        {
            return false;
        }

        string melPath = Path.Combine(wakeDir, MelSpectrogramFileName);
        string embPath = Path.Combine(wakeDir, EmbeddingModelFileName);
        if (!File.Exists(melPath) || !File.Exists(embPath))
        {
            return false;
        }

        return DiscoverPhraseHeads(wakeDir).Count > 0;
    }

    /// <summary>Discovers installed phrase-head ONNX models (<c>hey_scout.onnx</c>, <c>oye_scout.onnx</c>)
    /// in <c>modelsDir/wakeword/</c>.</summary>
    public static IReadOnlyList<string> DiscoverPhraseHeads(string? modelsDir)
    {
        string? wakeDir = ResolveWakeWordDirectory(modelsDir);
        if (string.IsNullOrWhiteSpace(wakeDir) || !Directory.Exists(wakeDir))
        {
            return Array.Empty<string>();
        }

        var heads = new List<string>(DefaultPhraseHeadFileNames.Length);
        for (int i = 0; i < DefaultPhraseHeadFileNames.Length; i++)
        {
            string candidate = Path.Combine(wakeDir, DefaultPhraseHeadFileNames[i]);
            if (File.Exists(candidate))
            {
                heads.Add(candidate);
            }
        }

        return heads;
    }

    public float EvaluateFrame(ReadOnlySpan<float> pcm16kMono)
    {
        if (pcm16kMono.IsEmpty)
        {
            return 0f;
        }

        lock (sync)
        {
            if (disposed)
            {
                return 0f;
            }

            if (pipeline is not null)
            {
                recentAudio.Write(pcm16kMono);
                try
                {
                    float score = pipeline.Evaluate(pcm16kMono, out string? detectedPhrase);
                    if (detectedPhrase is not null)
                    {
                        LastDetectedPhrase = detectedPhrase;
                    }

                    float clamped = float.IsFinite(score) ? Math.Clamp(score, 0f, 1f) : 0f;
                    if (clamped > 0.35f && speakerVoiceprint is { IsValid: true })
                    {
                        float[] window = recentAudio.Snapshot();
                        try
                        {
                            clamped = ApplySpeakerVerificationGateLocked(clamped, window);
                        }
                        finally
                        {
                            if (window.Length > 0)
                            {
                                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(window.AsSpan()));
                            }
                        }
                    }

                    return clamped;
                }
                catch
                {
                    // Fall back safely if runtime inference fails on a frame.
                }
            }

            return fallbackEngine is not null
                ? fallbackEngine.EvaluateFrame(pcm16kMono)
                : 0f;
        }
    }

    float ApplySpeakerVerificationGateLocked(float kwsScore, ReadOnlySpan<float> recentPcm16k)
    {
        float clampedKws = float.IsFinite(kwsScore) ? Math.Clamp(kwsScore, 0f, 1f) : 0f;
        if (speakerVoiceprint is not { IsValid: true })
        {
            return clampedKws;
        }

        if (clampedKws <= 0f)
        {
            LastSpeakerMatchScore = 0f;
            return 0f;
        }

        if (!SpeakerVoiceprintExtractor.TryExtractEmbedding(recentPcm16k, out float[]? embedding)
            || embedding is null)
        {
            LastSpeakerMatchScore = 0f;
            return 0f;
        }

        float speakerScore = speakerVoiceprint.ScoreSpeakerMatch(embedding);
        LastSpeakerMatchScore = speakerScore;

        if (speakerScore < minSpeakerMatchThreshold)
        {
            return Math.Clamp(clampedKws * 0.35f * speakerScore, 0f, 1f);
        }

        return Math.Clamp((0.75f * clampedKws) + (0.25f * speakerScore), 0f, 1f);
    }

    public void Reset()
    {
        lock (sync)
        {
            LastDetectedPhrase = null;
            LastSpeakerMatchScore = 0f;
            recentAudio.ClearAndZero();
            pipeline?.Reset();
            fallbackEngine?.Reset();
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            recentAudio.ClearAndZero();
            pipeline?.Dispose();
            if (fallbackEngine is IDisposable disposableFallback)
            {
                disposableFallback.Dispose();
            }
        }
    }

    /// <summary>Zero-hard-dependency reflection pipeline for <c>Microsoft.ML.OnnxRuntime</c>.</summary>
    sealed class OpenWakeWordOnnxPipeline : IDisposable
    {
        readonly MethodInfo runMethod;
        readonly MethodInfo createFromTensorMethod;
        readonly Type denseTensorFloatType;
        readonly OnnxStage melStage;
        readonly OnnxStage embeddingStage;
        readonly List<(string Phrase, OnnxStage Stage)> phraseHeads;

        readonly float[] pcmAccum = new float[ChunkSamples];
        readonly float[] melRing = new float[MelWindowFrames * MelBins];
        readonly float[] embeddingRing = new float[EmbeddingWindowFrames * EmbeddingDim];
        readonly int[] pcmDims = [1, ChunkSamples];
        readonly int[] melDims = [1, MelWindowFrames, MelBins, 1];
        readonly int[] embDims = [1, EmbeddingWindowFrames, EmbeddingDim];

        int pcmAccumCount;
        int melFramesFilled;
        int embeddingFramesFilled;

        OpenWakeWordOnnxPipeline(
            MethodInfo runMethod,
            MethodInfo createFromTensorMethod,
            Type denseTensorFloatType,
            OnnxStage melStage,
            OnnxStage embeddingStage,
            List<(string Phrase, OnnxStage Stage)> phraseHeads)
        {
            this.runMethod = runMethod;
            this.createFromTensorMethod = createFromTensorMethod;
            this.denseTensorFloatType = denseTensorFloatType;
            this.melStage = melStage;
            this.embeddingStage = embeddingStage;
            this.phraseHeads = phraseHeads;
        }

        internal static bool TryCreate(
            string wakeDir,
            string melPath,
            string embPath,
            IReadOnlyList<string> headPaths,
            out OpenWakeWordOnnxPipeline? pipeline,
            out string? failureReason)
        {
            pipeline = null;
            failureReason = null;

            Assembly? ortAsm = TryLoadOnnxRuntimeAssembly(wakeDir);
            if (ortAsm is null)
            {
                failureReason = "onnx_runtime_unavailable";
                return false;
            }

            OnnxStage? melStage = null;
            OnnxStage? embStage = null;
            var loadedHeads = new List<(string Phrase, OnnxStage Stage)>(headPaths.Count);

            try
            {
                Type? sessionType = ortAsm.GetType("Microsoft.ML.OnnxRuntime.InferenceSession");
                Type? namedOnnxValueType = ortAsm.GetType("Microsoft.ML.OnnxRuntime.NamedOnnxValue");
                Type? denseTensorOpen = ortAsm.GetType("Microsoft.ML.OnnxRuntime.Tensors.DenseTensor`1");
                if (sessionType is null || namedOnnxValueType is null || denseTensorOpen is null)
                {
                    failureReason = "onnx_runtime_incompatible";
                    return false;
                }

                Type denseTensorFloat = denseTensorOpen.MakeGenericType(typeof(float));
                MethodInfo? createMethod = null;
                foreach (MethodInfo m in namedOnnxValueType.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (m.Name == "CreateFromTensor" && m.IsGenericMethodDefinition && m.GetParameters().Length == 2)
                    {
                        createMethod = m.MakeGenericMethod(typeof(float));
                        break;
                    }
                }

                MethodInfo? runMethod = null;
                foreach (MethodInfo m in sessionType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (m.Name == "Run" && m.GetParameters().Length == 1)
                    {
                        runMethod = m;
                        break;
                    }
                }

                if (createMethod is null || runMethod is null)
                {
                    failureReason = "onnx_runtime_incompatible";
                    return false;
                }

                melStage = OnnxStage.TryLoad(sessionType, melPath);
                embStage = OnnxStage.TryLoad(sessionType, embPath);
                if (melStage is null || embStage is null)
                {
                    failureReason = "onnx_session_init_failed";
                    DisposeAll(melStage, embStage, loadedHeads);
                    return false;
                }

                for (int i = 0; i < headPaths.Count; i++)
                {
                    OnnxStage? head = OnnxStage.TryLoad(sessionType, headPaths[i]);
                    if (head is not null)
                    {
                        string phraseName = Path.GetFileNameWithoutExtension(headPaths[i]).Replace('_', ' ');
                        loadedHeads.Add((phraseName, head));
                    }
                }

                if (loadedHeads.Count == 0)
                {
                    failureReason = "onnx_phrase_heads_failed";
                    DisposeAll(melStage, embStage, loadedHeads);
                    return false;
                }

                pipeline = new OpenWakeWordOnnxPipeline(
                    runMethod,
                    createMethod,
                    denseTensorFloat,
                    melStage,
                    embStage,
                    loadedHeads);
                return true;
            }
            catch
            {
                DisposeAll(melStage, embStage, loadedHeads);
                failureReason = "onnx_session_init_failed";
                return false;
            }
        }

        internal float Evaluate(ReadOnlySpan<float> pcm16kMono, out string? detectedPhrase)
        {
            detectedPhrase = null;
            float bestScore = 0f;
            int offset = 0;

            while (offset < pcm16kMono.Length)
            {
                int needed = ChunkSamples - pcmAccumCount;
                int take = Math.Min(needed, pcm16kMono.Length - offset);
                pcm16kMono.Slice(offset, take).CopyTo(pcmAccum.AsSpan(pcmAccumCount, take));
                pcmAccumCount += take;
                offset += take;

                if (pcmAccumCount < ChunkSamples)
                {
                    break;
                }

                pcmAccumCount = 0;
                float chunkScore = RunStep(out string? phrase);
                if (chunkScore > bestScore)
                {
                    bestScore = chunkScore;
                    detectedPhrase = phrase;
                }
            }

            return bestScore;
        }

        float RunStep(out string? bestPhrase)
        {
            bestPhrase = null;

            // Stage 1: PCM [1, 1280] -> melspectrogram frames (typically 5 frames x 32 bins)
            // openWakeWord melspectrogram expects int16-scale float32 values (-32768..32767).
            float[] scaledPcm = new float[ChunkSamples];
            for (int i = 0; i < ChunkSamples; i++)
            {
                float s = float.IsFinite(pcmAccum[i]) ? Math.Clamp(pcmAccum[i], -1f, 1f) : 0f;
                scaledPcm[i] = s * 32767f;
            }

            float[]? melOut = RunSingleInputStage(melStage, scaledPcm, pcmDims);
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(scaledPcm.AsSpan()));
            if (melOut is null || melOut.Length < MelBins)
            {
                return 0f;
            }

            // openWakeWord mel transform: (mel / 10.0) + 2.0
            int newMelFrames = melOut.Length / MelBins;
            for (int f = 0; f < newMelFrames; f++)
            {
                Array.Copy(melRing, MelBins, melRing, 0, (MelWindowFrames - 1) * MelBins);
                int dstBase = (MelWindowFrames - 1) * MelBins;
                int srcBase = f * MelBins;
                for (int b = 0; b < MelBins; b++)
                {
                    melRing[dstBase + b] = (melOut[srcBase + b] / 10.0f) + 2.0f;
                }

                if (melFramesFilled < MelWindowFrames)
                {
                    melFramesFilled++;
                }
            }

            if (melFramesFilled < MelWindowFrames)
            {
                return 0f;
            }

            // Stage 2: mel window [1, 76, 32, 1] -> 96-dim speech embedding
            float[]? embOut = RunSingleInputStage(embeddingStage, melRing, melDims);
            if (embOut is null || embOut.Length < EmbeddingDim)
            {
                return 0f;
            }

            Array.Copy(embeddingRing, EmbeddingDim, embeddingRing, 0, (EmbeddingWindowFrames - 1) * EmbeddingDim);
            Array.Copy(embOut, 0, embeddingRing, (EmbeddingWindowFrames - 1) * EmbeddingDim, EmbeddingDim);
            if (embeddingFramesFilled < EmbeddingWindowFrames)
            {
                embeddingFramesFilled++;
            }

            if (embeddingFramesFilled < EmbeddingWindowFrames)
            {
                return 0f;
            }

            // Stage 3: embedding window [1, 16, 96] -> phrase classifier heads
            float maxScore = 0f;
            for (int i = 0; i < phraseHeads.Count; i++)
            {
                (string phrase, OnnxStage headStage) = phraseHeads[i];
                float[]? logits = RunSingleInputStage(headStage, embeddingRing, embDims);
                if (logits is { Length: > 0 } && float.IsFinite(logits[0]))
                {
                    float score = Math.Clamp(logits[0], 0f, 1f);
                    if (score > maxScore)
                    {
                        maxScore = score;
                        bestPhrase = phrase;
                    }
                }
            }

            return maxScore;
        }

        float[]? RunSingleInputStage(OnnxStage stage, float[] data, int[] dims)
        {
            object tensor = Activator.CreateInstance(
                denseTensorFloatType,
                new Memory<float>(data),
                dims)!;
            object namedVal = createFromTensorMethod.Invoke(null, [stage.InputName, tensor])!;
            Array inputs = Array.CreateInstance(namedVal.GetType(), 1);
            inputs.SetValue(namedVal, 0);

            using var results = runMethod.Invoke(stage.Session, [inputs]) as IDisposable;
            if (results is not System.Collections.IEnumerable enumerable)
            {
                return null;
            }

            foreach (object? item in enumerable)
            {
                if (item is null)
                {
                    continue;
                }

                MethodInfo? asEnumerable = item.GetType().GetMethod("AsEnumerable")?.MakeGenericMethod(typeof(float));
                if (asEnumerable?.Invoke(item, null) is IEnumerable<float> values)
                {
                    var list = new List<float>();
                    foreach (float v in values)
                    {
                        list.Add(v);
                    }

                    return list.ToArray();
                }
            }

            return null;
        }

        internal void Reset()
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(pcmAccum.AsSpan()));
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(melRing.AsSpan()));
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(embeddingRing.AsSpan()));
            pcmAccumCount = 0;
            melFramesFilled = 0;
            embeddingFramesFilled = 0;
        }

        public void Dispose()
        {
            Reset();
            DisposeAll(melStage, embeddingStage, phraseHeads);
        }

        static void DisposeAll(OnnxStage? mel, OnnxStage? emb, List<(string Phrase, OnnxStage Stage)> heads)
        {
            mel?.Dispose();
            emb?.Dispose();
            for (int i = 0; i < heads.Count; i++)
            {
                heads[i].Stage.Dispose();
            }

            heads.Clear();
        }

        static Assembly? TryLoadOnnxRuntimeAssembly(string wakeDir)
        {
            try
            {
                return Assembly.Load("Microsoft.ML.OnnxRuntime");
            }
            catch
            {
            }

            string[] probePaths =
            [
                Path.Combine(AppContext.BaseDirectory, "Microsoft.ML.OnnxRuntime.dll"),
                Path.Combine(wakeDir, "Microsoft.ML.OnnxRuntime.dll"),
                Path.Combine(AppContext.BaseDirectory, "runtime", "wakeword", "Microsoft.ML.OnnxRuntime.dll"),
                Path.Combine(AppContext.BaseDirectory, "runtime", "speech", "Microsoft.ML.OnnxRuntime.dll")
            ];

            for (int i = 0; i < probePaths.Length; i++)
            {
                if (File.Exists(probePaths[i]))
                {
                    try
                    {
                        return AssemblyLoadContext.Default.LoadFromAssemblyPath(probePaths[i]);
                    }
                    catch
                    {
                    }
                }
            }

            return null;
        }

        sealed class OnnxStage : IDisposable
        {
            internal IDisposable Session { get; }
            internal string InputName { get; }

            OnnxStage(IDisposable session, string inputName)
            {
                Session = session;
                InputName = inputName;
            }

            internal static OnnxStage? TryLoad(Type sessionType, string modelPath)
            {
                if (Activator.CreateInstance(sessionType, modelPath) is not IDisposable session)
                {
                    return null;
                }

                try
                {
                    var inputMeta = sessionType.GetProperty("InputMetadata")?.GetValue(session) as System.Collections.IDictionary;
                    if (inputMeta is null || inputMeta.Count == 0)
                    {
                        session.Dispose();
                        return null;
                    }

                    string? firstInput = null;
                    foreach (System.Collections.DictionaryEntry entry in inputMeta)
                    {
                        firstInput = entry.Key?.ToString();
                        break;
                    }

                    if (string.IsNullOrWhiteSpace(firstInput))
                    {
                        session.Dispose();
                        return null;
                    }

                    return new OnnxStage(session, firstInput);
                }
                catch
                {
                    session.Dispose();
                    return null;
                }
            }

            public void Dispose() => Session.Dispose();
        }
    }
}
