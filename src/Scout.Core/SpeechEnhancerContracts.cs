using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Scout.Core;

/// <summary>Execution mode for the 16 kHz real-time speech enhancement pre-stage.</summary>
public enum SpeechEnhancerMode
{
    Auto = 0,
    FastDpdfNet = 1,
    SpectralGate = 2,
    Off = 3
}

/// <summary>Configuration for the 16 kHz real-time speech enhancement pre-stage.</summary>
public sealed record SpeechEnhancerOptions(
    bool Enabled = true,
    SpeechEnhancerMode Mode = SpeechEnhancerMode.Auto,
    string? ModelPath = null,
    double MaxRtfBudget = 0.25,
    float NoiseFloorDb = -60f,
    string? ModelSha256 = null)
{
    public double EffectiveMaxRtfBudget =>
        double.IsFinite(MaxRtfBudget) && MaxRtfBudget > 0d
            ? Math.Clamp(MaxRtfBudget, 0.01d, 1.0d)
            : 0.25d;

    public float EffectiveNoiseFloorDb =>
        float.IsFinite(NoiseFloorDb)
            ? Math.Clamp(NoiseFloorDb, -90f, -10f)
            : -60f;
}

/// <summary>Runtime telemetry snapshot for an <see cref="ISpeechEnhancer"/> instance.</summary>
public sealed record SpeechEnhancerMetrics(
    string EnhancerId,
    bool IsActive,
    bool BypassedByRtf,
    long ProcessedFrames,
    long ProcessedSamples,
    long BypassedFrames,
    double LastRtf,
    double AverageRtf,
    double PeakRtf,
    float EstimatedNoiseRms);

/// <summary>Real-time 16 kHz mono float32 noise-suppression pre-stage contract.</summary>
public interface ISpeechEnhancer : IDisposable
{
    string EnhancerId { get; }
    bool IsActive { get; }

    /// <summary>Enhances 16 kHz mono float32 PCM samples in-place. Returns the number of samples processed.</summary>
    int ProcessInPlace(Span<float> pcm16kMono);

    /// <summary>Resets streaming state and securely zeroes all internal audio buffers.</summary>
    void Reset();

    /// <summary>Returns a thread-safe snapshot of processing metrics and RTF watchdog status.</summary>
    SpeechEnhancerMetrics GetMetrics();
}

/// <summary>Exact 320-sample (20 ms) STFT/iSTFT framing engine at 16 kHz with 160-sample (10 ms) hop,
/// sqrt-Hann analysis/synthesis windows (COLA sum = 1.0), and zero-allocation mixed-radix (5 x 64) FFT/iFFT.</summary>
public sealed class StftFrameProcessor
{
    public const int SampleRate = PcmAudioResampler.TargetSampleRate;
    public const int FrameSize = 320;
    public const int HopSize = 160;
    public const int FrequencyBins = (FrameSize / 2) + 1; // 161

    const int SubFftSize = 64;
    const int RadixFive = 5;

    static readonly float[] SqrtHannWindow = BuildSqrtHannWindow();
    static readonly float[] Twiddle64Cos = BuildRadix2Twiddles(SubFftSize, isCos: true);
    static readonly float[] Twiddle64Sin = BuildRadix2Twiddles(SubFftSize, isCos: false);
    static readonly int[] BitRev64 = BuildBitReversalTable(SubFftSize);
    static readonly float[] Twiddle320Cos = BuildCrossTwiddles(isCos: true);
    static readonly float[] Twiddle320Sin = BuildCrossTwiddles(isCos: false);
    static readonly float[] Dft5Cos = BuildRadix5Table(isCos: true);
    static readonly float[] Dft5Sin = BuildRadix5Table(isCos: false);

    readonly float[] analysisBuffer = new float[FrameSize];
    readonly float[] olaTail = new float[HopSize];
    readonly float[] pendingInput = new float[HopSize];
    readonly float[] pendingOutput = new float[HopSize * 2];
    readonly float[] hopScratch = new float[HopSize];

    readonly float[] fftReal = new float[FrameSize];
    readonly float[] fftImag = new float[FrameSize];
    readonly float[] subReal = new float[FrameSize];
    readonly float[] subImag = new float[FrameSize];
    readonly float[] binReal = new float[FrequencyBins];
    readonly float[] binImag = new float[FrequencyBins];

    int pendingInputCount;
    int pendingOutputHead;
    int pendingOutputCount = HopSize;

    public delegate void SpectralFrameHandler(Span<float> realBins, Span<float> imagBins);

    /// <summary>Returns a copy of the 320-point sqrt-Hann analysis/synthesis window.</summary>
    public static ReadOnlySpan<float> Window => SqrtHannWindow;

