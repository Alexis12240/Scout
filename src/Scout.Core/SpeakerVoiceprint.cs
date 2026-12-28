using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scout.Core;

/// <summary>Text-independent speaker voiceprint memory storing a running L2-normalized centroid,
/// per-dimension variance, and sample count with thread-safe online EMA adaptation.
/// Contains only compact spectral statistics (104D)—never raw audio samples.</summary>
public sealed class SpeakerVoiceprintProfile
{
    public const int DefaultDimension = SpeakerVoiceprintExtractor.EmbeddingDimension;
    public const float DefaultAdaptationAlpha = 0.08f;

    readonly object sync = new();
    readonly float[] centroid;
    readonly float[] variance;
    int sampleCount;
    DateTimeOffset updatedUtc;

    [JsonConstructor]
    public SpeakerVoiceprintProfile(
        int dimension,
        float[] centroid,
        float[] variance,
        int sampleCount,
        DateTimeOffset updatedUtc)
    {
        Dimension = dimension;
        this.centroid = centroid is not null ? (float[])centroid.Clone() : [];
        this.variance = variance is not null ? (float[])variance.Clone() : [];
        this.sampleCount = Math.Max(0, sampleCount);
        this.updatedUtc = updatedUtc == default ? DateTimeOffset.UtcNow : updatedUtc;
    }

    public int Dimension { get; }

    // Centroid and UpdatedUtc look unused, but the saved profile is read back through the
    // constructor, which needs a property for each of its parameters.
    public float[] Centroid
    {
        get
        {
            lock (sync)
            {
                return (float[])centroid.Clone();
            }
        }
    }

    public float[] Variance
    {
        get
        {
            lock (sync)
            {
                return (float[])variance.Clone();
            }
        }
    }

    public int SampleCount
    {
        get
        {
            lock (sync)
            {
                return sampleCount;
            }
        }
    }

    public DateTimeOffset UpdatedUtc
    {
        get
        {
            lock (sync)
            {
                return updatedUtc;
            }
        }
    }

    [JsonIgnore]
    public bool IsValid
    {
        get
        {
            lock (sync)
            {
                if (Dimension <= 0
                    || sampleCount <= 0
                    || centroid.Length != Dimension
                    || variance.Length != Dimension
                    || !AcousticFeatureMath.IsFiniteUnitVector(centroid))
                {
                    return false;
                }

                for (int i = 0; i < variance.Length; i++)
                {
                    if (!float.IsFinite(variance[i]) || variance[i] < 0f)
                    {
                        return false;
                    }
                }

                return true;
            }
        }
    }

    /// <summary>Builds a voiceprint profile from one or more L2-normalized speaker embeddings
    /// (e.g. multi-tone enrollment clips: Normal, Quiet/Soft, Natural command).</summary>
    public static SpeakerVoiceprintProfile FromEmbeddings(
        IReadOnlyList<float[]> embeddings,
        DateTimeOffset? updatedUtc = null)
    {
        ArgumentNullException.ThrowIfNull(embeddings);
        if (embeddings.Count == 0)
        {
            throw new ArgumentException("At least one speaker embedding is required.", nameof(embeddings));
        }

        int dim = embeddings[0]?.Length ?? 0;
        if (dim <= 0)
        {
            throw new ArgumentException("Speaker embedding cannot be empty.", nameof(embeddings));
        }

        double[] meanAcc = new double[dim];
        int validCount = 0;
        for (int e = 0; e < embeddings.Count; e++)
        {
            float[] vec = embeddings[e] ?? throw new ArgumentException("Embedding cannot be null.", nameof(embeddings));
            if (vec.Length != dim || !AcousticFeatureMath.IsFiniteUnitVector(vec))
            {
                throw new ArgumentException($"Embedding {e} is not a valid unit vector of dimension {dim}.", nameof(embeddings));
            }

            for (int i = 0; i < dim; i++)
            {
                meanAcc[i] += vec[i];
            }

            validCount++;
        }

        float[] rawMean = new float[dim];
        float[] centroidVec = new float[dim];
        for (int i = 0; i < dim; i++)
        {
            float m = (float)(meanAcc[i] / validCount);
            rawMean[i] = m;
            centroidVec[i] = m;
        }

        AcousticFeatureMath.NormalizeInPlace(centroidVec);

        float[] varVec = new float[dim];
        if (validCount >= 2)
        {
            for (int e = 0; e < validCount; e++)
            {
                float[] vec = embeddings[e];
                for (int i = 0; i < dim; i++)
                {
                    float diff = vec[i] - centroidVec[i];
                    varVec[i] += diff * diff;
                }
            }

            float invCount = 1f / validCount;
            for (int i = 0; i < dim; i++)
            {
                varVec[i] *= invCount;
            }
        }
        else
        {
            // Sensible initial prior variance for single-sample bootstrap.
            Array.Fill(varVec, 0.004f);
        }

        return new SpeakerVoiceprintProfile(
            dimension: dim,
            centroid: centroidVec,
            variance: varVec,
            sampleCount: validCount,
            updatedUtc: updatedUtc ?? DateTimeOffset.UtcNow);
    }

