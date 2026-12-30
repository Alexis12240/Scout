using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using Scout.Core;

namespace Scout;

/// <summary>Real-time 16 kHz speech enhancement pre-stage wrapping an optional <c>fast-dpdfnet</c>
/// ONNX model (<c>dpdfnet_baseline.onnx</c>, <c>dpdfnet2.onnx</c>, or <c>dpdfnet4.onnx</c>) in the
/// 320-pt STFT domain (160-sample hop, 161 complex bins). Verifies model SHA-256 when pinned,
/// dynamically loads <c>Microsoft.ML.OnnxRuntime</c> only if provisioned, enforces an automatic
/// RTF watchdog (&gt; 0.25 bypass), and falls back cleanly to <see cref="SpectralGateSpeechEnhancer"/>
/// when the ONNX model or runtime is absent.</summary>
public sealed class FastDpdfNetEnhancer : ISpeechEnhancer
{
    public static readonly string[] KnownModelFileNames =
    [
        "dpdfnet_baseline.onnx",
        "dpdfnet2.onnx",
        "dpdfnet4.onnx"
    ];

    const int ConsecutiveOverBudgetLimit = 3;

    readonly object sync = new();
    readonly SpeechEnhancerOptions options;
    readonly Func<long> timestampProvider;
    readonly double invTimestampFrequency;
    readonly double maxRtfBudget;

    readonly SpectralGateSpeechEnhancer? fallbackEnhancer;
    readonly StftFrameProcessor? onnxStft;
    readonly StftFrameProcessor.SpectralFrameHandler? onnxSpectralHandler;
    readonly OnnxRuntimeBridge? onnxBridge;

    bool bypassedByRtf;
    int consecutiveOverBudgetCalls;
    long processedFrames;
    long processedSamples;
    long bypassedFrames;
    double lastRtf;
    double cumulativeRtf;
    long rtfSamples;
    double peakRtf;
    bool disposed;

    public FastDpdfNetEnhancer(
        SpeechEnhancerOptions? options = null,
        Func<long>? timestampProvider = null,
        long? timestampFrequency = null)
    {
        this.options = options ?? new SpeechEnhancerOptions();
        this.timestampProvider = timestampProvider ?? Stopwatch.GetTimestamp;
        long freq = timestampFrequency is > 0 ? timestampFrequency.Value : Stopwatch.Frequency;
        this.invTimestampFrequency = 1.0 / freq;
        this.maxRtfBudget = this.options.EffectiveMaxRtfBudget;

        if (!this.options.Enabled || this.options.Mode == SpeechEnhancerMode.Off)
        {
            FallbackReason = "disabled";
            return;
        }

        if (this.options.Mode == SpeechEnhancerMode.SpectralGate)
        {
            FallbackReason = "mode_spectral_gate";
            fallbackEnhancer = new SpectralGateSpeechEnhancer(
                this.options with { Mode = SpeechEnhancerMode.SpectralGate },
                this.timestampProvider,
                freq);
            return;
        }

        string? resolvedPath = ResolveModelPath(this.options.ModelPath);
        ResolvedModelPath = resolvedPath;

        if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
        {
            FallbackReason = "model_not_found";
            fallbackEnhancer = new SpectralGateSpeechEnhancer(
                this.options with { Mode = SpeechEnhancerMode.SpectralGate },
                this.timestampProvider,
                freq);
            return;
        }

        if (!string.IsNullOrWhiteSpace(this.options.ModelSha256)
            && !VerifyFileSha256(resolvedPath, this.options.ModelSha256))
        {
            FallbackReason = "model_sha256_mismatch";
            fallbackEnhancer = new SpectralGateSpeechEnhancer(
                this.options with { Mode = SpeechEnhancerMode.SpectralGate },
                this.timestampProvider,
                freq);
            return;
        }

        if (OnnxRuntimeBridge.TryCreate(resolvedPath, out OnnxRuntimeBridge? bridge, out string? failureReason)
            && bridge is not null)
        {
            onnxBridge = bridge;
            onnxStft = new StftFrameProcessor();
            onnxSpectralHandler = ProcessOnnxSpectralFrame;
            IsUsingOnnxModel = true;
            FallbackReason = null;
            return;
        }

        FallbackReason = failureReason ?? "onnx_runtime_unavailable";
        fallbackEnhancer = new SpectralGateSpeechEnhancer(
            this.options with { Mode = SpeechEnhancerMode.SpectralGate },
            this.timestampProvider,
            freq);
    }

    public bool IsUsingOnnxModel { get; }
    public string? ResolvedModelPath { get; }
    public string? FallbackReason { get; }

