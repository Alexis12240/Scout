using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Scout.Core;

public enum WakeWordState
{
    Disabled = 0,
    PausedBattery = 1,
    ListeningIdle = 2,
    Triggered = 3,
    Enrolling = 4,
    Error = 5
}

/// <summary>Opt-in configuration for the low-power "Hey Scout" wake-word cascade.
/// Strictly disabled by default; never loads Whisper/GPU while listening idle.</summary>
public sealed record WakeWordOptions(
    bool Enabled = false,
    string Phrase = "hey scout",
    float Sensitivity = 0.65f,
    double PreRollSeconds = WakeWordOptions.DefaultPreRollSeconds,
    bool PauseOnBatterySaver = true,
    double CooldownSeconds = 2.5,
    string? DeviceId = null,
    float RmsGateThreshold = WakeWordOptions.DefaultRmsGateThreshold,
    float? MatchThreshold = null)
{
    /// <summary>When what is suspected is read afterwards, the likeness only has to be enough to read it: with the strict one,
    /// the same voice in a quiet room was not even suspected in one of three calls.</summary>
    public const float VerifiedMatchThreshold = 0.62f, VerifiedTemplateFloor = 0.50f;
    public const double DefaultPreRollSeconds = 2.5;
    public const double MinCooldownSeconds = 2.5;
    /// <summary>Calibrated Stage-1 RMS energy gate for real Windows WASAPI laptop/headset mics
    /// where normal conversational speech arrives around RMS 0.003–0.015.</summary>
    public const float DefaultRmsGateThreshold = 0.004f;

    public string NormalizedPhrase()
    {
        if (string.IsNullOrWhiteSpace(Phrase))
        {
            return "hey scout";
        }

        return Phrase.Trim().ToLowerInvariant();
    }

    public float EffectiveSensitivity =>
        float.IsFinite(Sensitivity) ? Math.Clamp(Sensitivity, 0.05f, 0.99f) : 0.65f;

    /// <summary>Maps user sensitivity [0.05..0.99] to a hardened confidence threshold [0.95..0.70].
    /// Higher sensitivity lowers the match threshold while keeping a strict anti-false-positive floor.</summary>
    public float EffectiveMatchThreshold => MatchThreshold is { } own && float.IsFinite(own)
        ? Math.Clamp(own, VerifiedMatchThreshold, 0.96f)
        : Math.Clamp(0.96f - (EffectiveSensitivity * 0.26f), 0.70f, 0.96f);

    public double EffectivePreRollSeconds =>
        double.IsFinite(PreRollSeconds) ? Math.Clamp(PreRollSeconds, 0.25, 5.0) : DefaultPreRollSeconds;

    public int PreRollSampleCount =>
        Math.Max(1, (int)Math.Round(EffectivePreRollSeconds * PcmAudioResampler.TargetSampleRate));

    /// <summary>Enforces a refractory cooldown period of at least 2.5 s after a trigger.</summary>
    public TimeSpan EffectiveCooldown =>
        TimeSpan.FromSeconds(double.IsFinite(CooldownSeconds) ? Math.Clamp(CooldownSeconds, MinCooldownSeconds, 30.0) : MinCooldownSeconds);

    public float EffectiveRmsGateThreshold =>
        float.IsFinite(RmsGateThreshold) ? Math.Clamp(RmsGateThreshold, 0.001f, 0.5f) : DefaultRmsGateThreshold;
}

/// <summary>Compact spectral-temporal feature vector extracted from one enrollment utterance.
/// Contains only normalized log-mel envelope summaries—never raw audio samples.</summary>
public sealed record VoiceEnrollmentSample(
    float[] FeatureVector,
    int ActiveFrameCount,
    float AverageRms,
    DateTimeOffset CapturedUtc);