    /// <summary>Online exponential moving average (EMA) adaptation of centroid and per-dimension
    /// variance so Scout continuously refines its memory of the user's voice across tones and volumes.</summary>
    public bool Adapt(float[] embedding, float alpha = DefaultAdaptationAlpha)
    {
        if (embedding is null)
        {
            return false;
        }

        return Adapt(embedding.AsSpan(), alpha);
    }

    /// <summary>Online EMA adaptation accepting a span embedding without extra allocation.</summary>
    public bool Adapt(ReadOnlySpan<float> embedding, float alpha = DefaultAdaptationAlpha)
    {
        if (embedding.Length != Dimension || !AcousticFeatureMath.IsFiniteUnitVector(embedding))
        {
            return false;
        }

        float clampedAlpha = float.IsFinite(alpha) ? Math.Clamp(alpha, 0.005f, 0.50f) : DefaultAdaptationAlpha;
        float keep = 1f - clampedAlpha;

        lock (sync)
        {
            if (centroid.Length != Dimension || variance.Length != Dimension)
            {
                return false;
            }

            for (int i = 0; i < Dimension; i++)
            {
                float diff = embedding[i] - centroid[i];
                variance[i] = MathF.Max(0f, (keep * variance[i]) + (clampedAlpha * diff * diff));
                centroid[i] = (keep * centroid[i]) + (clampedAlpha * embedding[i]);
            }

            AcousticFeatureMath.NormalizeInPlace(centroid);
            sampleCount++;
            updatedUtc = DateTimeOffset.UtcNow;
            return true;
        }
    }

    /// <summary>Returns a calibrated [0..1] speaker-identity match score combining unit cosine
    /// similarity with variance-weighted diagonal Mahalanobis affinity. High for the enrolled
    /// speaker even when speaking softly or saying a different phrase; low for other speakers or noise.</summary>
    public float ScoreSpeakerMatch(float[] embedding)
    {
        if (embedding is null)
        {
            return 0f;
        }

        return ScoreSpeakerMatch(embedding.AsSpan());
    }

    /// <summary>Span overload of <see cref="ScoreSpeakerMatch(float[])"/>.</summary>
    public float ScoreSpeakerMatch(ReadOnlySpan<float> embedding)
    {
        if (embedding.Length != Dimension || !AcousticFeatureMath.IsFiniteUnitVector(embedding))
        {
            return 0f;
        }

        lock (sync)
        {
            if (sampleCount <= 0 || centroid.Length != Dimension || variance.Length != Dimension)
            {
                return 0f;
            }

            float cosSim = AcousticFeatureMath.CosineSimilarity(embedding, centroid);
            float positiveCos = Math.Clamp(cosSim, 0f, 1f);

            // Variance-weighted diagonal Mahalanobis affinity: dimensions that stay tightly
            // clustered across the user's tones carry stronger discrimination than noisy dims.
            const float varianceFloor = 0.008f;
            double zSqSum = 0d;
            for (int i = 0; i < Dimension; i++)
            {
                double diff = embedding[i] - centroid[i];
                double denom = variance[i] + varianceFloor;
                zSqSum += (diff * diff) / denom;
            }

            double meanZSq = zSqSum / Dimension;
            float mahalAffinity = (float)Math.Exp(-0.42 * meanZSq);

            float blended = sampleCount >= 2
                ? (0.65f * positiveCos) + (0.35f * mahalAffinity)
                : (0.80f * positiveCos) + (0.20f * mahalAffinity);

            return float.IsFinite(blended) ? Math.Clamp(blended, 0f, 1f) : 0f;
        }
    }