    public string EnhancerId
    {
        get
        {
            if (!options.Enabled || options.Mode == SpeechEnhancerMode.Off)
            {
                return "off";
            }

            if (IsUsingOnnxModel)
            {
                string fileName = Path.GetFileNameWithoutExtension(ResolvedModelPath ?? "dpdfnet");
                return $"fast-dpdfnet:{fileName}";
            }

            return fallbackEnhancer is not null
                ? $"fast-dpdfnet-fallback:{fallbackEnhancer.EnhancerId}"
                : "off";
        }
    }

    public bool IsActive
    {
        get
        {
            lock (sync)
            {
                if (disposed || !options.Enabled || options.Mode == SpeechEnhancerMode.Off || bypassedByRtf)
                {
                    return false;
                }

                if (IsUsingOnnxModel)
                {
                    return onnxBridge is not null;
                }

                return fallbackEnhancer?.IsActive ?? false;
            }
        }
    }

    public int ProcessInPlace(Span<float> pcm16kMono)
    {
        if (pcm16kMono.IsEmpty)
        {
            return 0;
        }

        lock (sync)
        {
            if (disposed || !options.Enabled || options.Mode == SpeechEnhancerMode.Off)
            {
                return pcm16kMono.Length;
            }

            if (bypassedByRtf)
            {
                bypassedFrames += Math.Max(1, pcm16kMono.Length / StftFrameProcessor.HopSize);
                return pcm16kMono.Length;
            }

            if (!IsUsingOnnxModel)
            {
                return fallbackEnhancer is not null
                    ? fallbackEnhancer.ProcessInPlace(pcm16kMono)
                    : pcm16kMono.Length;
            }

            long startTicks = timestampProvider();
            int count;
            try
            {
                count = onnxStft!.ProcessInPlace(pcm16kMono, onnxSpectralHandler);
            }
            catch
            {
                // Never stall or crash audio capture if native ONNX inference fails.
                bypassedByRtf = true;
                bypassedFrames += Math.Max(1, pcm16kMono.Length / StftFrameProcessor.HopSize);
                return pcm16kMono.Length;
            }

            long endTicks = timestampProvider();

            double elapsedSeconds = Math.Max(0d, (endTicks - startTicks) * invTimestampFrequency);
            double audioSeconds = (double)count / StftFrameProcessor.SampleRate;
            double rtf = audioSeconds > 0d ? elapsedSeconds / audioSeconds : 0d;

            processedSamples += count;
            lastRtf = rtf;
            cumulativeRtf += rtf;
            rtfSamples++;
            if (rtf > peakRtf)
            {
                peakRtf = rtf;
            }

            if (rtf > maxRtfBudget)
            {
                consecutiveOverBudgetCalls++;
                if (consecutiveOverBudgetCalls >= ConsecutiveOverBudgetLimit || rtf > (maxRtfBudget * 4.0d))
                {
                    bypassedByRtf = true;
                }
            }
            else
            {
                consecutiveOverBudgetCalls = 0;
            }

            return count;
        }
    }

    public void Reset()
    {
        lock (sync)
        {
            bypassedByRtf = false;
            consecutiveOverBudgetCalls = 0;
            onnxStft?.Reset();
            onnxBridge?.ResetState();
            fallbackEnhancer?.Reset();
        }
    }

    public SpeechEnhancerMetrics GetMetrics()
    {
        lock (sync)
        {
            if (!IsUsingOnnxModel && fallbackEnhancer is not null)
            {
                SpeechEnhancerMetrics inner = fallbackEnhancer.GetMetrics();
                return inner with
                {
                    EnhancerId = EnhancerId,
                    IsActive = !disposed && !bypassedByRtf && inner.IsActive,
                    BypassedByRtf = bypassedByRtf || inner.BypassedByRtf
                };
            }

            double avgRtf = rtfSamples > 0 ? cumulativeRtf / rtfSamples : 0d;
            bool active = !disposed
                && options.Enabled
                && options.Mode != SpeechEnhancerMode.Off
                && !bypassedByRtf
                && IsUsingOnnxModel;

            return new SpeechEnhancerMetrics(
                EnhancerId: EnhancerId,
                IsActive: active,
                BypassedByRtf: bypassedByRtf,
                ProcessedFrames: processedFrames,
                ProcessedSamples: processedSamples,
                BypassedFrames: bypassedFrames,
                LastRtf: lastRtf,
                AverageRtf: avgRtf,
                PeakRtf: peakRtf,
                EstimatedNoiseRms: 0f);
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
            onnxStft?.Reset();
            onnxBridge?.Dispose();
            fallbackEnhancer?.Dispose();
        }
    }