    /// <summary>Processes an arbitrary-length 16 kHz mono buffer in-place through 320-pt STFT -> callback -> overlap-add iSTFT.
    /// Zero heap allocations per call. Maintains a constant exact latency of <see cref="FrameSize"/> (320 samples = 20 ms)
    /// across any arbitrary chunk sizes without mid-stream glitches.</summary>
    public int ProcessInPlace(Span<float> pcm16kMono, SpectralFrameHandler? spectralCallback = null)
    {
        if (pcm16kMono.IsEmpty)
        {
            return 0;
        }

        int offset = 0;
        int total = pcm16kMono.Length;
        while (offset < total)
        {
            int chunkLen = Math.Min(HopSize, total - offset);
            Span<float> chunk = pcm16kMono.Slice(offset, chunkLen);

            int consumed = 0;
            while (consumed < chunkLen)
            {
                int needed = HopSize - pendingInputCount;
                int toCopy = Math.Min(needed, chunkLen - consumed);
                chunk.Slice(consumed, toCopy).CopyTo(pendingInput.AsSpan(pendingInputCount, toCopy));
                pendingInputCount += toCopy;
                consumed += toCopy;

                if (pendingInputCount == HopSize)
                {
                    ProcessHop(pendingInput, hopScratch, spectralCallback);
                    EnqueueOutput(hopScratch);
                    pendingInputCount = 0;
                }
            }

            // Invariant: pendingInputCount + pendingOutputCount == HopSize before each sub-chunk,
            // so pendingOutputCount is always >= chunkLen after consuming chunkLen samples.
            DequeueOutput(chunk);
            offset += chunkLen;
        }

        return total;
    }

    /// <summary>Processes exactly one 160-sample hop, invoking <paramref name="spectralCallback"/>
    /// with the 161 complex frequency bins before overlap-add reconstruction into <paramref name="outputHop"/>.</summary>
    public void ProcessHop(ReadOnlySpan<float> inputHop, Span<float> outputHop, SpectralFrameHandler? spectralCallback = null)
    {
        if (inputHop.Length != HopSize)
        {
            throw new ArgumentException($"Input hop must be exactly {HopSize} samples.", nameof(inputHop));
        }

        if (outputHop.Length != HopSize)
        {
            throw new ArgumentException($"Output hop must be exactly {HopSize} samples.", nameof(outputHop));
        }

        // Shift previous half-frame left and append new 160-sample hop.
        Array.Copy(analysisBuffer, HopSize, analysisBuffer, 0, HopSize);
        inputHop.CopyTo(analysisBuffer.AsSpan(HopSize, HopSize));

        // Windowed analysis frame -> 320-pt forward FFT.
        for (int i = 0; i < FrameSize; i++)
        {
            float sample = analysisBuffer[i];
            fftReal[i] = (float.IsFinite(sample) ? sample : 0f) * SqrtHannWindow[i];
            fftImag[i] = 0f;
        }

        ForwardFft320(fftReal, fftImag, subReal, subImag);

        // Extract positive-frequency bins [0..160].
        Array.Copy(fftReal, 0, binReal, 0, FrequencyBins);
        Array.Copy(fftImag, 0, binImag, 0, FrequencyBins);
        binImag[0] = 0f;
        binImag[FrequencyBins - 1] = 0f;

        spectralCallback?.Invoke(binReal, binImag);

        // Enforce conjugate symmetry for real-valued iFFT.
        fftReal[0] = SanitizeFloat(binReal[0]);
        fftImag[0] = 0f;
        fftReal[HopSize] = SanitizeFloat(binReal[HopSize]);
        fftImag[HopSize] = 0f;

        for (int k = 1; k < HopSize; k++)
        {
            float re = SanitizeFloat(binReal[k]);
            float im = SanitizeFloat(binImag[k]);
            fftReal[k] = re;
            fftImag[k] = im;
            fftReal[FrameSize - k] = re;
            fftImag[FrameSize - k] = -im;
        }

        InverseFft320(fftReal, fftImag, subReal, subImag);

        // Synthesis windowing + 50% overlap-add.
        for (int i = 0; i < HopSize; i++)
        {
            float y = olaTail[i] + (fftReal[i] * SqrtHannWindow[i]);
            outputHop[i] = float.IsFinite(y) ? Math.Clamp(y, -1f, 1f) : 0f;
            olaTail[i] = fftReal[i + HopSize] * SqrtHannWindow[i + HopSize];
        }
    }