    public string ToJson()
    {
        if (!IsValid)
        {
            throw new InvalidOperationException("Cannot serialize an invalid SpeakerVoiceprintProfile.");
        }

        return JsonSerializer.Serialize(this);
    }

    public static SpeakerVoiceprintProfile FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidDataException("Empty speaker voiceprint JSON.");
        }

        SpeakerVoiceprintProfile? profile;
        try
        {
            profile = JsonSerializer.Deserialize<SpeakerVoiceprintProfile>(json);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Malformed speaker voiceprint JSON.", ex);
        }

        if (profile is null || !profile.IsValid)
        {
            throw new InvalidDataException("Invalid speaker voiceprint payload.");
        }

        return profile;
    }
}

/// <summary>Extracts a compact, L2-normalized 104D text-independent speaker embedding from any
/// 16 kHz mono voiced clip: 24-band log-mel cepstral statistics (mean, std, delta-mean, delta-std)
/// plus 8 pitch-invariant spectral slope and formant ratio descriptors.</summary>
public static class SpeakerVoiceprintExtractor
{
    public const int SampleRate = PcmAudioResampler.TargetSampleRate;
    public const int FrameSamples = 400;   // 25 ms at 16 kHz
    public const int HopSamples = 160;     // 10 ms at 16 kHz
    public const int MelBands = 24;
    public const int AuxFeatureCount = 8;
    public const int EmbeddingDimension = (MelBands * 4) + AuxFeatureCount; // 104D
    public const int MinVoicedFrames = 18; // ~200 ms voiced minimum

    const int FftSize = 512;
    const int SpectrumBins = (FftSize / 2) + 1; // 257

    static readonly float[] HannWindow = BuildHannWindow(FrameSamples);
    static readonly float[,] MelFilterbank = BuildMelFilterbank(SampleRate, FftSize, MelBands, 80f, 7600f);
    static readonly float[,] DctMatrix = BuildDctMatrix(MelBands);

    // Frequency bin boundaries for pitch-invariant formant & voice-band ratios.
    static readonly int VoiceBinLow = FreqToBin(300.0);
    static readonly int VoiceBinHigh = FreqToBin(3400.0);
    static readonly int LowFormantStart = FreqToBin(150.0);
    static readonly int LowFormantEnd = FreqToBin(900.0);
    static readonly int MidFormantStart = FreqToBin(600.0);
    static readonly int MidFormantEnd = FreqToBin(2400.0);
    static readonly int HighFormantStart = FreqToBin(1800.0);
    static readonly int HighFormantEnd = FreqToBin(4200.0);
    static readonly int BrightSplitBin = FreqToBin(1500.0);
    static readonly int BrightHighBin = FreqToBin(4500.0);