/// <summary>User-enrolled wake-word acoustic profile stored in-memory or JSON without raw audio.
/// Supports 3-sample enrollment so an interactive wizard can adapt to the user's voice.</summary>
public sealed record VoiceWakeProfile(
    string ProfileId,
    string Phrase,
    int TimeSlots,
    int MelBands,
    float[] CentroidVector,
    float IntraProfileConsistency,
    IReadOnlyList<VoiceEnrollmentSample> Samples,
    DateTimeOffset CreatedUtc,
    SpeakerVoiceprintProfile? SpeakerVoiceprint = null)
{
    public const int RequiredSamples = 3;
    public const int MaxSamples = 6;
    public const int DefaultTimeSlots = 12;
    public const int DefaultMelBands = 16;
    public const int DefaultFeatureLength = DefaultTimeSlots * DefaultMelBands;

    public int FeatureLength => TimeSlots * MelBands;

    public bool IsValid =>
        !string.IsNullOrWhiteSpace(ProfileId)
        && !string.IsNullOrWhiteSpace(Phrase)
        && TimeSlots > 0
        && MelBands > 0
        && CentroidVector is not null
        && CentroidVector.Length == FeatureLength
        && Samples is not null
        && Samples.Count >= RequiredSamples
        && Samples.All(s => s.FeatureVector is not null && s.FeatureVector.Length == FeatureLength && s.ActiveFrameCount > 0)
        && AcousticFeatureMath.IsFiniteUnitVector(CentroidVector)
        && (SpeakerVoiceprint is null || SpeakerVoiceprint.IsValid);

    /// <summary>Gently adapts the profile's text-independent speaker voiceprint memory from a
    /// verified 16 kHz utterance using online EMA so Scout tracks the user's voice across tones
    /// and volumes without ever retaining raw audio.</summary>
    public bool TryAdaptSpeakerMemory(
        ReadOnlySpan<float> pcm16k,
        float alpha = SpeakerVoiceprintProfile.DefaultAdaptationAlpha,
        float rmsGateThreshold = WakeWordOptions.DefaultRmsGateThreshold)
    {
        if (SpeakerVoiceprint is null || !SpeakerVoiceprint.IsValid)
        {
            return false;
        }

        if (!SpeakerVoiceprintExtractor.TryExtractEmbedding(pcm16k, out float[]? embedding, rmsGateThreshold)
            || embedding is null)
        {
            return false;
        }

        return SpeakerVoiceprint.Adapt(embedding, alpha);
    }

    public string ToJson()
    {
        if (!IsValid)
        {
            throw new InvalidOperationException("Cannot serialize an invalid VoiceWakeProfile.");
        }

        return JsonSerializer.Serialize(this);
    }

    public static VoiceWakeProfile FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidDataException("Empty voice wake profile JSON.");
        }

        VoiceWakeProfile? profile;
        try
        {
            profile = JsonSerializer.Deserialize<VoiceWakeProfile>(json);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Malformed voice wake profile JSON.", ex);
        }

        if (profile is null || !profile.IsValid)
        {
            throw new InvalidDataException("Invalid voice wake profile payload.");
        }

        return profile;
    }

    /// <summary>Creates a VoiceWakeProfile from 3 or more 16 kHz mono PCM utterances.
    /// Raw PCM is never retained in the resulting profile.</summary>
    public static VoiceWakeProfile CreateFromPcmSamples(
        string phrase,
        IReadOnlyList<float[]> pcmUtterances,
        float rmsGateThreshold = WakeWordOptions.DefaultRmsGateThreshold,
        DateTimeOffset? createdUtc = null)
    {
        ArgumentNullException.ThrowIfNull(pcmUtterances);
        if (pcmUtterances.Count < RequiredSamples)
        {
            throw new ArgumentException($"At least {RequiredSamples} enrollment samples are required.", nameof(pcmUtterances));
        }

        var session = new VoiceProfileEnrollmentSession(phrase, rmsGateThreshold);
        int count = Math.Min(pcmUtterances.Count, MaxSamples);
        for (int i = 0; i < count; i++)
        {
            float[] utterance = pcmUtterances[i] ?? throw new ArgumentException("Enrollment sample cannot be null.", nameof(pcmUtterances));
            if (!session.TryAddSample(utterance, createdUtc ?? DateTimeOffset.UtcNow, out string? reason))
            {
                throw new InvalidOperationException($"Enrollment sample {i + 1} rejected: {reason}");
            }
        }

        return session.BuildProfile(createdUtc ?? DateTimeOffset.UtcNow);
    }
}

/// <summary>Incremental 3-sample voice enrollment builder for the interactive wake-word wizard.
/// Extracts compact spectral features immediately and never retains raw PCM audio.</summary>
public sealed class VoiceProfileEnrollmentSession
{
    readonly string phrase;
    readonly float rmsGateThreshold;
    readonly List<VoiceEnrollmentSample> samples = [];
    readonly List<float[]> voiceprintEmbeddings = [];

    public VoiceProfileEnrollmentSession(string phrase = "hey scout", float rmsGateThreshold = WakeWordOptions.DefaultRmsGateThreshold)
    {
        this.phrase = string.IsNullOrWhiteSpace(phrase) ? "hey scout" : phrase.Trim().ToLowerInvariant();
        this.rmsGateThreshold = float.IsFinite(rmsGateThreshold) ? Math.Clamp(rmsGateThreshold, 0.001f, 0.5f) : WakeWordOptions.DefaultRmsGateThreshold;
    }

    public int SampleCount => samples.Count;
    public bool IsReady => samples.Count >= VoiceWakeProfile.RequiredSamples;
    public IReadOnlyList<VoiceEnrollmentSample> Samples => samples;

    public bool TryAddSample(ReadOnlySpan<float> pcm16kMono, DateTimeOffset capturedUtc, out string? rejectionReason)
    {
        if (samples.Count >= VoiceWakeProfile.MaxSamples)
        {
            rejectionReason = "enrollment_sample_limit_reached";
            return false;
        }

        if (!AcousticFeatureExtractor.TryExtractUtteranceSample(
                pcm16kMono,
                rmsGateThreshold,
                capturedUtc,
                out VoiceEnrollmentSample? sample,
                out rejectionReason))
        {
            return false;
        }

        samples.Add(sample!);
        if (SpeakerVoiceprintExtractor.TryExtractEmbedding(pcm16kMono, out float[]? vpEmbedding, rmsGateThreshold)
            && vpEmbedding is not null)
        {
            voiceprintEmbeddings.Add(vpEmbedding);
        }

        rejectionReason = null;
        return true;
    }

    public VoiceWakeProfile BuildProfile(DateTimeOffset? createdUtc = null)
    {
        if (samples.Count < VoiceWakeProfile.RequiredSamples)
        {
            throw new InvalidOperationException($"Need at least {VoiceWakeProfile.RequiredSamples} samples to build a wake profile.");
        }

        int len = VoiceWakeProfile.DefaultFeatureLength;
        float[] centroid = new float[len];
        for (int s = 0; s < samples.Count; s++)
        {
            float[] vec = samples[s].FeatureVector;
            for (int i = 0; i < len; i++)
            {
                centroid[i] += vec[i];
            }
        }

        AcousticFeatureMath.NormalizeInPlace(centroid);

        float consistencySum = 0f;
        for (int s = 0; s < samples.Count; s++)
        {
            consistencySum += AcousticFeatureMath.CosineSimilarity(centroid, samples[s].FeatureVector);
        }

        float consistency = Math.Clamp(consistencySum / samples.Count, 0f, 1f);
        DateTimeOffset timestamp = createdUtc ?? DateTimeOffset.UtcNow;
        SpeakerVoiceprintProfile? speakerVoiceprint = voiceprintEmbeddings.Count > 0
            ? SpeakerVoiceprintProfile.FromEmbeddings(voiceprintEmbeddings, timestamp)
            : null;
        return new VoiceWakeProfile(
            ProfileId: Guid.NewGuid().ToString("N"),
            Phrase: phrase,
            TimeSlots: VoiceWakeProfile.DefaultTimeSlots,
            MelBands: VoiceWakeProfile.DefaultMelBands,
            CentroidVector: centroid,
            IntraProfileConsistency: consistency,
            Samples: samples.ToArray(),
            CreatedUtc: timestamp,
            SpeakerVoiceprint: speakerVoiceprint);
    }