    public static string ComputeFileSha256Hex(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        using FileStream stream = File.OpenRead(filePath);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool VerifyFileSha256(string filePath, string expectedSha256Hex)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(expectedSha256Hex) || !File.Exists(filePath))
        {
            return false;
        }

        string trimmed = expectedSha256Hex.Trim();
        if (trimmed.Length != 64)
        {
            return false;
        }

        try
        {
            byte[] expectedBytes = Convert.FromHexString(trimmed);
            using FileStream stream = File.OpenRead(filePath);
            byte[] actualBytes = SHA256.HashData(stream);
            return CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
        }
        catch
        {
            return false;
        }
    }

    void ProcessOnnxSpectralFrame(Span<float> realBins, Span<float> imagBins)
    {
        processedFrames++;
        onnxBridge?.RunFrame(realBins, imagBins);
    }

    static string? ResolveModelPath(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            return Path.GetFullPath(configuredPath.Trim());
        }

        string baseDir = AppContext.BaseDirectory;
        string[] searchDirs =
        [
            Path.Combine(baseDir, "runtime", "speech"),
            Path.Combine(baseDir, "models", "speech"),
            Path.Combine(baseDir, "runtime")
        ];

        for (int d = 0; d < searchDirs.Length; d++)
        {
            string dir = searchDirs[d];
            if (!Directory.Exists(dir))
            {
                continue;
            }

            for (int f = 0; f < KnownModelFileNames.Length; f++)
            {
                string candidate = Path.Combine(dir, KnownModelFileNames[f]);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    /// <summary>Zero-compile-time-dependency reflection bridge for optional <c>Microsoft.ML.OnnxRuntime</c>.</summary>
    sealed class OnnxRuntimeBridge : IDisposable
    {
        const int Bins = StftFrameProcessor.FrequencyBins;

        readonly IDisposable session;
        readonly MethodInfo runMethod;
        readonly MethodInfo createFromTensorMethod;
        readonly Type denseTensorFloatType;
        readonly string specInputName;
        readonly string? stateInputName;
        readonly string specOutputName;
        readonly string? stateOutputName;
        readonly int[] specDims = [1, 1, Bins, 2];
        readonly int[]? stateDims;
        readonly float[] specBuffer = new float[Bins * 2];
        float[]? stateBuffer;

        OnnxRuntimeBridge(
            IDisposable session,
            MethodInfo runMethod,
            MethodInfo createFromTensorMethod,
            Type denseTensorFloatType,
            string specInputName,
            string? stateInputName,
            string specOutputName,
            string? stateOutputName,
            int[]? stateDims)
        {
            this.session = session;
            this.runMethod = runMethod;
            this.createFromTensorMethod = createFromTensorMethod;
            this.denseTensorFloatType = denseTensorFloatType;
            this.specInputName = specInputName;
            this.stateInputName = stateInputName;
            this.specOutputName = specOutputName;
            this.stateOutputName = stateOutputName;
            this.stateDims = stateDims;
            if (stateDims is not null)
            {
                int total = 1;
                for (int i = 0; i < stateDims.Length; i++)
                {
                    total = checked(total * Math.Max(1, stateDims[i]));
                }

                stateBuffer = new float[total];
            }
        }

        internal static bool TryCreate(string modelPath, out OnnxRuntimeBridge? bridge, out string? failureReason)
        {
            bridge = null;
            failureReason = null;

            Assembly? ortAsm = TryLoadOnnxRuntimeAssembly();
            if (ortAsm is null)
            {
                failureReason = "onnx_runtime_unavailable";
                return false;
            }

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
                object? sessionObj = Activator.CreateInstance(sessionType, modelPath);
                if (sessionObj is not IDisposable disposableSession)
                {
                    failureReason = "onnx_session_init_failed";
                    return false;
                }

                try
                {
                    var inputMeta = sessionType.GetProperty("InputMetadata")?.GetValue(sessionObj) as System.Collections.IDictionary;
                    var outputMeta = sessionType.GetProperty("OutputMetadata")?.GetValue(sessionObj) as System.Collections.IDictionary;
                    if (inputMeta is null || inputMeta.Count == 0 || outputMeta is null || outputMeta.Count == 0)
                    {
                        disposableSession.Dispose();
                        failureReason = "onnx_invalid_metadata";
                        return false;
                    }

                    string? specIn = null;
                    string? stateIn = null;
                    int[]? stateDimensions = null;

                    foreach (System.Collections.DictionaryEntry entry in inputMeta)
                    {
                        string name = entry.Key?.ToString() ?? string.Empty;
                        int[]? dims = entry.Value?.GetType().GetProperty("Dimensions")?.GetValue(entry.Value) as int[];
                        if (specIn is null && (name.Contains("spec", StringComparison.OrdinalIgnoreCase) || (dims is { Length: 4 })))
                        {
                            specIn = name;
                        }
                        else if (stateIn is null && name.Contains("state", StringComparison.OrdinalIgnoreCase))
                        {
                            stateIn = name;
                            stateDimensions = dims;
                        }
                    }

                    if (specIn is null)
                    {
                        foreach (System.Collections.DictionaryEntry entry in inputMeta)
                        {
                            specIn = entry.Key?.ToString();
                            break;
                        }
                    }

                    string? specOut = null;
                    string? stateOut = null;
                    foreach (System.Collections.DictionaryEntry entry in outputMeta)
                    {
                        string name = entry.Key?.ToString() ?? string.Empty;
                        if (specOut is null && !name.Contains("state", StringComparison.OrdinalIgnoreCase))
                        {
                            specOut = name;
                        }
                        else if (stateOut is null && name.Contains("state", StringComparison.OrdinalIgnoreCase))
                        {
                            stateOut = name;
                        }
                    }

                    if (specOut is null)
                    {
                        foreach (System.Collections.DictionaryEntry entry in outputMeta)
                        {
                            specOut = entry.Key?.ToString();
                            break;
                        }
                    }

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

                    if (specIn is null || specOut is null || createMethod is null || runMethod is null)
                    {
                        disposableSession.Dispose();
                        failureReason = "onnx_runtime_incompatible";
                        return false;
                    }

                    bridge = new OnnxRuntimeBridge(
                        disposableSession,
                        runMethod,
                        createMethod,
                        denseTensorFloat,
                        specIn,
                        stateIn,
                        specOut,
                        stateOut,
                        stateDimensions);
                    return true;
                }
                catch
                {
                    disposableSession.Dispose();
                    throw;
                }
            }
            catch
            {
                failureReason = "onnx_session_init_failed";
                return false;
            }
        }

        internal void RunFrame(Span<float> realBins, Span<float> imagBins)
        {
            for (int k = 0; k < Bins; k++)
            {
                specBuffer[k * 2] = realBins[k];
                specBuffer[(k * 2) + 1] = imagBins[k];
            }

            object specTensor = Activator.CreateInstance(
                denseTensorFloatType,
                new Memory<float>(specBuffer),
                new ReadOnlySpan<int>(specDims).ToArray())!;

            object specVal = createFromTensorMethod.Invoke(null, [specInputName, specTensor])!;

            Type namedType = specVal.GetType();
            Array inputsArray = Array.CreateInstance(namedType, stateInputName is not null && stateBuffer is not null ? 2 : 1);
            inputsArray.SetValue(specVal, 0);

            if (stateInputName is not null && stateBuffer is not null && stateDims is not null)
            {
                object stateTensor = Activator.CreateInstance(
                    denseTensorFloatType,
                    new Memory<float>(stateBuffer),
                    stateDims)!;
                object stateVal = createFromTensorMethod.Invoke(null, [stateInputName, stateTensor])!;
                inputsArray.SetValue(stateVal, 1);
            }

            using var results = runMethod.Invoke(session, [inputsArray]) as IDisposable;
            if (results is not System.Collections.IEnumerable enumerable)
            {
                return;
            }

            foreach (object? item in enumerable)
            {
                if (item is null)
                {
                    continue;
                }

                string? name = item.GetType().GetProperty("Name")?.GetValue(item) as string;
                MethodInfo? asEnumerable = item.GetType().GetMethod("AsEnumerable")?.MakeGenericMethod(typeof(float));
                if (asEnumerable?.Invoke(item, null) is not IEnumerable<float> values)
                {
                    continue;
                }

                if (string.Equals(name, specOutputName, StringComparison.Ordinal))
                {
                    int idx = 0;
                    foreach (float v in values)
                    {
                        if (idx >= Bins * 2)
                        {
                            break;
                        }

                        if ((idx & 1) == 0)
                        {
                            realBins[idx >> 1] = v;
                        }
                        else
                        {
                            imagBins[idx >> 1] = v;
                        }

                        idx++;
                    }
                }
                else if (stateOutputName is not null && stateBuffer is not null && string.Equals(name, stateOutputName, StringComparison.Ordinal))
                {
                    int idx = 0;
                    foreach (float v in values)
                    {
                        if (idx >= stateBuffer.Length)
                        {
                            break;
                        }

                        stateBuffer[idx++] = v;
                    }
                }
            }
        }

        internal void ResetState()
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(specBuffer.AsSpan()));
            if (stateBuffer is not null)
            {
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(stateBuffer.AsSpan()));
            }
        }

        public void Dispose()
        {
            ResetState();
            session.Dispose();
        }

        static Assembly? TryLoadOnnxRuntimeAssembly()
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
    }
}