    /// <summary>Attempts to extract a 104D L2-normalized text-independent speaker embedding from
    /// 16 kHz mono PCM audio. Returns false for silence, pure tones, or broadband noise.</summary>
    public static bool TryExtractEmbedding(
        ReadOnlySpan<float> pcm16kMono,
        out float[]? embedding,
        float rmsGateThreshold = WakeWordOptions.DefaultRmsGateThreshold)
    {
        embedding = null;
        if (pcm16kMono.Length < FrameSamples + (HopSamples * MinVoicedFrames))
        {
            return false;
        }

        // Peak scan to reject dead/muted input and compute soft AGC gain for quiet voices.
        float peakAbs = 0f;
        for (int i = 0; i < pcm16kMono.Length; i++)
        {
            float v = pcm16kMono[i];
            if (float.IsFinite(v))
            {
                float a = MathF.Abs(v);
                if (a > peakAbs)
                {
                    peakAbs = a;
                }
            }
        }

        if (peakAbs < 0.0008f)
        {
            return false;
        }

        int totalFrames = 1 + ((pcm16kMono.Length - FrameSamples) / HopSamples);

        // Auto-calibrate ambient noise floor from the first ~250 ms (25th percentile) capped
        // against peak frame RMS so quiet/whisper speech is preserved while room hum is skipped.
        int calFrames = Math.Min(totalFrames, 25);
        Span<float> calRms = stackalloc float[calFrames];
        float peakFrameRms = 0f;
        for (int f = 0; f < totalFrames; f++)
        {
            float fRms = PcmAudioResampler.ComputeRms(pcm16kMono.Slice(f * HopSamples, FrameSamples));
            if (f < calFrames)
            {
                calRms[f] = fRms;
            }

            if (fRms > peakFrameRms)
            {
                peakFrameRms = fRms;
            }
        }

        calRms.Sort();
        float calFloor = calRms[calFrames / 4];
        float ambientFloor = Math.Min(calFloor, peakFrameRms * 0.18f);
        float minFloor = Math.Min(float.IsFinite(rmsGateThreshold) ? Math.Clamp(rmsGateThreshold, 0.001f, 0.5f) : WakeWordOptions.DefaultRmsGateThreshold, 0.0022f);
        float effectiveGate = Math.Max(minFloor, Math.Min(ambientFloor * 1.7f, peakFrameRms * 0.25f));

        // Soft peak normalization so quiet voices (~0.015 peak) and loud voices (~0.35 peak)
        // yield identical spectral contours without mutating caller buffers.
        const float targetPeak = 0.35f;
        float agcGain = peakAbs < targetPeak ? Math.Clamp(targetPeak / peakAbs, 1f, 25f) : 1f;
        float[] normalizedFrame = new float[FrameSamples];
        var cepstralFrames = new List<float[]>(Math.Min(totalFrames, 256));
        double[] auxSum = new double[AuxFeatureCount];
        Span<float> frameAux = stackalloc float[AuxFeatureCount];

        try
        {
            for (int f = 0; f < totalFrames; f++)
            {
                ReadOnlySpan<float> frame = pcm16kMono.Slice(f * HopSamples, FrameSamples);
                float rms = PcmAudioResampler.ComputeRms(frame);
                if (rms < effectiveGate)
                {
                    continue;
                }

                ReadOnlySpan<float> evalFrame = frame;
                if (agcGain > 1.001f)
                {
                    for (int i = 0; i < FrameSamples; i++)
                    {
                        float s = float.IsFinite(frame[i]) ? frame[i] * agcGain : 0f;
                        normalizedFrame[i] = Math.Clamp(s, -1f, 1f);
                    }

                    evalFrame = normalizedFrame;
                }

                float[] cepstra = new float[MelBands];
                if (!TryExtractVoicedFrame(evalFrame, cepstra, frameAux))
                {
                    continue;
                }

                cepstralFrames.Add(cepstra);
                for (int a = 0; a < AuxFeatureCount; a++)
                {
                    auxSum[a] += frameAux[a];
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(normalizedFrame.AsSpan()));
        }

        int n = cepstralFrames.Count;
        if (n < MinVoicedFrames)
        {
            return false;
        }

        // Pool 24-band log-mel cepstral statistics (mean, std, delta-mean, delta-std)
        // discarding temporal phoneme order for text-independence.
        float[] mean = new float[MelBands];
        for (int t = 0; t < n; t++)
        {
            float[] row = cepstralFrames[t];
            for (int b = 0; b < MelBands; b++)
            {
                mean[b] += row[b];
            }
        }

        float invN = 1f / n;
        for (int b = 0; b < MelBands; b++)
        {
            mean[b] *= invN;
        }

        float[] std = new float[MelBands];
        for (int t = 0; t < n; t++)
        {
            float[] row = cepstralFrames[t];
            for (int b = 0; b < MelBands; b++)
            {
                float d = row[b] - mean[b];
                std[b] += d * d;
            }
        }

        for (int b = 0; b < MelBands; b++)
        {
            std[b] = MathF.Sqrt(std[b] * invN);
        }

        // 1st-order central difference deltas across voiced frames.
        int deltaCount = Math.Max(1, n - 2);
        float[] deltaMean = new float[MelBands];
        float[] deltaSqSum = new float[MelBands];
        if (n >= 3)
        {
            for (int t = 1; t < n - 1; t++)
            {
                float[] prev = cepstralFrames[t - 1];
                float[] next = cepstralFrames[t + 1];
                for (int b = 0; b < MelBands; b++)
                {
                    float delta = 0.5f * (next[b] - prev[b]);
                    deltaMean[b] += delta;
                    deltaSqSum[b] += delta * delta;
                }
            }
        }

        float invDelta = 1f / deltaCount;
        float[] deltaStd = new float[MelBands];
        for (int b = 0; b < MelBands; b++)
        {
            float dm = deltaMean[b] * invDelta;
            deltaMean[b] = dm;
            float variance = MathF.Max(0f, (deltaSqSum[b] * invDelta) - (dm * dm));
            deltaStd[b] = MathF.Sqrt(variance);
        }

        // Assemble 104D embedding with balanced block weights, then L2-normalize.
        float[] result = new float[EmbeddingDimension];
        const float wMean = 1.00f;
        const float wStd = 0.65f;
        const float wDeltaMean = 0.40f;
        const float wDeltaStd = 0.55f;
        const float wAux = 0.90f;

        for (int b = 0; b < MelBands; b++)
        {
            result[b] = mean[b] * wMean;
            result[MelBands + b] = std[b] * wStd;
            result[(MelBands * 2) + b] = deltaMean[b] * wDeltaMean;
            result[(MelBands * 3) + b] = deltaStd[b] * wDeltaStd;
        }

        int auxBase = MelBands * 4;
        for (int a = 0; a < AuxFeatureCount; a++)
        {
            result[auxBase + a] = (float)((auxSum[a] * invN) * wAux);
        }

        AcousticFeatureMath.NormalizeInPlace(result);
        if (!AcousticFeatureMath.IsFiniteUnitVector(result))
        {
            return false;
        }

        embedding = result;
        return true;
    }

    static bool TryExtractVoicedFrame(ReadOnlySpan<float> frame, Span<float> cepstraOut, Span<float> auxOut)
    {
        Complex[] fft = ArrayPool<Complex>.Shared.Rent(FftSize);
        try
        {
            int zeroCrossings = 0;
            float prev = 0f;
            for (int i = 0; i < FrameSamples; i++)
            {
                float s = float.IsFinite(frame[i]) ? Math.Clamp(frame[i], -1f, 1f) : 0f;
                if (i > 0 && ((s >= 0f && prev < 0f) || (s < 0f && prev >= 0f)))
                {
                    zeroCrossings++;
                }

                prev = s;
                fft[i] = new Complex(s * HannWindow[i], 0d);
            }

            for (int i = FrameSamples; i < FftSize; i++)
            {
                fft[i] = Complex.Zero;
            }

            FftInPlace(fft.AsSpan(0, FftSize));

            double totalPower = 0d;
            double voicePower = 0d;
            double logGeoSum = 0d;
            double maxBinPower = 0d;
            int maxBin = 0;
            Span<float> power = stackalloc float[SpectrumBins];

            for (int bin = 0; bin < SpectrumBins; bin++)
            {
                double re = fft[bin].Real;
                double im = fft[bin].Imaginary;
                double p = (re * re) + (im * im);
                power[bin] = (float)p;
                totalPower += p;
                if (p > maxBinPower)
                {
                    maxBinPower = p;
                    maxBin = bin;
                }

                if (bin >= VoiceBinLow && bin <= VoiceBinHigh)
                {
                    voicePower += p;
                    logGeoSum += Math.Log(p + 1e-12);
                }
            }

            if (totalPower <= 1e-10)
            {
                return false;
            }

            // Voiced speech sanity checks (reject pure tones, white/pink noise, clicks).
            double peakNeighborhood = power[maxBin];
            if (maxBin > 0) peakNeighborhood += power[maxBin - 1];
            if (maxBin + 1 < SpectrumBins) peakNeighborhood += power[maxBin + 1];
            if ((peakNeighborhood / totalPower) > 0.88)
            {
                return false;
            }

            float voiceRatio = (float)(voicePower / totalPower);
            if (voiceRatio < 0.28f)
            {
                return false;
            }

            float zcr = (float)zeroCrossings / FrameSamples;
            if (zcr < 0.007f || zcr > 0.42f)
            {
                return false;
            }

            int voiceBins = Math.Max(1, VoiceBinHigh - VoiceBinLow + 1);
            double arithMean = (voicePower / voiceBins) + 1e-12;
            double geoMean = Math.Exp(logGeoSum / voiceBins);
            float flatness = (float)Math.Clamp(geoMean / arithMean, 0d, 1d);
            if (flatness > 0.48f)
            {
                return false;
            }

            // 24-band scale-invariant log-mel energies (normalized by totalPower for volume invariance).
            double invTotal = 1.0 / totalPower;
            Span<float> logMel = stackalloc float[MelBands];
            float melMean = 0f;
            for (int band = 0; band < MelBands; band++)
            {
                double energy = 1e-10;
                for (int bin = 0; bin < SpectrumBins; bin++)
                {
                    float w = MelFilterbank[band, bin];
                    if (w > 0f)
                    {
                        energy += w * power[bin] * invTotal;
                    }
                }

                float lm = (float)Math.Log(energy);
                logMel[band] = lm;
                melMean += lm;
            }

            // Per-frame cepstral mean subtraction for microphone/volume invariance.
            melMean /= MelBands;
            for (int band = 0; band < MelBands; band++)
            {
                logMel[band] -= melMean;
            }

            // DCT-II over 24 mean-subtracted log-mel bands -> 24 cepstral coefficients
            // (with gentle sinusoidal liftering emphasizing vocal-tract formant bands).
            for (int c = 0; c < MelBands; c++)
            {
                double acc = 0d;
                for (int b = 0; b < MelBands; b++)
                {
                    acc += logMel[b] * DctMatrix[c, b];
                }

                // Index 0 is near-zero after mean subtraction; map c=0 to band-weighted energy skew
                // so all 24 cepstral dimensions carry informative speaker timbre.
                cepstraOut[c] = (float)acc;
            }

            // Replace c0 (which is ~0 after per-frame mean subtraction) with low/high mel balance.
            float lowThird = 0f;
            float midThird = 0f;
            float highThird = 0f;
            for (int b = 0; b < 8; b++)
            {
                lowThird += logMel[b];
                midThird += logMel[b + 8];
                highThird += logMel[b + 16];
            }

            lowThird /= 8f;
            midThird /= 8f;
            highThird /= 8f;
            cepstraOut[0] = (midThird - lowThird) * 0.5f;

            // 8 pitch-invariant spectral slope & formant ratio descriptors.
            const float centerBand = (MelBands - 1) * 0.5f; // 11.5
            const float sumSqOffsets = 1150.0f;             // sum_{b=0..23} (b - 11.5)^2
            float tiltNum = 0f;
            for (int b = 0; b < MelBands; b++)
            {
                tiltNum += (b - centerBand) * logMel[b];
            }

            float globalTilt = tiltNum / sumSqOffsets;

            double f1Centroid = BandCentroidHz(power, LowFormantStart, LowFormantEnd, 450.0);
            double f2Centroid = BandCentroidHz(power, MidFormantStart, MidFormantEnd, 1400.0);
            double f3Centroid = BandCentroidHz(power, HighFormantStart, HighFormantEnd, 2600.0);

            float f2f1LogRatio = (float)Math.Log((f2Centroid + 1.0) / (f1Centroid + 1.0));
            float f3f2LogRatio = (float)Math.Log((f3Centroid + 1.0) / (f2Centroid + 1.0));

            double lowBandPower = BandPower(power, LowFormantStart, BrightSplitBin);
            double highBandPower = BandPower(power, BrightSplitBin, BrightHighBin);
            float brightnessLogRatio = (float)Math.Log((highBandPower + 1e-10) / (lowBandPower + 1e-10)) * 0.25f;

            double voiceCentroid = BandCentroidHz(power, VoiceBinLow, VoiceBinHigh, 1200.0);
            double spreadNum = 0d;
            for (int bin = VoiceBinLow; bin <= VoiceBinHigh; bin++)
            {
                double freq = (double)bin * SampleRate / FftSize;
                double d = freq - voiceCentroid;
                spreadNum += power[bin] * d * d;
            }

            float normalizedSpread = (float)(Math.Sqrt(spreadNum / (voicePower + 1e-10)) / 1500.0);

            auxOut[0] = (midThird - lowThird) * 0.35f;
            auxOut[1] = (highThird - midThird) * 0.35f;
            auxOut[2] = globalTilt * 4.0f;
            auxOut[3] = f2f1LogRatio;
            auxOut[4] = f3f2LogRatio;
            auxOut[5] = brightnessLogRatio;
            auxOut[6] = (1.0f - flatness) * 1.5f;
            auxOut[7] = normalizedSpread;
            return true;
        }
        finally
        {
            Array.Clear(fft, 0, FftSize);
            ArrayPool<Complex>.Shared.Return(fft);
        }
    }

    static double BandCentroidHz(ReadOnlySpan<float> power, int binStart, int binEnd, double fallbackHz)
    {
        double weighted = 0d;
        double sum = 0d;
        int start = Math.Clamp(binStart, 0, power.Length - 1);
        int end = Math.Clamp(binEnd, start, power.Length - 1);
        for (int b = start; b <= end; b++)
        {
            double p = power[b];
            double hz = (double)b * SampleRate / FftSize;
            weighted += p * hz;
            sum += p;
        }

        return sum > 1e-12 ? (weighted / sum) : fallbackHz;
    }

    static double BandPower(ReadOnlySpan<float> power, int binStart, int binEnd)
    {
        double sum = 0d;
        int start = Math.Clamp(binStart, 0, power.Length - 1);
        int end = Math.Clamp(binEnd, start, power.Length - 1);
        for (int b = start; b <= end; b++)
        {
            sum += power[b];
        }

        return sum;
    }

    static int FreqToBin(double hz) =>
        Math.Clamp((int)Math.Round(hz * FftSize / SampleRate), 0, SpectrumBins - 1);

    static float[,] BuildDctMatrix(int bands)
    {
        float[,] dct = new float[bands, bands];
        double scale = Math.Sqrt(2.0 / bands);
        for (int k = 0; k < bands; k++)
        {
            // Mild cepstral liftering emphasizing vocal-tract envelope over pitch ripples.
            double lifter = k == 0 ? 1.0 : (1.0 + (0.45 * Math.Sin(Math.PI * k / bands)));
            for (int n = 0; n < bands; n++)
            {
                dct[k, n] = (float)(scale * lifter * Math.Cos(Math.PI * k * (n + 0.5) / bands));
            }
        }

        return dct;
    }

    static void FftInPlace(Span<Complex> buffer)
    {
        int n = buffer.Length;
        int j = 0;
        for (int i = 1; i < n; i++)
        {
            int bit = n >> 1;
            while ((j & bit) != 0)
            {
                j ^= bit;
                bit >>= 1;
            }

            j ^= bit;
            if (i < j)
            {
                (buffer[i], buffer[j]) = (buffer[j], buffer[i]);
            }
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            double angle = -2.0 * Math.PI / len;
            var wlen = new Complex(Math.Cos(angle), Math.Sin(angle));
            int half = len >> 1;
            for (int i = 0; i < n; i += len)
            {
                Complex w = Complex.One;
                for (int k = 0; k < half; k++)
                {
                    Complex u = buffer[i + k];
                    Complex v = buffer[i + k + half] * w;
                    buffer[i + k] = u + v;
                    buffer[i + k + half] = u - v;
                    w *= wlen;
                }
            }
        }
    }

    static float[] BuildHannWindow(int length)
    {
        float[] window = new float[length];
        for (int i = 0; i < length; i++)
        {
            window[i] = (float)(0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (length - 1))));
        }