    /// <summary>Flushes the remaining 1-hop overlap-add tail by feeding a zero hop.</summary>
    public void FlushTail(Span<float> outputHop, SpectralFrameHandler? spectralCallback = null)
    {
        if (outputHop.Length != HopSize)
        {
            throw new ArgumentException($"Output hop must be exactly {HopSize} samples.", nameof(outputHop));
        }

        Span<float> zeros = stackalloc float[HopSize];
        zeros.Clear();
        ProcessHop(zeros, outputHop, spectralCallback);
    }

    /// <summary>Resets all streaming state and cryptographically zeroes every internal audio buffer.</summary>
    public void Reset()
    {
        ZeroArray(analysisBuffer);
        ZeroArray(olaTail);
        ZeroArray(pendingInput);
        ZeroArray(pendingOutput);
        ZeroArray(hopScratch);
        ZeroArray(fftReal);
        ZeroArray(fftImag);
        ZeroArray(subReal);
        ZeroArray(subImag);
        ZeroArray(binReal);
        ZeroArray(binImag);
        pendingInputCount = 0;
        pendingOutputHead = 0;
        pendingOutputCount = HopSize;
    }

    void EnqueueOutput(ReadOnlySpan<float> samples)
    {
        int cap = pendingOutput.Length;
        for (int i = 0; i < samples.Length; i++)
        {
            int tail = (pendingOutputHead + pendingOutputCount) % cap;
            pendingOutput[tail] = samples[i];
            if (pendingOutputCount == cap)
            {
                pendingOutputHead = (pendingOutputHead + 1) % cap;
            }
            else
            {
                pendingOutputCount++;
            }
        }
    }

    void DequeueOutput(Span<float> destination)
    {
        int cap = pendingOutput.Length;
        for (int i = 0; i < destination.Length; i++)
        {
            destination[i] = pendingOutput[pendingOutputHead];
            pendingOutput[pendingOutputHead] = 0f;
            pendingOutputHead = (pendingOutputHead + 1) % cap;
            pendingOutputCount--;
        }
    }

    /// <summary>Exact 320-point forward DFT using Cooley-Tukey 5 x 64 decomposition.</summary>
    internal static void ForwardFft320(float[] real, float[] imag, float[] subRe, float[] subIm)
    {
        // Step 1: 5 independent 64-point radix-2 FFTs over stride-5 subsequences.
        for (int r = 0; r < RadixFive; r++)
        {
            int dstOffset = r * SubFftSize;
            for (int m = 0; m < SubFftSize; m++)
            {
                int srcIdx = (RadixFive * m) + r;
                int rev = BitRev64[m];
                subRe[dstOffset + rev] = real[srcIdx];
                subIm[dstOffset + rev] = imag[srcIdx];
            }

            RunRadix2Fft64InPlace(subRe, subIm, dstOffset);
        }

        // Step 2: Apply cross-twiddle W_320^(r * q) for r = 1..4, q = 0..63.
        for (int r = 1; r < RadixFive; r++)
        {
            int offset = r * SubFftSize;
            int twBase = (r - 1) * SubFftSize;
            for (int q = 0; q < SubFftSize; q++)
            {
                float a = subRe[offset + q];
                float b = subIm[offset + q];
                float wr = Twiddle320Cos[twBase + q];
                float wi = Twiddle320Sin[twBase + q];
                subRe[offset + q] = (a * wr) - (b * wi);
                subIm[offset + q] = (a * wi) + (b * wr);
            }
        }

        // Step 3: 64 independent 5-point DFTs across r = 0..4 to produce X[64*s + q].
        for (int q = 0; q < SubFftSize; q++)
        {
            float r0 = subRe[q];
            float i0 = subIm[q];
            float r1 = subRe[SubFftSize + q];
            float i1 = subIm[SubFftSize + q];
            float r2 = subRe[(2 * SubFftSize) + q];
            float i2 = subIm[(2 * SubFftSize) + q];
            float r3 = subRe[(3 * SubFftSize) + q];
            float i3 = subIm[(3 * SubFftSize) + q];
            float r4 = subRe[(4 * SubFftSize) + q];
            float i4 = subIm[(4 * SubFftSize) + q];

            // s = 0
            real[q] = r0 + r1 + r2 + r3 + r4;
            imag[q] = i0 + i1 + i2 + i3 + i4;

            // s = 1..4
            for (int s = 1; s < RadixFive; s++)
            {
                int row = s * RadixFive;
                float c1 = Dft5Cos[row + 1];
                float s1 = Dft5Sin[row + 1];
                float c2 = Dft5Cos[row + 2];
                float s2 = Dft5Sin[row + 2];
                float c3 = Dft5Cos[row + 3];
                float s3 = Dft5Sin[row + 3];
                float c4 = Dft5Cos[row + 4];
                float s4 = Dft5Sin[row + 4];

                int outIdx = (s * SubFftSize) + q;
                real[outIdx] = r0
                    + ((r1 * c1) - (i1 * s1))
                    + ((r2 * c2) - (i2 * s2))
                    + ((r3 * c3) - (i3 * s3))
                    + ((r4 * c4) - (i4 * s4));
                imag[outIdx] = i0
                    + ((r1 * s1) + (i1 * c1))
                    + ((r2 * s2) + (i2 * c2))
                    + ((r3 * s3) + (i3 * c3))
                    + ((r4 * s4) + (i4 * c4));
            }
        }
    }