    public void Reset()
    {
        samples.Clear();
        voiceprintEmbeddings.Clear();
    }
}

/// <summary>Event raised immediately when Stage-1 CPU detection spots a wake-word candidate,
/// allowing the UI island to appear in &lt;150 ms while Stage-2 Whisper confirms in parallel.</summary>
public sealed record WakeWordCandidateEvent(
    DateTimeOffset TimestampUtc,
    float Confidence,
    string SessionToken,
    string Phrase = "hey scout",
    string EngineId = "");

/// <summary>Event raised when parallel Stage-2 Whisper verification either confirms or cancels
/// a Stage-1 wake-word candidate.</summary>
public sealed record WakeWordConfirmationEvent(
    DateTimeOffset TimestampUtc,
    string SessionToken,
    bool Confirmed,
    string? CancelReason = null,
    double VerificationMs = 0);

/// <summary>Event raised when the wake-word cascade detects "Hey Scout".
/// Hands off a defensive copy of pre-roll audio to trigger Dictation v1—never auto-executes actions.</summary>
public sealed record WakeWordTriggerEvent(
    DateTimeOffset TimestampUtc,
    float Confidence,
    float[] PreRollPcm16k,
    string SessionToken,
    string Phrase = "hey scout",
    string EngineId = "");

/// <summary>Pluggable wake-word detector interface. Implemented by pure-managed AcousticWakeWordEngine
/// and designed to allow swapping in an ONNX openWakeWord engine without changing callers.</summary>
public interface IWakeWordEngine
{
    string EngineId { get; }
    float EvaluateFrame(ReadOnlySpan<float> pcm16kMono);
    void Reset();
}

/// <summary>Pure-managed lightweight Stage-1 wake-word acoustic engine:
/// Pre-gates: Adaptive EMA ambient noise floor SNR gate, voiced-duration gate (320 ms..1700 ms),
/// and ZCR / spectral-flatness / tonality speech sanity checks.
/// Scorer: Banded-DTW + cosine log-mel matcher requiring multi-template consistency across VoiceWakeProfile.
/// Runs deterministically on CPU with minimal allocations and zero native/GPU dependencies.
/// Designed behind IWakeWordEngine so an ONNX openWakeWord neural model can be swapped in as a future Stage-1 upgrade.</summary>
public sealed class AcousticWakeWordEngine : IWakeWordEngine
{
    const int FrameSamples = AcousticFeatureExtractor.FrameSamples;
    const int HopSamples = AcousticFeatureExtractor.HopSamples;
    const int MinSpeechFrames = 30;       // ~320 ms voiced minimum (rejects clicks/claps)
    const int MaxSpeechFrames = 168;      // ~1700 ms voiced maximum (rejects long TV/music/speech bursts)
    const int SilenceHangoverFrames = 28; // 280 ms hangover bridges natural inter-word & voiceless /s/-/k/ gaps at normal volume
    const float MinSnrRatio = 2.4f;       // ~7.6 dB minimum energy ratio over adaptive ambient noise floor
    const float NoiseFloorMin = 0.0012f;
    const float NoiseFloorAlphaAdapt = 0.08f;
    const float MinTemplateConsistencyFloor = 0.70f; // By itself; see VerifiedTemplateFloor.
    const float MinUtteranceTemporalFlux = 0.04f;

    readonly object sync = new();
    readonly float rmsGateThreshold;
    readonly float vadSpeechThreshold;
    readonly float templateFloor;
    readonly float[] sampleRemainder = new float[FrameSamples];
    readonly float[] workFrame = new float[FrameSamples];
    readonly float[] frameMelScratch = new float[VoiceWakeProfile.DefaultMelBands];
    readonly float[] candidateVector = new float[VoiceWakeProfile.DefaultFeatureLength];
    readonly float[] sampleScoresScratch = new float[VoiceWakeProfile.MaxSamples];
    readonly float[,] activeMelFrames = new float[MaxSpeechFrames, VoiceWakeProfile.DefaultMelBands];
    readonly float[] activePcmBuffer = new float[(MaxSpeechFrames * HopSamples) + FrameSamples];

    VoiceWakeProfile? profile;
    int remainderCount;
    int activeFrameCount;
    int activePcmCount;
    int burstElapsedFrames;
    int trailingSilenceFrames;
    bool burstRejectedTooLong;
    float ambientNoiseRms;
    int expectedMinFrames = MinSpeechFrames;
    int expectedMaxFrames = MaxSpeechFrames;