        return window;
    }

    static float[,] BuildMelFilterbank(int sampleRate, int fftSize, int melBands, float lowHz, float highHz)
    {
        int bins = (fftSize / 2) + 1;
        float[,] bank = new float[melBands, bins];

        float lowMel = HzToMel(lowHz);
        float highMel = HzToMel(highHz);
        int[] binPoints = new int[melBands + 2];

        for (int i = 0; i < binPoints.Length; i++)
        {
            float mel = lowMel + ((highMel - lowMel) * i / (melBands + 1));
            float hz = MelToHz(mel);
            binPoints[i] = Math.Clamp((int)Math.Floor((fftSize + 1) * hz / sampleRate), 0, bins - 1);
        }

        for (int m = 1; m <= melBands; m++)
        {
            int left = binPoints[m - 1];
            int center = Math.Max(binPoints[m], left + 1);
            int right = Math.Max(binPoints[m + 1], center + 1);
            if (right >= bins)
            {
                right = bins - 1;
            }

            for (int k = left; k < center && k < bins; k++)
            {
                bank[m - 1, k] = (float)(k - left) / Math.Max(1, center - left);
            }

            for (int k = center; k <= right && k < bins; k++)
            {
                bank[m - 1, k] = (float)(right - k) / Math.Max(1, right - center);
            }
        }

        return bank;
    }

    static float HzToMel(float hz) => (float)(2595.0 * Math.Log10(1.0 + (hz / 700.0)));
    static float MelToHz(float mel) => (float)(700.0 * (Math.Pow(10.0, mel / 2595.0) - 1.0));
}