    /// <summary>Exact 320-point inverse DFT via conj(FFT(conj(X))) / 320.</summary>
    internal static void InverseFft320(float[] real, float[] imag, float[] subRe, float[] subIm)
    {
        for (int i = 0; i < FrameSize; i++)
        {
            imag[i] = -imag[i];
        }

        ForwardFft320(real, imag, subRe, subIm);

        const float invN = 1f / FrameSize;
        for (int i = 0; i < FrameSize; i++)
        {
            real[i] *= invN;
            imag[i] = -imag[i] * invN;
        }
    }

    static void RunRadix2Fft64InPlace(float[] re, float[] im, int offset)
    {
        for (int len = 2; len <= SubFftSize; len <<= 1)
        {
            int half = len >> 1;
            int step = SubFftSize / len;
            for (int i = 0; i < SubFftSize; i += len)
            {
                int baseA = offset + i;
                int baseB = baseA + half;
                for (int j = 0; j < half; j++)
                {
                    int twIdx = j * step;
                    float wr = Twiddle64Cos[twIdx];
                    float wi = Twiddle64Sin[twIdx];

                    int idxA = baseA + j;
                    int idxB = baseB + j;

                    float br = re[idxB];
                    float bi = im[idxB];
                    float tr = (br * wr) - (bi * wi);
                    float ti = (br * wi) + (bi * wr);

                    float ar = re[idxA];
                    float ai = im[idxA];
                    re[idxA] = ar + tr;
                    im[idxA] = ai + ti;
                    re[idxB] = ar - tr;
                    im[idxB] = ai - ti;
                }
            }
        }
    }

    static float[] BuildSqrtHannWindow()
    {
        float[] window = new float[FrameSize];
        for (int n = 0; n < FrameSize; n++)
        {
            // sqrt(0.5 * (1 - cos(2*pi*n/N))) == sin(pi*n/N) for n in [0, N-1]
            // Guarantees w[n]^2 + w[n + N/2]^2 == 1.0 identically for 50% overlap.
            window[n] = (float)Math.Sin(Math.PI * n / FrameSize);
        }

        return window;
    }

    static float[] BuildRadix2Twiddles(int n, bool isCos)
    {
        float[] table = new float[n / 2];
        for (int k = 0; k < table.Length; k++)
        {
            double angle = -2.0 * Math.PI * k / n;
            table[k] = (float)(isCos ? Math.Cos(angle) : Math.Sin(angle));
        }

        return table;
    }

    static int[] BuildBitReversalTable(int n)
    {
        int bits = (int)Math.Log2(n);
        int[] rev = new int[n];
        for (int i = 0; i < n; i++)
        {
            int x = i;
            int r = 0;
            for (int b = 0; b < bits; b++)
            {
                r = (r << 1) | (x & 1);
                x >>= 1;
            }

            rev[i] = r;
        }

        return rev;
    }

    static float[] BuildCrossTwiddles(bool isCos)
    {
        // W_320^(r * q) for r = 1..4, q = 0..63
        float[] table = new float[(RadixFive - 1) * SubFftSize];
        for (int r = 1; r < RadixFive; r++)
        {
            int row = (r - 1) * SubFftSize;
            for (int q = 0; q < SubFftSize; q++)
            {
                double angle = -2.0 * Math.PI * r * q / FrameSize;
                table[row + q] = (float)(isCos ? Math.Cos(angle) : Math.Sin(angle));
            }
        }

        return table;
    }

    static float[] BuildRadix5Table(bool isCos)
    {
        float[] table = new float[RadixFive * RadixFive];
        for (int s = 0; s < RadixFive; s++)
        {
            for (int r = 0; r < RadixFive; r++)
            {
                double angle = -2.0 * Math.PI * s * r / RadixFive;
                table[(s * RadixFive) + r] = (float)(isCos ? Math.Cos(angle) : Math.Sin(angle));
            }
        }

        return table;
    }

    static float SanitizeFloat(float value) => float.IsFinite(value) ? value : 0f;

    static void ZeroArray(float[] array) =>
        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(array.AsSpan()));
}