    public AcousticWakeWordEngine(
        VoiceWakeProfile? profile = null,
        float rmsGateThreshold = WakeWordOptions.DefaultRmsGateThreshold,
        float vadSpeechThreshold = 0.45f,
        float templateFloor = MinTemplateConsistencyFloor)
    {
        this.rmsGateThreshold = float.IsFinite(rmsGateThreshold) ? Math.Clamp(rmsGateThreshold, 0.001f, 0.5f) : WakeWordOptions.DefaultRmsGateThreshold;
        this.vadSpeechThreshold = float.IsFinite(vadSpeechThreshold) ? Math.Clamp(vadSpeechThreshold, 0.05f, 0.95f) : 0.45f;
        this.templateFloor = float.IsFinite(templateFloor) ? Math.Clamp(templateFloor, WakeWordOptions.VerifiedTemplateFloor, 0.95f) : MinTemplateConsistencyFloor;
        ambientNoiseRms = this.rmsGateThreshold * 0.45f;
        UpdateProfile(profile);
    }

    public string EngineId => "acoustic-logmel-v1";

    /// <summary>Current EMA-tracked ambient noise floor RMS (diagnostic/test visibility).</summary>
    public float AmbientNoiseFloorRms
    {
        get
        {
            lock (sync)
            {
                return ambientNoiseRms;
            }
        }
    }

    public VoiceWakeProfile? ActiveProfile
    {
        get
        {
            lock (sync)
            {
                return profile;
            }
        }
    }

    public void UpdateProfile(VoiceWakeProfile? nextProfile)
    {
        lock (sync)
        {
            if (nextProfile is not null && !nextProfile.IsValid)
            {
                throw new ArgumentException("VoiceWakeProfile is not valid.", nameof(nextProfile));
            }

            profile = nextProfile;
            if (nextProfile is not null)
            {
                double avgFrames = nextProfile.Samples.Average(s => s.ActiveFrameCount);
                expectedMinFrames = Math.Clamp((int)Math.Floor(avgFrames * 0.50), MinSpeechFrames, MaxSpeechFrames - 8);
                expectedMaxFrames = Math.Clamp((int)Math.Ceiling(avgFrames * 1.75), expectedMinFrames + 12, MaxSpeechFrames);
            }
            else
            {
                expectedMinFrames = MinSpeechFrames;
                expectedMaxFrames = MaxSpeechFrames;
            }

            ResetLocked();
        }
    }

    public float EvaluateFrame(ReadOnlySpan<float> pcm16kMono)
    {
        if (pcm16kMono.IsEmpty)
        {
            return 0f;
        }

        lock (sync)
        {
            if (profile is null)
            {
                return 0f;
            }

            float bestConfidence = 0f;
            int offset = 0;
            while (offset < pcm16kMono.Length)
            {
                int needed = FrameSamples - remainderCount;
                int take = Math.Min(needed, pcm16kMono.Length - offset);
                pcm16kMono.Slice(offset, take).CopyTo(sampleRemainder.AsSpan(remainderCount, take));
                remainderCount += take;
                offset += take;

                if (remainderCount < FrameSamples)
                {
                    break;
                }

                sampleRemainder.AsSpan(0, FrameSamples).CopyTo(workFrame);
                // Advance sliding buffer by HopSamples (10 ms).
                int keep = FrameSamples - HopSamples;
                Array.Copy(sampleRemainder, HopSamples, sampleRemainder, 0, keep);
                remainderCount = keep;

                float frameScore = ProcessAnalysisFrameLocked(workFrame, profile);
                if (frameScore > bestConfidence)
                {
                    bestConfidence = frameScore;
                }
            }

            return bestConfidence;
        }
    }

    public void Reset()
    {
        lock (sync)
        {
            ResetLocked();
        }
    }

    /// <summary>Gently adapts the active profile's text-independent speaker voiceprint memory
    /// from a verified 16 kHz utterance using online EMA.</summary>
    public bool TryAdaptSpeakerMemory(
        ReadOnlySpan<float> pcm16k,
        float alpha = SpeakerVoiceprintProfile.DefaultAdaptationAlpha)
    {
        lock (sync)
        {
            return profile is not null && profile.TryAdaptSpeakerMemory(pcm16k, alpha, rmsGateThreshold);
        }
    }

    float ProcessAnalysisFrameLocked(ReadOnlySpan<float> frame, VoiceWakeProfile activeProfile)
    {
        float rms = PcmAudioResampler.ComputeRms(frame);
        float dynamicEnergyGate = Math.Max(rmsGateThreshold, Math.Max(ambientNoiseRms, NoiseFloorMin) * MinSnrRatio);
        if (rms < dynamicEnergyGate)
        {
            // Track ambient noise floor with EMA when idle or falling so steady fan/AC/background
            // audio does not trigger, without letting inter-syllable dips corrupt speech bursts.
            if (activeFrameCount == 0 || rms < ambientNoiseRms)
            {
                ambientNoiseRms = ((1f - NoiseFloorAlphaAdapt) * ambientNoiseRms) + (NoiseFloorAlphaAdapt * rms);
            }

            return HandleNonSpeechFrameLocked(activeProfile);
        }

        float vadProb = AcousticFeatureExtractor.ExtractFrameLogMelAndVad(frame, frameMelScratch);
        if (vadProb < vadSpeechThreshold)
        {
            // Non-speech loud frame (white/pink noise, pure tonal hum, steady mechanical noise):
            // adapt ambient noise floor upward only outside an active speech burst so voiceless
            // consonants (/s/, /k/, /t/) inside "Hey Scout" do not spike the noise floor.
            if (activeFrameCount == 0)
            {
                ambientNoiseRms = ((1f - NoiseFloorAlphaAdapt) * ambientNoiseRms) + (NoiseFloorAlphaAdapt * rms);
            }

            return HandleNonSpeechFrameLocked(activeProfile);
        }

        burstElapsedFrames += 1 + trailingSilenceFrames;
        trailingSilenceFrames = 0;

        // Voiced duration upper gate: reject overly long continuous non-phrase bursts (> 1700 ms).
        if (burstRejectedTooLong || burstElapsedFrames > MaxSpeechFrames || activeFrameCount >= MaxSpeechFrames)
        {
            burstRejectedTooLong = true;
            return 0f;
        }

        for (int b = 0; b < VoiceWakeProfile.DefaultMelBands; b++)
        {
            activeMelFrames[activeFrameCount, b] = frameMelScratch[b];
        }

        if (activePcmCount == 0)
        {
            int copyLen = Math.Min(FrameSamples, activePcmBuffer.Length);
            frame.Slice(0, copyLen).CopyTo(activePcmBuffer);
            activePcmCount = copyLen;
        }
        else if (activePcmCount + HopSamples <= activePcmBuffer.Length)
        {
            frame.Slice(FrameSamples - HopSamples, HopSamples).CopyTo(activePcmBuffer.AsSpan(activePcmCount, HopSamples));
            activePcmCount += HopSamples;
        }

        activeFrameCount++;

        // Voiced duration lower gate: reject ultra-short clicks/claps (< 320 ms).
        if (activeFrameCount < expectedMinFrames)
        {
            return 0f;
        }

        // Evaluate every 2 hops (~20 ms) once minimum utterance length is reached to keep CPU minimal.
        if ((activeFrameCount & 1) != 0 && activeFrameCount < expectedMaxFrames)
        {
            return 0f;
        }

        return EvaluateAccumulatedFramesLocked(activeProfile);
    }