/// <summary>Zero-dependency, zero-allocation adaptive spectral-subtraction denoiser in the 320-pt STFT domain.
/// Tracks stationary noise floor per frequency bin, preserves speech formants and pure silence,
/// enforces an automatic RTF watchdog bypass, and cryptographically zeroes state on reset/dispose.</summary>
public sealed class SpectralGateSpeechEnhancer : ISpeechEnhancer
{
    const float OversubtractionFactor = 2.15f;
    const float SpectralFloorGain = 0.25f;
    const float SilencePowerEpsilon = 1e-12f;
    const float NoiseTrackAlpha = 0.12f;
    const float NoiseFastDownAlpha = 0.16f;
    const float GainAttackAlpha = 0.80f;
    const float GainReleaseAlpha = 0.38f;
    const float MedianToMeanScale = 1.4427f; // 1 / ln(2) for exponential (chi-squared 2 DoF) bin power
    const float LowEnergyFrameRatio = 2.5f;  // Update noise estimate upward only on low-energy frames below speech onset
    const int ConsecutiveOverBudgetLimit = 3;

    readonly object sync = new();
    readonly SpeechEnhancerOptions options;
    readonly Func<long> timestampProvider;
    readonly double invTimestampFrequency;
    readonly StftFrameProcessor stft = new();
    readonly StftFrameProcessor.SpectralFrameHandler spectralHandler;

    readonly float[] noisePower = new float[StftFrameProcessor.FrequencyBins];
    readonly float[] prevGain = new float[StftFrameProcessor.FrequencyBins];
    readonly float[] binPowers = new float[StftFrameProcessor.FrequencyBins];
    readonly float[] sortedPowers = new float[StftFrameProcessor.FrequencyBins];

    readonly float minNoiseFloorPower;
    readonly double maxRtfBudget;

    bool noiseInitialized;
    bool bypassedByRtf;
    int consecutiveOverBudgetCalls;
    long processedFrames;
    long processedSamples;
    long bypassedFrames;
    double lastRtf;
    double cumulativeRtf;
    long rtfSamples;
    double peakRtf;
    float estimatedNoiseRms;
    bool disposed;

    public SpectralGateSpeechEnhancer(
        SpeechEnhancerOptions? options = null,
        Func<long>? timestampProvider = null,
        long? timestampFrequency = null)
    {
        this.options = options ?? new SpeechEnhancerOptions(Enabled: true, Mode: SpeechEnhancerMode.SpectralGate);
        this.timestampProvider = timestampProvider ?? Stopwatch.GetTimestamp;
        long freq = timestampFrequency is > 0 ? timestampFrequency.Value : Stopwatch.Frequency;
        this.invTimestampFrequency = 1.0 / freq;

        maxRtfBudget = this.options.EffectiveMaxRtfBudget;
        float floorAmp = MathF.Pow(10f, this.options.EffectiveNoiseFloorDb / 20f);
        // Scale to 320-pt FFT bin power (Parseval scaling: ~N/2 for windowed noise).
        minNoiseFloorPower = floorAmp * floorAmp * StftFrameProcessor.HopSize;
        spectralHandler = ApplySpectralGate;

        Array.Fill(prevGain, 1f);
    }

    public string EnhancerId => "spectral-gate-stft320";

    public bool IsActive
    {
        get
        {
            lock (sync)
            {
                return !disposed
                    && options.Enabled
                    && options.Mode != SpeechEnhancerMode.Off
                    && !bypassedByRtf;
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

            long startTicks = timestampProvider();
            int count = stft.ProcessInPlace(pcm16kMono, spectralHandler);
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
            ResetLocked();
        }
    }

    public SpeechEnhancerMetrics GetMetrics()
    {
        lock (sync)
        {
            double avgRtf = rtfSamples > 0 ? cumulativeRtf / rtfSamples : 0d;
            bool active = !disposed
                && options.Enabled
                && options.Mode != SpeechEnhancerMode.Off
                && !bypassedByRtf;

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
                EstimatedNoiseRms: estimatedNoiseRms);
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
            ResetLocked();
        }
    }

    void ApplySpectralGate(Span<float> realBins, Span<float> imagBins)
    {
        int bins = StftFrameProcessor.FrequencyBins;
        float totalPower = 0f;

        for (int k = 0; k < bins; k++)
        {
            float re = realBins[k];
            float im = imagBins[k];
            float p = (re * re) + (im * im);
            binPowers[k] = p;
            sortedPowers[k] = p;
            totalPower += p;
        }

        processedFrames++;

        // Exact silence preservation: if total spectral energy is negligible, emit pure zeros.
        if (totalPower <= SilencePowerEpsilon * bins)
        {
            realBins.Clear();
            imagBins.Clear();
            Array.Fill(prevGain, SpectralFloorGain);
            estimatedNoiseRms = 0f;
            return;
        }

        // Estimate broadband noise mean from spectral median (1/ln(2) * median for exponential bin power),
        // which stays robust even when narrowband tones or speech formants are present from frame 0.
        Array.Sort(sortedPowers, 0, bins);
        float medianPower = sortedPowers[bins / 2];
        float estimatedBroadbandMean = medianPower * MedianToMeanScale;

        if (!noiseInitialized)
        {
            float initFloor = Math.Max(estimatedBroadbandMean, minNoiseFloorPower);
            for (int k = 0; k < bins; k++)
            {
                noisePower[k] = initFloor;
            }

            noiseInitialized = true;
        }

        float prevNoiseMeanPower = 0f;
        for (int k = 0; k < bins; k++)
        {
            prevNoiseMeanPower += noisePower[k];
        }

        prevNoiseMeanPower /= bins;
        float frameMeanPower = totalPower / bins;
        // Only allow upward noise-floor adaptation on low-energy frames below speech onset so
        // conversational speech is never absorbed into the noise profile.
        bool isLowEnergyFrame = frameMeanPower <= Math.Max(prevNoiseMeanPower * LowEnergyFrameRatio, minNoiseFloorPower * 4.0f);

        float noisePowerSum = 0f;
        float idleNoiseCeiling = Math.Max(estimatedBroadbandMean * 4.5f, minNoiseFloorPower * 4.0f);
        float speechNoiseCeiling = Math.Max(estimatedBroadbandMean * 2.2f, minNoiseFloorPower * 4.0f);

        for (int k = 0; k < bins; k++)
        {
            float p = binPowers[k];
            float np = noisePower[k];

            if (isLowEnergyFrame)
            {
                // Low-energy frame below speech onset: unbiased noise-floor tracking.
                if (p <= (np * 3.5f) && p <= idleNoiseCeiling)
                {
                    float noiseAlpha = p < np ? NoiseFastDownAlpha : NoiseTrackAlpha;
                    np += noiseAlpha * (p - np);
                }
                else if (p < np)
                {
                    np += NoiseFastDownAlpha * (p - np);
                }
                else if (np < estimatedBroadbandMean * 0.85f && p <= idleNoiseCeiling)
                {
                    np += NoiseTrackAlpha * (estimatedBroadbandMean - np);
                }
            }
            else if (p <= speechNoiseCeiling)
            {
                // Active speech/tonal frame: only track bins that remain at the broadband noise floor
                // (never speech formants), preventing downward bias collapse without absorbing speech.
                float noiseAlpha = p < np ? NoiseFastDownAlpha : (NoiseTrackAlpha * 0.5f);
                np += noiseAlpha * (p - np);
            }
            else if (p < np)
            {
                np += NoiseFastDownAlpha * (p - np);
            }

            noisePower[k] = np;
            noisePowerSum += np;

            float effectiveNoise = Math.Max(np, minNoiseFloorPower * 0.25f);
            float rawGain;
            if (p <= SilencePowerEpsilon)
            {
                rawGain = 0f;
            }
            else
            {
                float cleanPower = p - (OversubtractionFactor * effectiveNoise);
                rawGain = cleanPower <= 0f
                    ? SpectralFloorGain
                    : Math.Clamp(cleanPower / p, SpectralFloorGain, 1f);
            }

            float prev = prevGain[k];
            float alpha = rawGain > prev ? GainAttackAlpha : GainReleaseAlpha;
            float smoothGain = prev + (alpha * (rawGain - prev));
            prevGain[k] = smoothGain;

            realBins[k] *= smoothGain;
            imagBins[k] *= smoothGain;
        }

        // Parseval RMS approximation of estimated noise floor.
        estimatedNoiseRms = MathF.Sqrt(Math.Max(0f, noisePowerSum) / (StftFrameProcessor.FrameSize * StftFrameProcessor.HopSize));
    }

    void ResetLocked()
    {
        stft.Reset();
        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(noisePower.AsSpan()));
        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(prevGain.AsSpan()));
        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(binPowers.AsSpan()));
        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(sortedPowers.AsSpan()));
        Array.Fill(prevGain, 1f);
        noiseInitialized = false;
        bypassedByRtf = false;
        consecutiveOverBudgetCalls = 0;
        estimatedNoiseRms = 0f;
    }
}