    float HandleNonSpeechFrameLocked(VoiceWakeProfile activeProfile)
    {
        if (activeFrameCount == 0 && !burstRejectedTooLong)
        {
            return 0f;
        }

        trailingSilenceFrames++;
        if (trailingSilenceFrames < SilenceHangoverFrames)
        {
            return 0f;
        }

        float endScore = burstRejectedTooLong ? 0f : EvaluateAccumulatedFramesLocked(activeProfile);
        ClearActivePcmLocked();
        activeFrameCount = 0;
        burstElapsedFrames = 0;
        trailingSilenceFrames = 0;
        burstRejectedTooLong = false;
        return endScore;
    }

    float EvaluateAccumulatedFramesLocked(VoiceWakeProfile activeProfile)
    {
        if (burstRejectedTooLong || activeFrameCount < expectedMinFrames || activeFrameCount > MaxSpeechFrames)
        {
            return 0f;
        }

        if (activeFrameCount <= expectedMaxFrames)
        {
            return ScoreWindowLocked(0, activeFrameCount, activeProfile);
        }

        return 0f;
    }

    float ScoreWindowLocked(int startFrame, int frameCount, VoiceWakeProfile activeProfile)
    {
        if (frameCount < MinSpeechFrames || frameCount > MaxSpeechFrames)
        {
            return 0f;
        }

        AcousticFeatureExtractor.PoolFramesToVector(
            activeMelFrames,
            startFrame,
            frameCount,
            activeProfile.TimeSlots,
            activeProfile.MelBands,
            candidateVector);

        // Stationary non-speech guard: genuine two-syllable wake phrases exhibit temporal spectral flux.
        float temporalFlux = AcousticFeatureMath.ComputeSlotTemporalFlux(
            candidateVector,
            activeProfile.TimeSlots,
            activeProfile.MelBands);
        if (temporalFlux < MinUtteranceTemporalFlux)
        {
            return 0f;
        }

        float centroidSim = AcousticFeatureMath.CombinedDtwCosineSimilarity(
            candidateVector,
            activeProfile.CentroidVector,
            activeProfile.TimeSlots,
            activeProfile.MelBands);

        int sampleCount = Math.Min(activeProfile.Samples.Count, sampleScoresScratch.Length);
        if (sampleCount == 0)
        {
            return 0f;
        }

        for (int i = 0; i < sampleCount; i++)
        {
            sampleScoresScratch[i] = AcousticFeatureMath.CombinedDtwCosineSimilarity(
                candidateVector,
                activeProfile.Samples[i].FeatureVector,
                activeProfile.TimeSlots,
                activeProfile.MelBands);
        }

        // Sort descending to extract best and median/second-best template scores.
        Array.Sort(sampleScoresScratch, 0, sampleCount);
        Array.Reverse(sampleScoresScratch, 0, sampleCount);

        float bestSampleSim = sampleScoresScratch[0];
        float medianSampleSim = sampleCount >= 3
            ? sampleScoresScratch[sampleCount / 2]
            : sampleScoresScratch[sampleCount - 1];

        // Multi-template consistency gate: require both centroid and median/second-best template
        // to clear the consistency floor so a single noisy template cannot fire on random speech.
        bool passedConsistency = medianSampleSim >= templateFloor
            && centroidSim >= templateFloor;
        float phraseScore = passedConsistency
            ? Math.Clamp((0.45f * centroidSim) + (0.25f * bestSampleSim) + (0.30f * medianSampleSim), 0f, 1f)
            : Math.Clamp(Math.Min(centroidSim, medianSampleSim) * 0.70f, 0f, 1f);

        // The voiceprint is text-independent: anything the owner says matches it. It may only veto a
        // phrase match from another speaker, never add score to one.
        SpeakerVoiceprintProfile? voiceprint = activeProfile.SpeakerVoiceprint;
        const int minVoiceprintSamples = SpeakerVoiceprintExtractor.FrameSamples
            + (SpeakerVoiceprintExtractor.HopSamples * SpeakerVoiceprintExtractor.MinVoicedFrames);
        if (voiceprint is { IsValid: true }
            && activePcmCount >= minVoiceprintSamples
            && (phraseScore >= 0.45f || bestSampleSim >= 0.72f)
            && SpeakerVoiceprintExtractor.TryExtractEmbedding(
                activePcmBuffer.AsSpan(0, activePcmCount),
                out float[]? candidateEmbedding,
                rmsGateThreshold)
            && candidateEmbedding is not null)
        {
            float speakerScore = voiceprint.ScoreSpeakerMatch(candidateEmbedding);

            // Reject other speakers / background TV even if phonetic contour loosely overlaps.
            if (speakerScore < 0.52f)
            {
                return Math.Clamp(phraseScore * (0.40f + (0.60f * speakerScore)), 0f, 1f);
            }

        }

        return phraseScore;
    }