/// <summary>Lightweight, zero-allocation streaming far-field audio front-end for 16 kHz mono PCM:
/// 1. 1st-order 80 Hz high-pass filter (removes DC offset, desk rumble, and 50/60 Hz AC hum).
/// 2. Noise-Aware AGC targeting -20 dBFS (~0.10 RMS) with fast attack, smooth release, max gain 8x (+18 dB),
///    and gain-freeze below <c>noiseFloor * 2.4</c> (plus broadband non-speech ZCR guard) so ambient
///    room noise, AC/fans, typing, and silence are never pumped up to speech level.
/// 3. Smooth <c>tanh</c> soft limiter clamped to +/-0.95 to prevent digital clipping.</summary>
public sealed class FarFieldAudioFrontEnd
{
    public const int SampleRate = PcmAudioResampler.TargetSampleRate;
    public const int SubFrameSamples = 160; // 10 ms at 16 kHz
    public const float DefaultHighPassCutoffHz = 120f;
    public const float DefaultTargetRms = 0.10f; // -20 dBFS
    public const float DefaultMaxGain = 8.0f;
    public const float DefaultMinGain = 0.25f;
    public const float DefaultNoiseGateRatio = 2.4f;
    public const float DefaultSoftLimitKnee = 0.80f;
    public const float DefaultSoftLimitCeiling = 0.95f;

    const float InitialNoiseFloorRms = 0.0025f;
    const float MinNoiseFloorRms = 0.0005f;
    const float MaxNoiseFloorRms = 0.08f;
    const float SilenceRmsEpsilon = 1e-6f;
    const float AttackAlpha = 0.35f;          // Fast gain reduction on loud close-mic speech
    const float ReleaseAlpha = 0.14f;         // Smooth gain rise on far-field speech
    const float IdleRelaxAlpha = 0.03f;       // Gentle downward relaxation toward 1.0x after sustained idle
    const int IdleFreezeHoldFrames = 40;      // 400 ms hold before gently relaxing downward
    const float NoiseFloorFallAlpha = 0.12f;
    const float NoiseFloorRiseAlpha = 0.05f;
    const float BroadbandNoiseZcrFloor = 0.36f;

    readonly object sync = new();
    readonly float hpfAlpha;
    readonly float targetRms;
    readonly float maxGain;
    readonly float noiseGateRatio;
    readonly float softLimitCeiling;

    float hpfPrevInput;
    float hpfPrevOutput;
    float currentGain = 1.0f;
    float noiseFloorRms = InitialNoiseFloorRms;
    int consecutiveFrozenFrames;
    bool isGainFrozen = true;

    public FarFieldAudioFrontEnd(
        float highPassCutoffHz = DefaultHighPassCutoffHz,
        float targetRms = DefaultTargetRms,
        float maxGain = DefaultMaxGain,
        float noiseGateRatio = DefaultNoiseGateRatio,
        float softLimitCeiling = DefaultSoftLimitCeiling)
    {
        float fc = float.IsFinite(highPassCutoffHz) ? Math.Clamp(highPassCutoffHz, 20f, 300f) : DefaultHighPassCutoffHz;
        float dt = 1.0f / SampleRate;
        float rc = 1.0f / (2.0f * MathF.PI * fc);
        hpfAlpha = rc / (rc + dt);

        this.targetRms = float.IsFinite(targetRms) ? Math.Clamp(targetRms, 0.02f, 0.30f) : DefaultTargetRms;
        this.maxGain = float.IsFinite(maxGain) ? Math.Clamp(maxGain, 1.0f, 32.0f) : DefaultMaxGain;
        this.noiseGateRatio = float.IsFinite(noiseGateRatio) ? Math.Clamp(noiseGateRatio, 1.1f, 5.0f) : DefaultNoiseGateRatio;
        this.softLimitCeiling = float.IsFinite(softLimitCeiling) ? Math.Clamp(softLimitCeiling, 0.85f, 0.99f) : DefaultSoftLimitCeiling;
    }

    public float CurrentGain
    {
        get
        {
            lock (sync)
            {
                return currentGain;
            }
        }
    }

    public float NoiseFloorRms
    {
        get
        {
            lock (sync)
            {
                return noiseFloorRms;
            }
        }
    }

    public bool IsGainFrozen
    {
        get
        {
            lock (sync)
            {
                return isGainFrozen;
            }
        }
    }

    /// <summary>Applies 80 Hz HPF + Noise-Aware AGC + soft limiter in-place with zero heap allocations.</summary>
    public int ProcessInPlace(Span<float> pcm16kMono)
    {
        if (pcm16kMono.IsEmpty)
        {
            return 0;
        }

        lock (sync)
        {
            int offset = 0;
            int total = pcm16kMono.Length;
            while (offset < total)
            {
                int chunkLen = Math.Min(SubFrameSamples, total - offset);
                ProcessSubFrameLocked(pcm16kMono.Slice(offset, chunkLen));
                offset += chunkLen;
            }

            return total;
        }
    }