    void ClearActivePcmLocked()
    {
        if (activePcmCount > 0)
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(activePcmBuffer.AsSpan(0, activePcmCount)));
            activePcmCount = 0;
        }
    }

    void ResetLocked()
    {
        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(sampleRemainder.AsSpan()));
        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(workFrame.AsSpan()));
        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(activePcmBuffer.AsSpan()));
        Array.Clear(frameMelScratch);
        Array.Clear(candidateVector);
        Array.Clear(sampleScoresScratch);
        Array.Clear(activeMelFrames);
        remainderCount = 0;
        activeFrameCount = 0;
        activePcmCount = 0;
        burstElapsedFrames = 0;
        trailingSilenceFrames = 0;
        burstRejectedTooLong = false;
        ambientNoiseRms = rmsGateThreshold * 0.45f;
    }
}

/// <summary>Pure-managed 16 kHz spectral front-end (Hann window, 512-pt radix-2 FFT,
/// 16-band triangular Mel filterbank, and Silero-compatible voice-band/ZCR VAD).</summary>
internal static class AcousticFeatureExtractor
{
    internal const int SampleRate = PcmAudioResampler.TargetSampleRate;
    internal const int FrameSamples = 400; // 25 ms at 16 kHz
    internal const int HopSamples = 160;   // 10 ms at 16 kHz
    const int FftSize = 512;
    const int SpectrumBins = (FftSize / 2) + 1; // 257
    const int MelBands = VoiceWakeProfile.DefaultMelBands;
    const int MinEnrollmentFrames = 30; // ~320 ms active speech minimum (rejects clicks/claps)

    static readonly float[] HannWindow = BuildHannWindow(FrameSamples);
    static readonly float[,] MelFilterbank = BuildMelFilterbank(SampleRate, FftSize, MelBands, 120f, 7600f);
    static readonly int VoiceBinLow = (int)Math.Floor(300.0 * FftSize / SampleRate);
    static readonly int VoiceBinHigh = (int)Math.Ceiling(3400.0 * FftSize / SampleRate);

    internal static bool TryExtractUtteranceSample(
        ReadOnlySpan<float> pcm16kMono,
        float rmsGateThreshold,
        DateTimeOffset capturedUtc,
        out VoiceEnrollmentSample? sample,
        out string? rejectionReason)
    {
        sample = null;
        if (pcm16kMono.Length < FrameSamples + (HopSamples * MinEnrollmentFrames))
        {
            rejectionReason = "utterance_too_short";
            return false;
        }

        // Reject dead/muted microphone (near-zero signal across entire clip).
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

        if (peakAbs < 0.001f)
        {
            rejectionReason = "insufficient_speech_activity";
            return false;
        }

        int totalFrames = 1 + ((pcm16kMono.Length - FrameSamples) / HopSamples);

        // Auto-calibrate ambient noise floor from the initial ~250 ms (25 frames) using the 25th
        // percentile, capped against the clip's peak frame RMS so immediate speech onset from
        // frame 0 never biases the room-silence estimate above the speech itself.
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
        float ambientFloorRms = Math.Min(calFloor, peakFrameRms * 0.18f);

        // Allow normal conversational mics (RMS ~0.003..0.015) while requiring clear speech above
        // the auto-calibrated ambient floor.
        float minSpeechFloor = Math.Min(rmsGateThreshold, 0.003f);
        float effectiveRmsGate = Math.Max(minSpeechFloor, Math.Min(ambientFloorRms * 1.8f, peakFrameRms * 0.30f));

        // Soft AGC / peak normalization so quiet laptop/headset mics produce full-strength templates
        // without mutating caller memory.
        const float targetPeak = 0.35f;
        float agcGain = peakAbs < targetPeak ? Math.Clamp(targetPeak / peakAbs, 1f, 20f) : 1f;
        float[] normalizedFrame = new float[FrameSamples];
        var activeRows = new List<float[]>(Math.Min(totalFrames, 200));
        double rmsSum = 0d;

        try
        {
            for (int f = 0; f < totalFrames; f++)
            {
                ReadOnlySpan<float> frame = pcm16kMono.Slice(f * HopSamples, FrameSamples);
                float rms = PcmAudioResampler.ComputeRms(frame);
                if (rms < effectiveRmsGate)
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

                float[] mel = new float[MelBands];
                float vad = ExtractFrameLogMelAndVad(evalFrame, mel);
                if (vad < 0.30f)
                {
                    continue;
                }

                activeRows.Add(mel);
                rmsSum += rms;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(normalizedFrame.AsSpan()));
        }

        if (activeRows.Count < MinEnrollmentFrames)
        {
            rejectionReason = "insufficient_speech_activity";
            return false;
        }

        int rows = activeRows.Count;
        float[,] matrix = new float[rows, MelBands];
        for (int r = 0; r < rows; r++)
        {
            for (int b = 0; b < MelBands; b++)
            {
                matrix[r, b] = activeRows[r][b];
            }
        }

        float[] vector = new float[VoiceWakeProfile.DefaultFeatureLength];
        PoolFramesToVector(matrix, 0, rows, VoiceWakeProfile.DefaultTimeSlots, MelBands, vector);
        if (!AcousticFeatureMath.IsFiniteUnitVector(vector))
        {
            rejectionReason = "degenerate_spectral_profile";
            return false;
        }

        sample = new VoiceEnrollmentSample(
            FeatureVector: vector,
            ActiveFrameCount: rows,
            AverageRms: (float)(rmsSum / rows),
            CapturedUtc: capturedUtc);
        rejectionReason = null;
        return true;
    }