    public void Reset()
    {
        lock (sync)
        {
            hpfPrevInput = 0f;
            hpfPrevOutput = 0f;
            currentGain = 1.0f;
            noiseFloorRms = InitialNoiseFloorRms;
            consecutiveFrozenFrames = 0;
            isGainFrozen = true;
        }
    }

    void ProcessSubFrameLocked(Span<float> frame)
    {
        int len = frame.Length;
        double sumSq = 0d;
        int zeroCrossings = 0;
        float prevY = hpfPrevOutput;
        float prevX = hpfPrevInput;

        // Pass 1: 1st-order 80 Hz high-pass filter + frame RMS & ZCR measurement.
        for (int i = 0; i < len; i++)
        {
            float x = frame[i];
            if (!float.IsFinite(x))
            {
                x = 0f;
            }

            float y = hpfAlpha * (prevY + x - prevX);
            if (!float.IsFinite(y))
            {
                y = 0f;
            }

            if (i > 0 && ((y >= 0f && prevY < 0f) || (y < 0f && prevY >= 0f)))
            {
                zeroCrossings++;
            }

            prevX = x;
            prevY = y;
            frame[i] = y;
            sumSq += (double)y * y;
        }

        hpfPrevInput = prevX;
        hpfPrevOutput = prevY;

        float frameRms = (float)Math.Sqrt(sumSq / len);
        float zcr = (float)zeroCrossings / len;

        // Exact silence preservation.
        if (frameRms <= SilenceRmsEpsilon)
        {
            frame.Clear();
            isGainFrozen = true;
            consecutiveFrozenFrames++;
            if (consecutiveFrozenFrames > IdleFreezeHoldFrames && currentGain > 1.0f)
            {
                currentGain += IdleRelaxAlpha * (1.0f - currentGain);
            }

            return;
        }

        float prevGain = currentGain;
        float gateThreshold = Math.Max(noiseFloorRms, MinNoiseFloorRms) * noiseGateRatio;
        bool isBelowNoiseGate = frameRms < gateThreshold;
        bool isBroadbandNoise = zcr >= BroadbandNoiseZcrFloor && frameRms < targetRms * 0.65f;

        if (isBelowNoiseGate || isBroadbandNoise)
        {
            // Freeze gain so ambient room noise or silence is never pumped upward.
            isGainFrozen = true;
            consecutiveFrozenFrames++;

            // Track ambient noise floor EMA gently (faster downward, slower upward).
            float floorAlpha = frameRms < noiseFloorRms ? NoiseFloorFallAlpha : NoiseFloorRiseAlpha;
            noiseFloorRms = Math.Clamp(
                noiseFloorRms + (floorAlpha * (frameRms - noiseFloorRms)),
                MinNoiseFloorRms,
                MaxNoiseFloorRms);

            // After sustained idle silence (> 400 ms), relax elevated gain gently downward toward 1.0x
            // (never upward) so background room floor does not stay boosted after speech ends.
            if (consecutiveFrozenFrames > IdleFreezeHoldFrames && currentGain > 1.0f)
            {
                currentGain += IdleRelaxAlpha * (1.0f - currentGain);
            }
        }
        else
        {
            // Active speech above noiseFloor * 2.4: apply fast-attack / smooth-release AGC.
            isGainFrozen = false;
            consecutiveFrozenFrames = 0;

            float desiredGain = Math.Clamp(targetRms / frameRms, DefaultMinGain, maxGain);
            float alpha = desiredGain < currentGain ? AttackAlpha : ReleaseAlpha;
            currentGain = Math.Clamp(currentGain + (alpha * (desiredGain - currentGain)), DefaultMinGain, maxGain);
        }

        // Pass 2: Smooth per-sample gain interpolation + tanh soft limiter at +/-0.95.
        float gainStep = (currentGain - prevGain) / len;
        float g = prevGain;
        float knee = Math.Min(DefaultSoftLimitKnee, softLimitCeiling - 0.05f);
        float headroom = softLimitCeiling - knee;
        float invHeadroom = 1.0f / headroom;

        for (int i = 0; i < len; i++)
        {
            g += gainStep;
            float s = frame[i] * g;
            float abs = MathF.Abs(s);
            if (abs > knee)
            {
                float sign = s >= 0f ? 1f : -1f;
                float limited = knee + (headroom * MathF.Tanh((abs - knee) * invHeadroom));
                s = sign * limited;
            }

            frame[i] = Math.Clamp(s, -softLimitCeiling, softLimitCeiling);
        }
    }
}