    internal static float ExtractFrameLogMelAndVad(ReadOnlySpan<float> frame, Span<float> melOutput)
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
            Span<float> powerSpectrum = stackalloc float[SpectrumBins];

            for (int bin = 0; bin < SpectrumBins; bin++)
            {
                double re = fft[bin].Real;
                double im = fft[bin].Imaginary;
                double p = (re * re) + (im * im);
                powerSpectrum[bin] = (float)p;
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

            // Compute 16 scale-invariant log-mel band energies (normalized by totalPower so
            // quiet laptop mics and loud headsets produce identical spectral contours).
            double invTotalPower = totalPower > 1e-12 ? (1.0 / totalPower) : 0d;
            float mean = 0f;
            for (int band = 0; band < MelBands; band++)
            {
                double energy = 1e-10;
                for (int bin = 0; bin < SpectrumBins; bin++)
                {
                    float w = MelFilterbank[band, bin];
                    if (w > 0f)
                    {
                        energy += w * powerSpectrum[bin] * invTotalPower;
                    }
                }

                float logE = (float)Math.Log(energy);
                melOutput[band] = logE;
                mean += logE;
            }

            // Per-frame cepstral mean subtraction for gain/microphone invariance.
            mean /= MelBands;
            for (int band = 0; band < MelBands; band++)
            {
                melOutput[band] -= mean;
            }

            // Gentle linear spectral-tilt normalization across the 16 mel bands so off-axis
            // distance / room-reverb high-frequency rolloff does not collapse similarity while
            // still preserving gross bright-vs-dark phonetic contrasts.
            const float centerBand = (MelBands - 1) * 0.5f; // 7.5
            const float sumBandOffsetSq = 340.0f;           // sum_{b=0..15} (b - 7.5)^2
            const float tiltRemovalFactor = 0.50f;
            float tiltNumerator = 0f;
            for (int band = 0; band < MelBands; band++)
            {
                tiltNumerator += (band - centerBand) * melOutput[band];
            }

            float tiltSlope = (tiltNumerator / sumBandOffsetSq) * tiltRemovalFactor;
            for (int band = 0; band < MelBands; band++)
            {
                melOutput[band] -= tiltSlope * (band - centerBand);
            }

            // Hardened speech sanity check:
            // 1. Reject pure tonal beeps/hums (energy concentrated in a single narrow FFT peak).
            // 2. Reject broadband white/pink noise (high spectral flatness or excessive ZCR).
            // 3. Require concentrated voice-band energy (300..3400 Hz) and speech-plausible ZCR.
            if (totalPower <= 1e-10)
            {
                return 0f;
            }

            double peakNeighborhoodPower = powerSpectrum[maxBin];
            if (maxBin > 0)
            {
                peakNeighborhoodPower += powerSpectrum[maxBin - 1];
            }

            if (maxBin + 1 < SpectrumBins)
            {
                peakNeighborhoodPower += powerSpectrum[maxBin + 1];
            }

            float peakConcentration = (float)(peakNeighborhoodPower / totalPower);
            if (peakConcentration > 0.88f)
            {
                return 0f;
            }

            float voiceRatio = (float)(voicePower / totalPower);
            if (voiceRatio < 0.30f)
            {
                return 0f;
            }

            float zcr = (float)zeroCrossings / FrameSamples;
            if (zcr < 0.008f || zcr > 0.42f)
            {
                return 0f;
            }

            float zcrScore = zcr is >= 0.015f and <= 0.30f ? 1.0f : 0.45f;

            int voiceBinCount = Math.Max(1, VoiceBinHigh - VoiceBinLow + 1);
            double arithMean = (voicePower / voiceBinCount) + 1e-12;
            double geoMean = Math.Exp(logGeoSum / voiceBinCount);
            float flatness = (float)Math.Clamp(geoMean / arithMean, 0d, 1d);
            if (flatness > 0.48f)
            {
                return 0f;
            }

            float tonality = 1.0f - flatness;
            float vad = (0.50f * voiceRatio) + (0.30f * tonality) + (0.20f * zcrScore);
            return Math.Clamp(vad, 0f, 1f);
        }
        finally
        {
            Array.Clear(fft, 0, FftSize);
            ArrayPool<Complex>.Shared.Return(fft);
        }
    }

    internal static void PoolFramesToVector(
        float[,] melFrames,
        int startFrame,
        int frameCount,
        int timeSlots,
        int melBands,
        Span<float> outputVector)
    {
        outputVector.Clear();
        if (frameCount <= 0)
        {
            return;
        }

        for (int slot = 0; slot < timeSlots; slot++)
        {
            int from = startFrame + (int)Math.Floor((double)slot * frameCount / timeSlots);
            int to = startFrame + (int)Math.Ceiling((double)(slot + 1) * frameCount / timeSlots);
            if (to <= from)
            {
                to = Math.Min(startFrame + frameCount, from + 1);
            }

            int count = Math.Max(1, to - from);
            int baseIdx = slot * melBands;
            for (int b = 0; b < melBands; b++)
            {
                float sum = 0f;
                for (int r = from; r < to; r++)
                {
                    sum += melFrames[r, b];
                }

                outputVector[baseIdx + b] = sum / count;
            }
        }

        AcousticFeatureMath.NormalizeInPlace(outputVector);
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
        float[] melPoints = new float[melBands + 2];
        int[] binPoints = new int[melBands + 2];

        for (int i = 0; i < melPoints.Length; i++)
        {
            melPoints[i] = lowMel + ((highMel - lowMel) * i / (melBands + 1));
            float hz = MelToHz(melPoints[i]);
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

internal static class AcousticFeatureMath
{
    internal static void NormalizeInPlace(Span<float> vector)
    {
        double sumSq = 0d;
        for (int i = 0; i < vector.Length; i++)
        {
            float v = vector[i];
            if (!float.IsFinite(v))
            {
                vector[i] = 0f;
                continue;
            }

            sumSq += (double)v * v;
        }

        if (sumSq <= 1e-12)
        {
            vector.Clear();
            return;
        }

        float invNorm = (float)(1.0 / Math.Sqrt(sumSq));
        for (int i = 0; i < vector.Length; i++)
        {
            vector[i] *= invNorm;
        }
    }

    internal static float CosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length == 0 || a.Length != b.Length)
        {
            return 0f;
        }

        double dot = 0d;
        for (int i = 0; i < a.Length; i++)
        {
            dot += (double)a[i] * b[i];
        }

        if (!double.IsFinite(dot))
        {
            return 0f;
        }

        return (float)Math.Clamp(dot, -1d, 1d);
    }

    internal static bool IsFiniteUnitVector(ReadOnlySpan<float> vector)
    {
        if (vector.IsEmpty)
        {
            return false;
        }

        double sumSq = 0d;
        for (int i = 0; i < vector.Length; i++)
        {
            if (!float.IsFinite(vector[i]))
            {
                return false;
            }

            sumSq += (double)vector[i] * vector[i];
        }

        double norm = Math.Sqrt(sumSq);
        return norm is >= 0.98 and <= 1.02;
    }

    internal static float SlotCosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length == 0 || a.Length != b.Length)
        {
            return 0f;
        }

        double dot = 0d;
        double normA = 0d;
        double normB = 0d;
        for (int i = 0; i < a.Length; i++)
        {
            double va = a[i];
            double vb = b[i];
            dot += va * vb;
            normA += va * va;
            normB += vb * vb;
        }

        double denom = Math.Sqrt(normA * normB);
        if (denom <= 1e-12 || !double.IsFinite(denom))
        {
            return 0f;
        }

        return (float)Math.Clamp(dot / denom, -1d, 1d);
    }

    /// <summary>Combines global cosine similarity with Sakoe-Chiba banded DTW (band=2) across time slots
    /// to tolerate slight speaking-rate differences while rejecting misaligned speech contours.</summary>
    internal static float CombinedDtwCosineSimilarity(
        ReadOnlySpan<float> a,
        ReadOnlySpan<float> b,
        int timeSlots,
        int melBands)
    {
        if (timeSlots <= 0 || melBands <= 0 || a.Length != timeSlots * melBands || b.Length != a.Length)
        {
            return 0f;
        }

        float globalCosine = Math.Max(0f, CosineSimilarity(a, b));
        if (globalCosine <= 0f)
        {
            return 0f;
        }

        const int band = 2;
        const float inf = 1e6f;
        int stride = timeSlots + 1;
        Span<float> dp = stackalloc float[stride * stride];
        dp.Fill(inf);
        dp[0] = 0f;

        for (int i = 1; i <= timeSlots; i++)
        {
            int jMin = Math.Max(1, i - band);
            int jMax = Math.Min(timeSlots, i + band);
            ReadOnlySpan<float> slotA = a.Slice((i - 1) * melBands, melBands);
            for (int j = jMin; j <= jMax; j++)
            {
                ReadOnlySpan<float> slotB = b.Slice((j - 1) * melBands, melBands);
                float cost = 1f - SlotCosineSimilarity(slotA, slotB);
                float bestPrev = Math.Min(
                    dp[((i - 1) * stride) + j - 1],
                    Math.Min(dp[((i - 1) * stride) + j], dp[(i * stride) + j - 1]));
                dp[(i * stride) + j] = cost + bestPrev;
            }
        }

        float totalCost = dp[(timeSlots * stride) + timeSlots];
        if (!float.IsFinite(totalCost) || totalCost >= inf * 0.5f)
        {
            return 0f;
        }

        float dtwSim = Math.Clamp(1f - (totalCost / timeSlots), 0f, 1f);
        return Math.Clamp((0.55f * globalCosine) + (0.45f * dtwSim), 0f, 1f);
    }

    /// <summary>Measures mean slot-to-slot spectral change across the utterance.
    /// Stationary tones/hums/chords have near-zero flux; multi-syllable speech has clear modulation.</summary>
    internal static float ComputeSlotTemporalFlux(ReadOnlySpan<float> vector, int timeSlots, int melBands)
    {
        if (timeSlots < 2 || melBands <= 0 || vector.Length != timeSlots * melBands)
        {
            return 0f;
        }

        float fluxSum = 0f;
        for (int t = 1; t < timeSlots; t++)
        {
            ReadOnlySpan<float> prev = vector.Slice((t - 1) * melBands, melBands);
            ReadOnlySpan<float> curr = vector.Slice(t * melBands, melBands);
            fluxSum += 1f - SlotCosineSimilarity(prev, curr);
        }

        return fluxSum / (timeSlots - 1);
    }
}
