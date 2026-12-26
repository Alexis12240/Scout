using System.Diagnostics;
using System.Reflection;
using Scout;
using Scout.Core;

int passed = 0;

void Check(bool condition, string name)
{
    if (!condition)
    {
        throw new InvalidOperationException($"FAIL: {name}");
    }

    passed++;
}

void CheckThrows<TException>(Action action, string name) where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        passed++;
        return;
    }

    throw new InvalidOperationException($"FAIL (expected {typeof(TException).Name}): {name}");
}

// Synthetic 16 kHz two-syllable formant-modulated "Hey Scout" pattern:
// Syllable 1 ("Hey"): mid-low F1 (~450 Hz) + high F2 (~2100 Hz) + breathy harmonic
// Brief inter-syllable dip
// Syllable 2 ("Scout"): sibilant onset (~4200 Hz) + vowel (~750 Hz + ~1250 Hz)
static float[] SynthesizeHeyScout(
    float gain = 0.25f,
    float pitchShift = 1.0f,
    float durationScale = 1.0f,
    float noiseLevel = 0.002f,
    int seed = 42)
{
    int sr = PcmAudioResampler.TargetSampleRate;
    int totalSamples = (int)Math.Round(sr * 0.72 * durationScale);
    float[] pcm = new float[totalSamples];
    var rng = new Random(seed);

    for (int i = 0; i < totalSamples; i++)
    {
        double u = (double)i / totalSamples; // normalized utterance progress [0..1]
        double t = (double)i / sr;
        double sample = 0d;

        if (u < 0.38)
        {
            // Syllable 1 ("Hey"): rising envelope, strong 480 Hz + 1950 Hz + 2800 Hz
            double env = Math.Sin(Math.PI * (u / 0.38));
            double f1 = 480.0 * pitchShift;
            double f2 = 1950.0 * pitchShift;
            double f3 = 2800.0 * pitchShift;
            sample = env * (
                (0.55 * Math.Sin(2.0 * Math.PI * f1 * t)) +
                (0.32 * Math.Sin(2.0 * Math.PI * f2 * t)) +
                (0.13 * Math.Sin(2.0 * Math.PI * f3 * t)));
        }
        else if (u < 0.48)
        {
            // Brief inter-syllable dip
            sample = 0.04 * Math.Sin(2.0 * Math.PI * 350.0 * t);
        }
        else if (u < 0.60)
        {
            // Sibilant /s/ onset of "Scout" (~3800-5200 Hz)
            double env = Math.Sin(Math.PI * ((u - 0.48) / 0.12));
            sample = env * (
                (0.45 * Math.Sin(2.0 * Math.PI * 3900.0 * pitchShift * t)) +
                (0.35 * Math.Sin(2.0 * Math.PI * 4900.0 * pitchShift * t)) +
                (0.20 * ((rng.NextDouble() * 2.0) - 1.0)));
        }
        else
        {
            // Vowel nucleus of "Scout" (~720 Hz + 1220 Hz + 2450 Hz)
            double env = Math.Sin(Math.PI * ((u - 0.60) / 0.40));
            double f1 = 720.0 * pitchShift;
            double f2 = 1220.0 * pitchShift;
            double f3 = 2450.0 * pitchShift;
            sample = env * (
                (0.58 * Math.Sin(2.0 * Math.PI * f1 * t)) +
                (0.30 * Math.Sin(2.0 * Math.PI * f2 * t)) +
                (0.12 * Math.Sin(2.0 * Math.PI * f3 * t)));
        }

        double noise = ((rng.NextDouble() * 2.0) - 1.0) * noiseLevel;
        pcm[i] = Math.Clamp((float)((sample * gain) + noise), -1f, 1f);
    }

    return pcm;
}

// Contrasting non-matching acoustic pattern (completely different spectral & temporal contour)
static float[] SynthesizeDifferentPhrase(float gain = 0.25f, int seed = 99)
{
    int sr = PcmAudioResampler.TargetSampleRate;
    int totalSamples = (int)Math.Round(sr * 0.72);
    float[] pcm = new float[totalSamples];
    var rng = new Random(seed);

    for (int i = 0; i < totalSamples; i++)
    {
        double u = (double)i / totalSamples;
        double t = (double)i / sr;
        double sample;

        if (u < 0.50)
        {
            // High-frequency bright burst first (inverted compared to "Hey Scout")
            double env = Math.Sin(Math.PI * (u / 0.50));
            sample = env * (
                (0.55 * Math.Sin(2.0 * Math.PI * 3100.0 * t)) +
                (0.45 * Math.Sin(2.0 * Math.PI * 5600.0 * t)));
        }
        else
        {
            // Deep low rumble second
            double env = Math.Sin(Math.PI * ((u - 0.50) / 0.50));
            sample = env * (
                (0.70 * Math.Sin(2.0 * Math.PI * 220.0 * t)) +
                (0.30 * Math.Sin(2.0 * Math.PI * 340.0 * t)));
        }

        double noise = ((rng.NextDouble() * 2.0) - 1.0) * 0.002;
        pcm[i] = Math.Clamp((float)((sample * gain) + noise), -1f, 1f);
    }

    return pcm;
}

// Realistic voiced two-syllable speech pattern with distinct formant trajectory (e.g. "open notes")
static float[] SynthesizeAlternativeSpeechPhrase(float gain = 0.25f, int seed = 109)
{
    int sr = PcmAudioResampler.TargetSampleRate;
    int totalSamples = (int)Math.Round(sr * 0.72);
    float[] pcm = new float[totalSamples];
    var rng = new Random(seed);

    for (int i = 0; i < totalSamples; i++)
    {
        double u = (double)i / totalSamples;
        double t = (double)i / sr;
        double sample;

        if (u < 0.45)
        {
            // Syllable 1: low-mid rounded vowel (~380 Hz + 860 Hz + 2600 Hz)
            double env = Math.Sin(Math.PI * (u / 0.45));
            sample = env * (
                (0.50 * Math.Sin(2.0 * Math.PI * 380.0 * t)) +
                (0.35 * Math.Sin(2.0 * Math.PI * 860.0 * t)) +
                (0.15 * Math.Sin(2.0 * Math.PI * 2600.0 * t)));
        }
        else if (u < 0.55)
        {
            sample = 0.03 * Math.Sin(2.0 * Math.PI * 400.0 * t);
        }
        else
        {
            // Syllable 2: high front vowel (~1450 Hz + 2350 Hz + 3100 Hz)
            double env = Math.Sin(Math.PI * ((u - 0.55) / 0.45));
            sample = env * (
                (0.45 * Math.Sin(2.0 * Math.PI * 1450.0 * t)) +
                (0.35 * Math.Sin(2.0 * Math.PI * 2350.0 * t)) +
                (0.20 * Math.Sin(2.0 * Math.PI * 3100.0 * t)));
        }

        double noise = ((rng.NextDouble() * 2.0) - 1.0) * 0.002;
        pcm[i] = Math.Clamp((float)((sample * gain) + noise), -1f, 1f);
    }

    return pcm;
}

static float[] SynthesizeWhiteNoise(int samples, float gain = 0.15f, int seed = 123)
{
    float[] pcm = new float[samples];
    var rng = new Random(seed);
    for (int i = 0; i < samples; i++)
    {
        pcm[i] = (float)(((rng.NextDouble() * 2.0) - 1.0) * gain);
    }

    return pcm;
}

static float[] SynthesizePinkNoise(int samples, float gain = 0.15f, int seed = 124)
{
    float[] pcm = new float[samples];
    var rng = new Random(seed);
    double b0 = 0, b1 = 0, b2 = 0, b3 = 0, b4 = 0, b5 = 0, b6 = 0;
    for (int i = 0; i < samples; i++)
    {
        double white = (rng.NextDouble() * 2.0) - 1.0;
        b0 = (0.99886 * b0) + (white * 0.0555179);
        b1 = (0.99332 * b1) + (white * 0.0750759);
        b2 = (0.96900 * b2) + (white * 0.1538520);
        b3 = (0.86650 * b3) + (white * 0.3104856);
        b4 = (0.55000 * b4) + (white * 0.5329522);
        b5 = (-0.7616 * b5) - (white * 0.0168980);
        double pink = (b0 + b1 + b2 + b3 + b4 + b5 + b6 + (white * 0.5362)) * 0.11;
        b6 = white * 0.115926;
        pcm[i] = Math.Clamp((float)(pink * gain), -1f, 1f);
    }

    return pcm;
}

static float[] SynthesizeImpulsiveClickOrClap(double durationSeconds = 0.12, float gain = 0.35f, int seed = 701)
{
    int sr = PcmAudioResampler.TargetSampleRate;
    int totalSamples = (int)Math.Round(sr * durationSeconds);
    float[] pcm = new float[totalSamples];
    var rng = new Random(seed);
    for (int i = 0; i < totalSamples; i++)
    {
        double u = (double)i / totalSamples;
        double t = (double)i / sr;
        double env = Math.Exp(-6.0 * u);
        double body = (0.55 * Math.Sin(2.0 * Math.PI * 820.0 * t))
            + (0.30 * Math.Sin(2.0 * Math.PI * 1650.0 * t))
            + (0.15 * ((rng.NextDouble() * 2.0) - 1.0));
        pcm[i] = Math.Clamp((float)(env * body * gain), -1f, 1f);
    }

    return pcm;
}

static float[] SynthesizeTonalHum(double freqHz, double durationSeconds = 0.85, float gain = 0.25f)
{
    int sr = PcmAudioResampler.TargetSampleRate;
    int totalSamples = (int)Math.Round(sr * durationSeconds);
    float[] pcm = new float[totalSamples];
    for (int i = 0; i < totalSamples; i++)
    {
        double t = (double)i / sr;
        pcm[i] = (float)(Math.Sin(2.0 * Math.PI * freqHz * t) * gain);
    }

    return pcm;
}

static float[] SynthesizeSteadyChord(double durationSeconds = 0.85, float gain = 0.22f)
{
    int sr = PcmAudioResampler.TargetSampleRate;
    int totalSamples = (int)Math.Round(sr * durationSeconds);
    float[] pcm = new float[totalSamples];
    for (int i = 0; i < totalSamples; i++)
    {
        double t = (double)i / sr;
        double s = (0.50 * Math.Sin(2.0 * Math.PI * 440.0 * t))
            + (0.32 * Math.Sin(2.0 * Math.PI * 1100.0 * t))
            + (0.18 * Math.Sin(2.0 * Math.PI * 2200.0 * t));
        pcm[i] = (float)(s * gain);
    }

    return pcm;
}

static float[] SynthesizeLongSpeechBurst(double durationSeconds = 2.2, float gain = 0.24f, int seed = 808)
{
    int sr = PcmAudioResampler.TargetSampleRate;
    int totalSamples = (int)Math.Round(sr * durationSeconds);
    float[] pcm = new float[totalSamples];
    var rng = new Random(seed);
    for (int i = 0; i < totalSamples; i++)
    {
        double t = (double)i / sr;
        // Continuous modulated multi-formant TV/monologue speech with no silence breaks (> 1.7 s).
        double mod = 0.65 + (0.35 * Math.Sin(2.0 * Math.PI * 3.2 * t));
        double f1 = 500.0 + (180.0 * Math.Sin(2.0 * Math.PI * 1.3 * t));
        double f2 = 1600.0 + (450.0 * Math.Cos(2.0 * Math.PI * 1.9 * t));
        double f3 = 2600.0 + (250.0 * Math.Sin(2.0 * Math.PI * 0.9 * t));
        double s = mod * (
            (0.55 * Math.Sin(2.0 * Math.PI * f1 * t)) +
            (0.32 * Math.Sin(2.0 * Math.PI * f2 * t)) +
            (0.13 * Math.Sin(2.0 * Math.PI * f3 * t)));
        double noise = ((rng.NextDouble() * 2.0) - 1.0) * 0.002;
        pcm[i] = Math.Clamp((float)((s * gain) + noise), -1f, 1f);
    }

    return pcm;
}

static float FeedInChunks(IWakeWordEngine engine, ReadOnlySpan<float> pcm, int chunkSamples = 320)
{
    float peak = 0f;
    for (int offset = 0; offset < pcm.Length; offset += chunkSamples)
    {
        int len = Math.Min(chunkSamples, pcm.Length - offset);
        float score = engine.EvaluateFrame(pcm.Slice(offset, len));
        if (score > peak)
        {
            peak = score;
        }
    }

    // Feed short trailing silence so hangover evaluation can also complete if needed.
    float[] silence = new float[chunkSamples * 8];
    for (int offset = 0; offset < silence.Length; offset += chunkSamples)
    {
        float score = engine.EvaluateFrame(silence.AsSpan(offset, chunkSamples));
        if (score > peak)
        {
            peak = score;
        }
    }

    return peak;
}

static bool FeedListenerInChunks(WakeWordListenerService listener, ReadOnlySpan<float> pcm, int chunkSamples = 320)
{
    bool triggered = false;
    for (int offset = 0; offset < pcm.Length; offset += chunkSamples)
    {
        int len = Math.Min(chunkSamples, pcm.Length - offset);
        if (listener.ProcessPcm16kFrame(pcm.Slice(offset, len)))
        {
            triggered = true;
        }
    }

    return triggered;
}

// ============================================================================
// 1. WakeWordOptions defaults (strictly OPT-IN) & clamping
// ============================================================================
{
    var defaults = new WakeWordOptions();
    Check(!defaults.Enabled, "options_strictly_opt_in_default_false");
    Check(defaults.NormalizedPhrase() == "hey scout", "options_default_phrase");
    Check(Math.Abs(defaults.EffectivePreRollSeconds - 2.5) < 1e-6, "options_default_preroll_2_5s");
    Check(defaults.PreRollSampleCount == 40000, "options_default_preroll_40000_samples");
    Check(defaults.PauseOnBatterySaver, "options_default_pause_on_battery_saver");
    Check(defaults.EffectiveCooldown == TimeSpan.FromSeconds(2.5), "options_default_cooldown_2_5s");
    Check(defaults.DeviceId is null, "options_default_device_null");

    var highSens = new WakeWordOptions(Sensitivity: 0.95f);
    var lowSens = new WakeWordOptions(Sensitivity: 0.15f);
    Check(highSens.EffectiveMatchThreshold < lowSens.EffectiveMatchThreshold, "options_higher_sensitivity_lowers_threshold");
    Check(defaults.EffectiveMatchThreshold >= 0.78f, $"options_hardened_default_threshold ({defaults.EffectiveMatchThreshold:F3})");

    var clamped = new WakeWordOptions(Phrase: "  HEY SCOUT ", PreRollSeconds: 99, CooldownSeconds: 0.01, Sensitivity: float.NaN);
    Check(clamped.NormalizedPhrase() == "hey scout", "options_phrase_normalized");
    Check(Math.Abs(clamped.EffectivePreRollSeconds - 5.0) < 1e-6, "options_preroll_clamped_max");
    Check(clamped.EffectiveCooldown == TimeSpan.FromSeconds(2.5), "options_cooldown_clamped_min_2_5s");
    Check(Math.Abs(clamped.EffectiveSensitivity - 0.65f) < 1e-6, "options_nan_sensitivity_falls_back");
}

// ============================================================================
// 2. VoiceWakeProfile 3-sample enrollment & JSON round-trip (no raw audio)
// ============================================================================
VoiceWakeProfile enrolledProfile;
{
    var session = new VoiceProfileEnrollmentSession("Hey Scout");
    Check(session.SampleCount == 0 && !session.IsReady, "enrollment_starts_empty");

    // Silence must be rejected.
    float[] silence = new float[16000];
    Check(!session.TryAddSample(silence, DateTimeOffset.UtcNow, out string? silenceReason)
        && silenceReason == "insufficient_speech_activity", "enrollment_rejects_silence");

    // Too-short utterance must be rejected.
    float[] tooShort = new float[800];
    Check(!session.TryAddSample(tooShort, DateTimeOffset.UtcNow, out string? shortReason)
        && shortReason == "utterance_too_short", "enrollment_rejects_too_short");

    // Enroll 3 variations of "Hey Scout".
    DateTimeOffset t0 = new(2026, 12, 20, 6, 0, 0, TimeSpan.Zero);
    float[] s1 = SynthesizeHeyScout(gain: 0.24f, pitchShift: 1.00f, durationScale: 1.00f, seed: 10);
    float[] s2 = SynthesizeHeyScout(gain: 0.28f, pitchShift: 1.02f, durationScale: 0.96f, seed: 11);
    float[] s3 = SynthesizeHeyScout(gain: 0.21f, pitchShift: 0.98f, durationScale: 1.04f, seed: 12);

    Check(session.TryAddSample(s1, t0, out string? r1) && r1 is null, "enrollment_sample_1_accepted");
    Check(session.TryAddSample(s2, t0.AddSeconds(2), out string? r2) && r2 is null, "enrollment_sample_2_accepted");
    Check(!session.IsReady, "enrollment_not_ready_after_2_samples");
    Check(session.TryAddSample(s3, t0.AddSeconds(4), out string? r3) && r3 is null, "enrollment_sample_3_accepted");
    Check(session.SampleCount == 3 && session.IsReady, "enrollment_ready_after_3_samples");

    enrolledProfile = session.BuildProfile(t0.AddSeconds(5));
    Check(enrolledProfile.IsValid, "profile_is_valid");
    Check(enrolledProfile.Phrase == "hey scout", "profile_phrase_normalized");
    Check(enrolledProfile.Samples.Count == 3, "profile_has_3_samples");
    Check(enrolledProfile.CentroidVector.Length == VoiceWakeProfile.DefaultFeatureLength, "profile_centroid_compact_192");
    Check(enrolledProfile.IntraProfileConsistency > 0.85f, "profile_intra_consistency_high");

    string json = enrolledProfile.ToJson();
    Check(json.Length < 16384, "profile_json_compact_no_raw_audio");
    Check(!json.Contains("PreRoll", StringComparison.OrdinalIgnoreCase), "profile_json_no_preroll_field");

    VoiceWakeProfile restored = VoiceWakeProfile.FromJson(json);
    Check(restored.IsValid && restored.ProfileId == enrolledProfile.ProfileId && restored.Samples.Count == 3, "profile_json_roundtrip");

    CheckThrows<InvalidDataException>(() => VoiceWakeProfile.FromJson("{invalid"), "profile_json_rejects_malformed");
    CheckThrows<ArgumentException>(() => VoiceWakeProfile.CreateFromPcmSamples("hey scout", [s1, s2]), "profile_requires_3_samples");
}

// ============================================================================
// 3. AcousticWakeWordEngine: silence rejection & matching vs non-matching
// ============================================================================
{
    var engine = new AcousticWakeWordEngine(enrolledProfile);
    Check(engine.EngineId == "acoustic-logmel-v1", "engine_id_matches");

    // Pure silence -> 0
    float[] silence = new float[16000];
    float silenceScore = FeedInChunks(engine, silence);
    Check(silenceScore == 0f, "engine_rejects_pure_silence");

    // Very quiet background hiss (below RMS gate) -> 0
    float[] quietNoise = SynthesizeWhiteNoise(16000, gain: 0.002f, seed: 77);
    engine.Reset();
    float quietScore = FeedInChunks(engine, quietNoise);
    Check(quietScore == 0f, "engine_rejects_quiet_noise");

    // Matching "Hey Scout" with different gain/slight jitter -> high confidence
    float[] matchingUtterance = SynthesizeHeyScout(gain: 0.16f, pitchShift: 1.01f, durationScale: 1.02f, noiseLevel: 0.004f, seed: 55);
    engine.Reset();
    float matchScore = FeedInChunks(engine, matchingUtterance);

    // Non-matching contrasting phrase -> low confidence
    float[] differentUtterance = SynthesizeDifferentPhrase(gain: 0.25f, seed: 88);
    engine.Reset();
    float nonMatchScore = FeedInChunks(engine, differentUtterance);

    // Loud broadband white noise -> low confidence / VAD rejected
    float[] loudNoise = SynthesizeWhiteNoise(12000, gain: 0.20f, seed: 91);
    engine.Reset();
    float loudNoiseScore = FeedInChunks(engine, loudNoise);

    var defaultOpts = new WakeWordOptions(Enabled: true);
    Check(matchScore >= defaultOpts.EffectiveMatchThreshold, $"engine_matches_enrolled_pattern (score={matchScore:F3}, threshold={defaultOpts.EffectiveMatchThreshold:F3})");
    Check(nonMatchScore < defaultOpts.EffectiveMatchThreshold, $"engine_rejects_non_matching_pattern (score={nonMatchScore:F3}, threshold={defaultOpts.EffectiveMatchThreshold:F3})");
    Check(loudNoiseScore < defaultOpts.EffectiveMatchThreshold, $"engine_rejects_broadband_noise (score={loudNoiseScore:F3})");
    Check(matchScore - nonMatchScore >= 0.25f, $"engine_clear_separation (match={matchScore:F3}, nonMatch={nonMatchScore:F3})");
}

// ============================================================================
// 4. WakeWordListenerService: opt-in, RMS gate skips engine on silence,
//    pre-roll capture, trigger event, cooldown enforcement, zero-on-disable
// ============================================================================
{
    DateTimeOffset now = new(2026, 12, 20, 7, 0, 0, TimeSpan.Zero);
    bool batterySaver = false;
    var innerEngine = new AcousticWakeWordEngine(enrolledProfile);
    var countingEngine = new CountingWakeWordEngine(innerEngine);

    using var listener = new WakeWordListenerService(
        countingEngine,
        isBatterySaverActive: () => batterySaver,
        utcNowProvider: () => now,
        useHardwareCapture: false);

    Check(listener.State == WakeWordState.Disabled, "listener_starts_disabled");

    // Calling Enable with Enabled=false must stay Disabled.
    listener.Enable(new WakeWordOptions(Enabled: false));
    Check(listener.State == WakeWordState.Disabled, "listener_respects_opt_in_false");

    var triggers = new List<WakeWordTriggerEvent>();
    var states = new List<WakeWordState>();
    listener.WakeWordTriggered += evt => triggers.Add(evt);
    listener.StateChanged += (st, _) => states.Add(st);

    var options = new WakeWordOptions(
        Enabled: true,
        Phrase: "hey scout",
        Sensitivity: 0.65f,
        PreRollSeconds: 1.5,
        PauseOnBatterySaver: true,
        CooldownSeconds: 2.5);

    listener.Enable(options);
    Check(listener.State == WakeWordState.ListeningIdle, "listener_enters_listening_idle");
    Check(listener.PreRollCapacitySamples == 24000, "listener_preroll_capacity_1_5s");

    // Feed 1.0 second of silence -> RMS gate must skip EvaluateFrame completely.
    float[] silenceFrame = new float[320];
    for (int i = 0; i < 50; i++)
    {
        Check(!listener.ProcessPcm16kFrame(silenceFrame), "listener_silence_never_triggers");
    }

    Check(countingEngine.EvaluateCalls == 0, "listener_rms_gate_skips_engine_on_silence");
    Check(listener.PreRollBufferedSamples == 16000, "listener_preroll_buffers_1s_before_speech");

    // Feed matching "Hey Scout" -> should trigger with pre-roll copy.
    float[] wakeUtterance = SynthesizeHeyScout(gain: 0.22f, pitchShift: 1.00f, durationScale: 1.00f, seed: 201);
    bool fired1 = FeedListenerInChunks(listener, wakeUtterance);
    Check(fired1 && triggers.Count == 1, "listener_triggers_on_matching_wake_word");
    Check(countingEngine.EvaluateCalls > 0, "listener_called_engine_on_speech");

    WakeWordTriggerEvent evt1 = triggers[0];
    Check(evt1.TimestampUtc == now, "trigger_timestamp_matches_clock");
    Check(evt1.Confidence >= options.EffectiveMatchThreshold, "trigger_confidence_above_threshold");
    Check(!string.IsNullOrWhiteSpace(evt1.SessionToken), "trigger_has_session_token");
    Check(evt1.Phrase == "hey scout", "trigger_phrase_set");
    Check(evt1.EngineId == "acoustic-logmel-v1", "trigger_engine_id_set");
    Check(evt1.PreRollPcm16k.Length > 0 && evt1.PreRollPcm16k.Length <= 24000, "trigger_preroll_bounded_1_5s");
    Check(PcmAudioResampler.ComputeRms(evt1.PreRollPcm16k) > 0.01f, "trigger_preroll_contains_audio");
    Check(listener.State == WakeWordState.ListeningIdle, "listener_returns_to_idle_after_trigger");

    // Mutating the event's PreRollPcm16k must not affect the listener's internal ring buffer.
    Array.Fill(evt1.PreRollPcm16k, 0.99f);
    Check(listener.PreRollBufferedSamples > 0, "trigger_preroll_is_defensive_copy");

    // Cooldown enforcement: 2.0 s later (< 2.5 s refractory period) must NOT trigger again.
    now = now.AddSeconds(2.0);
    FeedListenerInChunks(listener, new float[4800]);
    bool firedDuringCooldown = FeedListenerInChunks(listener, wakeUtterance);
    Check(!firedDuringCooldown && triggers.Count == 1, "listener_enforces_2_5s_cooldown_window");

    // Advance past 2.5 s cooldown (to +2.6 s) -> must trigger again with a fresh SessionToken.
    now = now.AddSeconds(0.6);
    // Feed brief silence to clear hangover, then wake utterance.
    FeedListenerInChunks(listener, new float[4800]);
    bool firedAfterCooldown = FeedListenerInChunks(listener, wakeUtterance);
    Check(firedAfterCooldown && triggers.Count == 2, "listener_triggers_again_after_cooldown");
    Check(triggers[1].SessionToken != triggers[0].SessionToken, "trigger_generates_unique_session_token");

    // Non-matching utterance after cooldown must NOT trigger.
    now = now.AddSeconds(3.0);
    FeedListenerInChunks(listener, new float[4800]);
    bool firedNonMatch = FeedListenerInChunks(listener, SynthesizeDifferentPhrase());
    Check(!firedNonMatch && triggers.Count == 2, "listener_ignores_non_matching_utterance");

    // Disable() must zero and release pre-roll buffer and return to Disabled.
    listener.Disable();
    Check(listener.State == WakeWordState.Disabled, "listener_disable_sets_disabled");
    Check(listener.PreRollBufferedSamples == 0 && listener.PreRollCapacitySamples == 0, "listener_disable_clears_preroll");
}

// ============================================================================
// 5. Battery-saver auto-pause & resume
// ============================================================================
{
    bool batterySaver = true;
    DateTimeOffset now = new(2026, 12, 20, 8, 0, 0, TimeSpan.Zero);
    var engine = new AcousticWakeWordEngine(enrolledProfile);

    using var listener = new WakeWordListenerService(
        engine,
        isBatterySaverActive: () => batterySaver,
        utcNowProvider: () => now,
        useHardwareCapture: false);

    listener.Enable(new WakeWordOptions(Enabled: true, PauseOnBatterySaver: true));
    Check(listener.State == WakeWordState.PausedBattery, "battery_saver_starts_paused");
    Check(listener.PreRollBufferedSamples == 0, "battery_saver_keeps_no_audio_buffer");

    // Audio fed while paused must be ignored.
    float[] wakeUtterance = SynthesizeHeyScout();
    Check(!FeedListenerInChunks(listener, wakeUtterance), "battery_saver_ignores_audio_while_paused");

    // Battery saver turns OFF -> RefreshPowerState resumes ListeningIdle.
    batterySaver = false;
    listener.RefreshPowerState();
    Check(listener.State == WakeWordState.ListeningIdle, "battery_saver_off_resumes_listening");

    // Buffer some audio, then turn battery saver ON -> pauses and wipes buffer.
    listener.ProcessPcm16kFrame(wakeUtterance.AsSpan(0, 640));
    Check(listener.PreRollBufferedSamples == 640, "listener_buffered_before_battery_pause");

    batterySaver = true;
    listener.RefreshPowerState();
    Check(listener.State == WakeWordState.PausedBattery, "battery_saver_on_pauses_listening");
    Check(listener.PreRollBufferedSamples == 0, "battery_saver_pause_wipes_preroll_buffer");

    // When PauseOnBatterySaver is false, stays ListeningIdle even on battery saver.
    listener.Enable(new WakeWordOptions(Enabled: true, PauseOnBatterySaver: false));
    Check(listener.State == WakeWordState.ListeningIdle, "battery_saver_override_allows_listening");
}

// ============================================================================
// 6. Mic revocation / error state & ZeroMemory verification on ring buffer
// ============================================================================
{
    var engine = new AcousticWakeWordEngine(enrolledProfile);
    using var listener = new WakeWordListenerService(
        engine,
        isBatterySaverActive: () => false,
        useHardwareCapture: false);

    listener.Enable(new WakeWordOptions(Enabled: true));
    listener.ProcessPcm16kFrame(SynthesizeHeyScout().AsSpan(0, 1600));
    Check(listener.PreRollBufferedSamples == 1600, "buffer_populated_before_mic_revocation");

    listener.NotifyDeviceError("mic_access_denied");
    Check(listener.State == WakeWordState.Error, "mic_revocation_sets_error_state");
    Check(listener.LastErrorCode == "mic_access_denied", "mic_revocation_preserves_error_code");
    Check(listener.PreRollBufferedSamples == 0, "mic_revocation_wipes_preroll_buffer");

    // Direct verification that BoundedPcmRingBuffer.ClearAndZero zeroes backing float[] memory.
    var ring = new BoundedPcmRingBuffer(1024);
    float[] sampleData = new float[512];
    Array.Fill(sampleData, 0.42f);
    ring.Write(sampleData);
    Check(ring.Count == 512, "ring_buffer_has_samples_before_zero");

    ring.ClearAndZero();
    Check(ring.Count == 0 && ring.Snapshot().Length == 0, "ring_buffer_count_zero_after_clear");
    FieldInfo? backingField = typeof(BoundedPcmRingBuffer).GetField("buffer", BindingFlags.Instance | BindingFlags.NonPublic);
    Check(backingField is not null, "ring_buffer_backing_field_found");
    float[] backing = (float[])backingField!.GetValue(ring)!;
    Check(backing.All(s => s == 0f), "ring_buffer_backing_memory_zeroed");
}

// ============================================================================
// 7. Zero Whisper/GPU loaded during wake-word listening
// ============================================================================
{
    using var current = Process.GetCurrentProcess();
    bool whisperLoaded = false;
    foreach (ProcessModule module in current.Modules)
    {
        if (module.ModuleName.Contains("whisper", StringComparison.OrdinalIgnoreCase))
        {
            whisperLoaded = true;
            break;
        }
    }

    Check(!whisperLoaded, "zero_whisper_dll_loaded_during_wake_word");
}

// ============================================================================
// 8. Native RMS accelerator hook inside WakeWordListenerService & Rust parity
// ============================================================================
{
    var prevArray = PcmAudioResampler.NativeRmsAccelerator;
    var prevSpan = PcmAudioResampler.NativeRmsSpanAccelerator;
    try
    {
        int spanInvocations = 0;
        PcmAudioResampler.NativeRmsAccelerator = null;
        PcmAudioResampler.NativeRmsSpanAccelerator = (ReadOnlySpan<float> samples, out float rms) =>
        {
            spanInvocations++;
            if (NativeIdentity.IsRmsAvailable && NativeIdentity.TryComputeRms(samples, out rms))
            {
                return true;
            }

            rms = 0f;
            return false;
        };

        var engine = new AcousticWakeWordEngine(enrolledProfile);
        using var listener = new WakeWordListenerService(
            engine,
            isBatterySaverActive: () => false,
            useHardwareCapture: false);
        listener.Enable(new WakeWordOptions(Enabled: true));
        listener.ProcessPcm16kFrame(SynthesizeHeyScout(gain: 0.25f, seed: 303).AsSpan(0, 640));
        Check(spanInvocations > 0, "wake_word_rms_gate_invokes_native_rms_accelerator");

        if (NativeIdentity.IsRmsAvailable)
        {
            float[] testWave = SynthesizeHeyScout(gain: 0.3f, seed: 304);
            PcmAudioResampler.NativeRmsSpanAccelerator = NativeIdentity.TryComputeRms;
            float nativeRms = PcmAudioResampler.ComputeRms(testWave);
            PcmAudioResampler.NativeRmsSpanAccelerator = null;
            float managedRms = PcmAudioResampler.ComputeRms(testWave);
            Check(Math.Abs(nativeRms - managedRms) < 1e-5f, $"native_rms_matches_managed (native={nativeRms:F6}, managed={managedRms:F6})");
        }
    }
    finally
    {
        PcmAudioResampler.NativeRmsAccelerator = prevArray;
        PcmAudioResampler.NativeRmsSpanAccelerator = prevSpan;
    }
}

// ============================================================================
// 9. Stage-1 Anti-False-Positive Hardening: clicks/claps, tonal hum, pink/white
//    noise, steady ambient EMA noise floor, >1700 ms bursts, single-template guard
// ============================================================================
{
    var engine = new AcousticWakeWordEngine(enrolledProfile);
    var defaultOpts = new WakeWordOptions(Enabled: true);

    // 9a. Impulsive clicks / claps (< 320 ms) -> rejected (0)
    engine.Reset();
    float shortClapScore = FeedInChunks(engine, SynthesizeImpulsiveClickOrClap(durationSeconds: 0.12, gain: 0.35f));
    Check(shortClapScore == 0f, $"fp_rejects_short_clap_120ms (score={shortClapScore:F3})");

    engine.Reset();
    float shortKnockScore = FeedInChunks(engine, SynthesizeImpulsiveClickOrClap(durationSeconds: 0.24, gain: 0.30f, seed: 702));
    Check(shortKnockScore == 0f, $"fp_rejects_short_knock_240ms (score={shortKnockScore:F3})");

    // 9b. Steady tonal hums & beeps (440 Hz, 1000 Hz) & stationary chord -> rejected (0)
    engine.Reset();
    float hum440Score = FeedInChunks(engine, SynthesizeTonalHum(440.0, durationSeconds: 0.85, gain: 0.25f));
    Check(hum440Score == 0f, $"fp_rejects_tonal_hum_440hz (score={hum440Score:F3})");

    engine.Reset();
    float beep1kScore = FeedInChunks(engine, SynthesizeTonalHum(1000.0, durationSeconds: 0.85, gain: 0.25f));
    Check(beep1kScore == 0f, $"fp_rejects_tonal_beep_1000hz (score={beep1kScore:F3})");

    engine.Reset();
    float chordScore = FeedInChunks(engine, SynthesizeSteadyChord(durationSeconds: 0.85, gain: 0.22f));
    Check(chordScore == 0f, $"fp_rejects_stationary_chord (score={chordScore:F3})");

    // 9c. Pink noise & white noise -> rejected
    engine.Reset();
    float pinkScore = FeedInChunks(engine, SynthesizePinkNoise(14000, gain: 0.22f, seed: 703));
    Check(pinkScore < defaultOpts.EffectiveMatchThreshold, $"fp_rejects_pink_noise (score={pinkScore:F3})");

    // 9d. Adaptive EMA ambient noise floor tracks steady background noise
    engine.Reset();
    float initialFloor = engine.AmbientNoiseFloorRms;
    float[] steadyAmbient = SynthesizeWhiteNoise(16000, gain: 0.12f, seed: 704);
    float ambientScore = FeedInChunks(engine, steadyAmbient);
    Check(ambientScore == 0f, $"fp_rejects_steady_ambient_noise (score={ambientScore:F3})");
    Check(engine.AmbientNoiseFloorRms > initialFloor * 2.0f, $"fp_ema_noise_floor_adapts_upward (initial={initialFloor:F4}, adapted={engine.AmbientNoiseFloorRms:F4})");

    // 9e. Overly long continuous speech / TV burst (> 1700 ms) -> rejected
    engine.Reset();
    float longBurstScore = FeedInChunks(engine, SynthesizeLongSpeechBurst(durationSeconds: 2.2, gain: 0.24f));
    Check(longBurstScore < defaultOpts.EffectiveMatchThreshold, $"fp_rejects_long_tv_speech_burst (score={longBurstScore:F3})");

    // 9e-2. Mismatched realistic two-syllable speech phrase -> rejected
    engine.Reset();
    float altSpeechScore = FeedInChunks(engine, SynthesizeAlternativeSpeechPhrase(gain: 0.25f, seed: 505));
    Check(altSpeechScore < defaultOpts.EffectiveMatchThreshold, $"fp_rejects_mismatched_speech_phrase (score={altSpeechScore:F3}, threshold={defaultOpts.EffectiveMatchThreshold:F3})");

    // 9f. Multi-template consistency guard: a profile where only 1 of 3 templates matches
    //     must NOT fire when the other 2 templates disagree (prevents noisy-template false triggers).
    DateTimeOffset tMix = new(2026, 12, 22, 4, 0, 0, TimeSpan.Zero);
    var mixedSession = new VoiceProfileEnrollmentSession("hey scout");
    Check(mixedSession.TryAddSample(SynthesizeHeyScout(seed: 501), tMix, out _), "mixed_profile_sample1");
    Check(mixedSession.TryAddSample(SynthesizeAlternativeSpeechPhrase(seed: 502), tMix.AddSeconds(1), out _), "mixed_profile_sample2");
    Check(mixedSession.TryAddSample(SynthesizeAlternativeSpeechPhrase(seed: 503), tMix.AddSeconds(2), out _), "mixed_profile_sample3");
    VoiceWakeProfile noisyProfile = mixedSession.BuildProfile(tMix.AddSeconds(3));
    var mixedEngine = new AcousticWakeWordEngine(noisyProfile);
    float singleTemplateScore = FeedInChunks(mixedEngine, SynthesizeHeyScout(seed: 504));
    Check(singleTemplateScore < defaultOpts.EffectiveMatchThreshold, $"fp_rejects_single_template_spike (score={singleTemplateScore:F3}, threshold={defaultOpts.EffectiveMatchThreshold:F3})");

    // 9g. High recall preserved on genuine enrolled "Hey Scout" across pitch/rate/gain variations
    engine.Reset();
    float fastMatch = FeedInChunks(engine, SynthesizeHeyScout(gain: 0.18f, pitchShift: 1.03f, durationScale: 0.88f, noiseLevel: 0.003f, seed: 601));
    engine.Reset();
    float slowMatch = FeedInChunks(engine, SynthesizeHeyScout(gain: 0.26f, pitchShift: 0.97f, durationScale: 1.15f, noiseLevel: 0.003f, seed: 602));
    Check(fastMatch >= defaultOpts.EffectiveMatchThreshold, $"recall_fast_hey_scout (score={fastMatch:F3}, threshold={defaultOpts.EffectiveMatchThreshold:F3})");
    Check(slowMatch >= defaultOpts.EffectiveMatchThreshold, $"recall_slow_hey_scout (score={slowMatch:F3}, threshold={defaultOpts.EffectiveMatchThreshold:F3})");
}

// ============================================================================
// 10. Stage-2 Verifier Hook ("Hey Siri" 2-stage cascade) & Transcript Matcher
// ============================================================================
{
    // 10a. MatchesWakePhraseTranscript positive cases (English/Spanish + fuzzy ASR tolerance)
    string[] positiveTranscripts =
    [
        "hey scout",
        "Hey, Scout!",
        "oye scout",
        "Óye scout",
        "ey scout",
        "ei scout",
        "hi scout",
        "scout",
        "hey scaut",
        "hey skout",
        "hey scoot",
        "oye escaud",
        "ok scout open downloads"
    ];
    foreach (string t in positiveTranscripts)
    {
        Check(WakeWordListenerService.MatchesWakePhraseTranscript(t), $"transcript_matches_positive: '{t}'");
    }

    // 10b. MatchesWakePhraseTranscript negative cases (false-positive transcripts & hallucinations)
    string?[] negativeTranscripts =
    [
        null,
        "",
        "   ",
        "[music]",
        "(applause)",
        "thank you for watching",
        "hello world",
        "shout",
        "about",
        "hey there",
        "good morning everyone"
    ];
    foreach (string? t in negativeTranscripts)
    {
        Check(!WakeWordListenerService.MatchesWakePhraseTranscript(t), $"transcript_rejects_negative: '{t ?? "<null>"}'");
    }

    // 10c. Stage-2 synchronous reject & accept
    DateTimeOffset now = new(2026, 12, 22, 5, 0, 0, TimeSpan.Zero);
    var engine = new AcousticWakeWordEngine(enrolledProfile);
    string simulatedTranscript = "thank you for watching";
    int verifierCalls = 0;
    int lastPreRollLength = 0;

    using var listener = new WakeWordListenerService(
        engine,
        isBatterySaverActive: () => false,
        utcNowProvider: () => now,
        useHardwareCapture: false,
        phraseVerifier: (pcm, _) =>
        {
            verifierCalls++;
            lastPreRollLength = pcm.Length;
            return Task.FromResult(WakeWordListenerService.MatchesWakePhraseTranscript(simulatedTranscript));
        });

    var triggers = new List<WakeWordTriggerEvent>();
    listener.WakeWordTriggered += evt => triggers.Add(evt);
    listener.Enable(new WakeWordOptions(Enabled: true, PreRollSeconds: 1.5, CooldownSeconds: 2.5));

    float[] wakeUtterance = SynthesizeHeyScout(gain: 0.22f, seed: 901);

    // Stage-2 rejects false transcript -> WakeWordTriggered must NOT fire
    bool rejectedFire = FeedListenerInChunks(listener, wakeUtterance);
    Check(!rejectedFire && triggers.Count == 0 && verifierCalls == 1, "stage2_reject_suppresses_trigger");
    Check(lastPreRollLength > 0 && lastPreRollLength <= 24000, "stage2_receives_preroll_buffer");
    Check(listener.State == WakeWordState.ListeningIdle, "stage2_reject_keeps_listening_idle");

    // Stage-2 accepts genuine transcript immediately after (rejection did not engage cooldown)
    simulatedTranscript = "Hey, Scout!";
    FeedListenerInChunks(listener, new float[4800]);
    bool acceptedFire = FeedListenerInChunks(listener, wakeUtterance);
    Check(acceptedFire && triggers.Count == 1 && verifierCalls == 2, "stage2_accept_fires_trigger");

    // 10d. Stage-2 async verifier (non-blocking Whisper simulation)
    now = now.AddSeconds(3.0);
    var asyncGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    listener.PhraseVerifier = async (pcm, ct) =>
    {
        verifierCalls++;
        bool result = await asyncGate.Task.WaitAsync(ct);
        return result && pcm.Length > 0;
    };

    FeedListenerInChunks(listener, new float[4800]);
    bool immediateSyncReturn = FeedListenerInChunks(listener, wakeUtterance);
    Check(!immediateSyncReturn && triggers.Count == 1, "stage2_async_does_not_block_capture_thread");
    asyncGate.SetResult(true);
    listener.WaitForPendingVerificationAsync().GetAwaiter().GetResult();
    Check(triggers.Count == 2, "stage2_async_accept_fires_trigger_on_completion");

    // 10e. Stage-2 verifier exception is handled safely without crashing or triggering
    now = now.AddSeconds(3.0);
    listener.PhraseVerifier = (_, _) => throw new InvalidOperationException("simulated_whisper_failure");
    FeedListenerInChunks(listener, new float[4800]);
    bool throwingFire = FeedListenerInChunks(listener, wakeUtterance);
    Check(!throwingFire && triggers.Count == 2 && listener.State == WakeWordState.ListeningIdle, "stage2_exception_handled_safely");
}

// ============================================================================
// 11. Normal-volume Windows WASAPI mic calibration (low-amplitude ~0.015-0.03 peak / ~0.005 RMS):
//     enrollment with ambient lead-in, Stage-1 detection, SpectralGate passthrough,
//     and continued rejection of silence, white noise, claps, tones, and TV bursts.
// ============================================================================
{
    var defaultOpts = new WakeWordOptions(Enabled: true);
    Check(defaultOpts.EffectiveRmsGateThreshold is >= 0.004f and <= 0.006f,
        $"calibrated_default_rms_gate ({defaultOpts.EffectiveRmsGateThreshold:F4})");

    // Prepend 250 ms of quiet room floor (ambient RMS ~0.0007) before low-amplitude "Hey Scout"
    // (gain=0.022 -> peak ~0.020, speech RMS ~0.0065).
    static float[] WithRoomLeadIn(float[] speech, float ambientGain = 0.0012f, int seed = 1100)
    {
        int leadIn = PcmAudioResampler.TargetSampleRate / 4; // 250 ms
        float[] combined = new float[leadIn + speech.Length];
        float[] ambient = SynthesizeWhiteNoise(leadIn, gain: ambientGain, seed: seed);
        Array.Copy(ambient, 0, combined, 0, leadIn);
        Array.Copy(speech, 0, combined, leadIn, speech.Length);
        return combined;
    }

    float[] quietEnroll1 = WithRoomLeadIn(SynthesizeHeyScout(gain: 0.022f, pitchShift: 1.00f, durationScale: 1.00f, noiseLevel: 0.0004f, seed: 1101), seed: 1111);
    float[] quietEnroll2 = WithRoomLeadIn(SynthesizeHeyScout(gain: 0.025f, pitchShift: 1.02f, durationScale: 0.97f, noiseLevel: 0.0004f, seed: 1102), seed: 1112);
    float[] quietEnroll3 = WithRoomLeadIn(SynthesizeHeyScout(gain: 0.020f, pitchShift: 0.98f, durationScale: 1.03f, noiseLevel: 0.0004f, seed: 1103), seed: 1113);

    float quietSpeechRms = PcmAudioResampler.ComputeRms(quietEnroll1.AsSpan(4000));
    Check(quietSpeechRms is >= 0.004f and <= 0.010f, $"normal_mic_test_rms_realistic (rms={quietSpeechRms:F5})");

    var quietSession = new VoiceProfileEnrollmentSession("hey scout");
    DateTimeOffset tLow = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    // Dead / muted mic (near-zero signal) must still be rejected.
    float[] deadMic = SynthesizeWhiteNoise(16000, gain: 0.0001f, seed: 1199);
    Check(!quietSession.TryAddSample(deadMic, tLow, out string? deadReason) && deadReason == "insufficient_speech_activity",
        "enrollment_rejects_dead_mic_signal");

    Check(quietSession.TryAddSample(quietEnroll1, tLow, out string? qr1) && qr1 is null, $"normal_volume_enrollment_1_accepted ({qr1})");
    Check(quietSession.TryAddSample(quietEnroll2, tLow.AddSeconds(2), out string? qr2) && qr2 is null, $"normal_volume_enrollment_2_accepted ({qr2})");
    Check(quietSession.TryAddSample(quietEnroll3, tLow.AddSeconds(4), out string? qr3) && qr3 is null, $"normal_volume_enrollment_3_accepted ({qr3})");
    VoiceWakeProfile quietProfile = quietSession.BuildProfile(tLow.AddSeconds(5));
    Check(quietProfile.IsValid && quietProfile.IntraProfileConsistency > 0.85f,
        $"normal_volume_profile_high_consistency ({quietProfile.IntraProfileConsistency:F3})");

    // Stage-1 detection of normal-volume (low-amplitude ~0.022 peak / ~0.006 RMS) "Hey Scout"
    // through WakeWordListenerService + SpectralGateSpeechEnhancer!
    var quietEngine = new AcousticWakeWordEngine(quietProfile);
    using var spectralEnhancer = new SpectralGateSpeechEnhancer(new SpeechEnhancerOptions(Enabled: true, Mode: SpeechEnhancerMode.SpectralGate));
    DateTimeOffset nowLow = tLow.AddMinutes(1);
    using var quietListener = new WakeWordListenerService(
        quietEngine,
        isBatterySaverActive: () => false,
        utcNowProvider: () => nowLow,
        useHardwareCapture: false,
        speechEnhancer: spectralEnhancer);

    var lowTriggers = new List<WakeWordTriggerEvent>();
    quietListener.WakeWordTriggered += evt => lowTriggers.Add(evt);
    quietListener.Enable(defaultOpts);

    // Feed 300 ms room silence, then low-amplitude "Hey Scout" (gain=0.024 -> ~0.007 RMS).
    FeedListenerInChunks(quietListener, SynthesizeWhiteNoise(4800, gain: 0.0010f, seed: 1120));
    float[] normalVoiceWake = SynthesizeHeyScout(gain: 0.024f, pitchShift: 1.01f, durationScale: 1.00f, noiseLevel: 0.0004f, seed: 1121);
    bool firedQuiet = FeedListenerInChunks(quietListener, normalVoiceWake);
    if (!firedQuiet)
    {
        firedQuiet = FeedListenerInChunks(quietListener, new float[4800]);
    }

    Check(firedQuiet && lowTriggers.Count == 1, $"listener_detects_normal_volume_voice_with_enhancer (triggers={lowTriggers.Count})");

    // Cross-volume invariance: loud-enrolled profile also detects low-amplitude normal voice (~0.006 RMS).
    var crossEngine = new AcousticWakeWordEngine(enrolledProfile);
    float crossLowScore = FeedInChunks(crossEngine, SynthesizeHeyScout(gain: 0.024f, pitchShift: 1.00f, durationScale: 1.00f, noiseLevel: 0.0004f, seed: 1122));
    Check(crossLowScore >= defaultOpts.EffectiveMatchThreshold,
        $"cross_volume_normal_voice_matches_loud_profile (score={crossLowScore:F3}, threshold={defaultOpts.EffectiveMatchThreshold:F3})");

    // Ensure anti-false-positive rejections still hold on the calibrated profile/engine.
    nowLow = nowLow.AddSeconds(5.0);
    FeedListenerInChunks(quietListener, new float[4800]);
    Check(!FeedListenerInChunks(quietListener, new float[16000]), "calibrated_rejects_silence");
    Check(!FeedListenerInChunks(quietListener, SynthesizeWhiteNoise(16000, gain: 0.08f, seed: 1130)), "calibrated_rejects_white_noise");
    FeedListenerInChunks(quietListener, new float[4800]);
    Check(!FeedListenerInChunks(quietListener, SynthesizeImpulsiveClickOrClap(durationSeconds: 0.14, gain: 0.25f, seed: 1131)), "calibrated_rejects_clap");
    FeedListenerInChunks(quietListener, new float[4800]);
    Check(!FeedListenerInChunks(quietListener, SynthesizeTonalHum(650.0, durationSeconds: 0.85, gain: 0.18f)), "calibrated_rejects_tone");
    FeedListenerInChunks(quietListener, new float[4800]);
    Check(!FeedListenerInChunks(quietListener, SynthesizeLongSpeechBurst(durationSeconds: 2.2, gain: 0.12f, seed: 1132)), "calibrated_rejects_tv_burst");
    Check(lowTriggers.Count == 1, $"calibrated_zero_false_positives_on_negatives (triggers={lowTriggers.Count})");
}

// ============================================================================
// 12. Far-field attenuated + spectral-tilt/pitch-shifted "Hey Scout" recall
//     (with FarFieldAudioFrontEnd) & OpenWakeWordEngine availability contract
// ============================================================================
{
    // Simulate off-axis across-the-room speech: attenuated to ~-38 dBFS, mild high-frequency
    // distance rolloff (1-pole low-pass) + slight pitch shift (+3%), plus quiet room lead-in.
    static float[] ApplyOffAxisTilt(float[] pcm, float alpha = 0.42f)
    {
        float[] tilted = new float[pcm.Length];
        float prev = 0f;
        for (int i = 0; i < pcm.Length; i++)
        {
            prev = (alpha * pcm[i]) + ((1f - alpha) * prev);
            tilted[i] = prev;
        }

        return tilted;
    }

    var farEngine = new AcousticWakeWordEngine(enrolledProfile);
    DateTimeOffset tFar = new(2026, 12, 22, 13, 0, 0, TimeSpan.Zero);
    using var farListener = new WakeWordListenerService(
        farEngine,
        isBatterySaverActive: () => false,
        utcNowProvider: () => tFar,
        useHardwareCapture: false);

    var farTriggers = new List<WakeWordTriggerEvent>();
    farListener.WakeWordTriggered += evt => farTriggers.Add(evt);
    var farOpts = new WakeWordOptions(Enabled: true);
    farListener.Enable(farOpts);

    // 300 ms quiet room lead-in
    FeedListenerInChunks(farListener, SynthesizeWhiteNoise(4800, gain: 0.0012f, seed: 1201));

    // Far-field -38 dBFS (~0.012 RMS) + off-axis spectral tilt + slight pitch shift
    float[] rawFar = SynthesizeHeyScout(gain: 0.045f, pitchShift: 1.03f, durationScale: 1.05f, noiseLevel: 0.0005f, seed: 1202);
    float[] tiltedFar = ApplyOffAxisTilt(rawFar, alpha: 0.48f);
    float rawFarRms = PcmAudioResampler.ComputeRms(tiltedFar);
    float scaleFar = MathF.Pow(10f, -38f / 20f) / Math.Max(rawFarRms, 1e-6f);
    for (int i = 0; i < tiltedFar.Length; i++)
    {
        tiltedFar[i] *= scaleFar;
    }

    bool farFired = FeedListenerInChunks(farListener, tiltedFar);
    if (!farFired)
    {
        farFired = FeedListenerInChunks(farListener, new float[4800]);
    }

    Check(farFired && farTriggers.Count == 1,
        $"farfield_attenuated_tilt_pitch_hey_scout_triggers (triggers={farTriggers.Count})");

    // Verify false positives remain rejected after far-field AGC trigger
    tFar = tFar.AddSeconds(5.0);
    FeedListenerInChunks(farListener, new float[8000]); // allow AGC idle relaxation
    Check(!FeedListenerInChunks(farListener, new float[16000]), "farfield_rejects_silence");
    Check(!FeedListenerInChunks(farListener, SynthesizeWhiteNoise(16000, gain: 0.06f, seed: 1210)), "farfield_rejects_white_noise");
    FeedListenerInChunks(farListener, new float[4800]);
    Check(!FeedListenerInChunks(farListener, SynthesizeImpulsiveClickOrClap(durationSeconds: 0.14, gain: 0.25f, seed: 1211)), "farfield_rejects_clap");
    FeedListenerInChunks(farListener, new float[4800]);
    Check(!FeedListenerInChunks(farListener, SynthesizeTonalHum(500.0, durationSeconds: 0.85, gain: 0.20f)), "farfield_rejects_tone");
    FeedListenerInChunks(farListener, new float[4800]);
    Check(!FeedListenerInChunks(farListener, SynthesizeLongSpeechBurst(durationSeconds: 2.2, gain: 0.15f, seed: 1212)), "farfield_rejects_tv_burst");
    Check(farTriggers.Count == 1, $"farfield_zero_false_positives (triggers={farTriggers.Count})");

    // 12b. OpenWakeWordEngine availability contract & clean fallback
    string tempModelsRoot = Path.Combine(Path.GetTempPath(), $"scout_oww_test_{Guid.NewGuid():N}");
    try
    {
        Check(!OpenWakeWordEngine.IsModelAvailable(null), "oww_unavailable_on_null_dir");
        Check(!OpenWakeWordEngine.IsModelAvailable(tempModelsRoot), "oww_unavailable_on_missing_dir");

        using (var missingEngine = new OpenWakeWordEngine(tempModelsRoot, fallbackEngine: new AcousticWakeWordEngine(enrolledProfile)))
        {
            Check(!missingEngine.IsUsingOnnxModels, "oww_missing_models_not_using_onnx");
            Check(missingEngine.FallbackReason == "models_not_found", $"oww_missing_models_reason ({missingEngine.FallbackReason})");
            Check(missingEngine.EngineId.StartsWith("openwakeword-fallback:", StringComparison.Ordinal), $"oww_fallback_engine_id ({missingEngine.EngineId})");
            float fallbackScore = FeedInChunks(missingEngine, SynthesizeHeyScout(gain: 0.22f, seed: 1220));
            Check(fallbackScore >= farOpts.EffectiveMatchThreshold, $"oww_fallback_delegates_to_acoustic_engine (score={fallbackScore:F3})");
            missingEngine.Reset();
        }

        string wakeDir = Path.Combine(tempModelsRoot, OpenWakeWordEngine.SubdirectoryName);
        Directory.CreateDirectory(wakeDir);
        File.WriteAllBytes(Path.Combine(wakeDir, OpenWakeWordEngine.MelSpectrogramFileName), [0x08, 0x07]);
        File.WriteAllBytes(Path.Combine(wakeDir, OpenWakeWordEngine.EmbeddingModelFileName), [0x08, 0x07]);
        Check(!OpenWakeWordEngine.IsModelAvailable(tempModelsRoot), "oww_requires_at_least_one_phrase_head");

        File.WriteAllBytes(Path.Combine(wakeDir, "hey_scout.onnx"), [0x08, 0x07]);
        Check(OpenWakeWordEngine.IsModelAvailable(tempModelsRoot), "oww_available_when_mel_embedding_and_head_present");
        Check(OpenWakeWordEngine.DiscoverPhraseHeads(tempModelsRoot).Count == 1, "oww_discovers_hey_scout_head");

        File.WriteAllBytes(Path.Combine(wakeDir, "oye_scout.onnx"), [0x08, 0x07]);
        Check(OpenWakeWordEngine.DiscoverPhraseHeads(tempModelsRoot).Count == 2, "oww_discovers_both_phrase_heads");

        using (var noOrtEngine = new OpenWakeWordEngine(tempModelsRoot))
        {
            Check(!noOrtEngine.IsUsingOnnxModels, "oww_without_ort_or_valid_onnx_falls_back_cleanly");
            Check(!string.IsNullOrWhiteSpace(noOrtEngine.FallbackReason), $"oww_reports_fallback_reason ({noOrtEngine.FallbackReason})");
            Check(noOrtEngine.EvaluateFrame(new float[320]) == 0f, "oww_no_fallback_returns_zero_safely");
            noOrtEngine.Reset();
        }
    }
    finally
    {
        if (Directory.Exists(tempModelsRoot))
        {
            Directory.Delete(tempModelsRoot, recursive: true);
        }
    }
}

// ============================================================================
// 13. Text-Independent Speaker Voiceprint Memory: multi-tone & quiet-voice
//     match, different-speaker/noise rejection, online EMA adaptation,
//     fused AcousticWakeWordEngine scoring, and OpenWakeWordEngine gate
// ============================================================================
{
    // Helper: same speaker (same vocal-tract formants & timbre) saying a DIFFERENT word/order
    static float[] SynthesizeSameSpeakerDifferentCommand(float gain = 0.20f, float pitchShift = 1.00f, int seed = 1301)
    {
        int sr = PcmAudioResampler.TargetSampleRate;
        int totalSamples = (int)Math.Round(sr * 0.78);
        float[] pcm = new float[totalSamples];
        var rng = new Random(seed);
        for (int i = 0; i < totalSamples; i++)
        {
            double u = (double)i / totalSamples;
            double t = (double)i / sr;
            double sample;
            if (u < 0.42)
            {
                // Reversed syllable order: vowel nucleus first (~720 / 1220 / 2450 Hz)
                double env = Math.Sin(Math.PI * (u / 0.42));
                sample = env * (
                    (0.58 * Math.Sin(2.0 * Math.PI * 720.0 * pitchShift * t)) +
                    (0.30 * Math.Sin(2.0 * Math.PI * 1220.0 * pitchShift * t)) +
                    (0.12 * Math.Sin(2.0 * Math.PI * 2450.0 * pitchShift * t)));
            }
            else if (u < 0.52)
            {
                sample = 0.03 * Math.Sin(2.0 * Math.PI * 350.0 * t);
            }
            else
            {
                // Followed by first-syllable formants (~480 / 1950 / 2800 Hz)
                double env = Math.Sin(Math.PI * ((u - 0.52) / 0.48));
                sample = env * (
                    (0.55 * Math.Sin(2.0 * Math.PI * 480.0 * pitchShift * t)) +
                    (0.32 * Math.Sin(2.0 * Math.PI * 1950.0 * pitchShift * t)) +
                    (0.13 * Math.Sin(2.0 * Math.PI * 2800.0 * pitchShift * t)));
            }

            double noise = ((rng.NextDouble() * 2.0) - 1.0) * 0.0015;
            pcm[i] = Math.Clamp((float)((sample * gain) + noise), -1f, 1f);
        }

        return pcm;
    }

    // Helper: genuinely DIFFERENT speaker (distinct vocal tract length & bright/deep formant ratios)
    static float[] SynthesizeDifferentSpeakerHeyScout(float gain = 0.24f, int seed = 1350)
    {
        int sr = PcmAudioResampler.TargetSampleRate;
        int totalSamples = (int)Math.Round(sr * 0.72);
        float[] pcm = new float[totalSamples];
        var rng = new Random(seed);
        for (int i = 0; i < totalSamples; i++)
        {
            double u = (double)i / totalSamples;
            double t = (double)i / sr;
            double sample;
            if (u < 0.38)
            {
                // Much higher/brighter vocal tract (F1/F2/F3 shifted +48% with brighter harmonic tilt)
                double env = Math.Sin(Math.PI * (u / 0.38));
                sample = env * (
                    (0.28 * Math.Sin(2.0 * Math.PI * 710.0 * t)) +
                    (0.42 * Math.Sin(2.0 * Math.PI * 2880.0 * t)) +
                    (0.30 * Math.Sin(2.0 * Math.PI * 4150.0 * t)));
            }
            else if (u < 0.48)
            {
                sample = 0.04 * Math.Sin(2.0 * Math.PI * 520.0 * t);
            }
            else if (u < 0.60)
            {
                double env = Math.Sin(Math.PI * ((u - 0.48) / 0.12));
                sample = env * (
                    (0.40 * Math.Sin(2.0 * Math.PI * 5400.0 * t)) +
                    (0.40 * Math.Sin(2.0 * Math.PI * 6500.0 * t)) +
                    (0.20 * ((rng.NextDouble() * 2.0) - 1.0)));
            }
            else
            {
                double env = Math.Sin(Math.PI * ((u - 0.60) / 0.40));
                sample = env * (
                    (0.30 * Math.Sin(2.0 * Math.PI * 1060.0 * t)) +
                    (0.40 * Math.Sin(2.0 * Math.PI * 1820.0 * t)) +
                    (0.30 * Math.Sin(2.0 * Math.PI * 3650.0 * t)));
            }

            double noise = ((rng.NextDouble() * 2.0) - 1.0) * 0.002;
            pcm[i] = Math.Clamp((float)((sample * gain) + noise), -1f, 1f);
        }

        return pcm;
    }

    // 13a. Compact 64D-128D unit embedding extraction & non-speech rejection
    int vpDim = SpeakerVoiceprintExtractor.EmbeddingDimension;
    Check(vpDim is >= 64 and <= 128,
        $"voiceprint_dim_in_64_128 ({vpDim})");
    Check(!SpeakerVoiceprintExtractor.TryExtractEmbedding(new float[16000], out _), "voiceprint_rejects_silence");
    Check(!SpeakerVoiceprintExtractor.TryExtractEmbedding(SynthesizeWhiteNoise(16000, gain: 0.18f, seed: 1302), out _), "voiceprint_rejects_white_noise");
    Check(!SpeakerVoiceprintExtractor.TryExtractEmbedding(SynthesizeTonalHum(440.0, 0.85, 0.25f), out _), "voiceprint_rejects_pure_tone");

    float[] normalClip = SynthesizeHeyScout(gain: 0.24f, pitchShift: 1.00f, durationScale: 1.00f, noiseLevel: 0.001f, seed: 1310);
    float[] quietClip = SynthesizeHeyScout(gain: 0.018f, pitchShift: 0.99f, durationScale: 1.03f, noiseLevel: 0.0003f, seed: 1311);
    float[] naturalClip = SynthesizeHeyScout(gain: 0.14f, pitchShift: 1.02f, durationScale: 0.96f, noiseLevel: 0.001f, seed: 1312);

    Check(SpeakerVoiceprintExtractor.TryExtractEmbedding(normalClip, out float[]? embNormal) && embNormal is not null, "voiceprint_extracts_normal_voice");
    Check(embNormal!.Length == SpeakerVoiceprintExtractor.EmbeddingDimension, "voiceprint_embedding_expected_dim");

    // 13b. Multi-tone enrollment builds BOTH phrase templates AND SpeakerVoiceprint memory
    var mtSession = new VoiceProfileEnrollmentSession("hey scout");
    DateTimeOffset tVp = new(2026, 12, 22, 14, 0, 0, TimeSpan.Zero);
    Check(mtSession.TryAddSample(normalClip, tVp, out _), "voiceprint_enroll_normal");
    Check(mtSession.TryAddSample(quietClip, tVp.AddSeconds(2), out _), "voiceprint_enroll_quiet");
    Check(mtSession.TryAddSample(naturalClip, tVp.AddSeconds(4), out _), "voiceprint_enroll_natural");

    VoiceWakeProfile mtProfile = mtSession.BuildProfile(tVp.AddSeconds(5));
    Check(mtProfile.IsValid, "voiceprint_multitone_profile_valid");
    Check(mtProfile.SpeakerVoiceprint is { IsValid: true, SampleCount: 3 }, "voiceprint_attached_with_3_samples");

    // JSON round-trip preserves SpeakerVoiceprint, and legacy JSON without SpeakerVoiceprint stays valid
    string mtJson = mtProfile.ToJson();
    VoiceWakeProfile mtRestored = VoiceWakeProfile.FromJson(mtJson);
    Check(mtRestored.SpeakerVoiceprint is { IsValid: true, SampleCount: 3 }, "voiceprint_json_roundtrip");

    string legacyJson = new VoiceWakeProfile(
        mtProfile.ProfileId,
        mtProfile.Phrase,
        mtProfile.TimeSlots,
        mtProfile.MelBands,
        mtProfile.CentroidVector,
        mtProfile.IntraProfileConsistency,
        mtProfile.Samples,
        mtProfile.CreatedUtc,
        SpeakerVoiceprint: null).ToJson();
    VoiceWakeProfile legacyRestored = VoiceWakeProfile.FromJson(legacyJson);
    Check(legacyRestored.IsValid && legacyRestored.SpeakerVoiceprint is null, "voiceprint_legacy_json_backward_compatible");

    // Same speaker: quiet voice & different command match strongly
    float[] veryQuietSameSpeaker = SynthesizeHeyScout(gain: 0.015f, pitchShift: 1.00f, durationScale: 1.01f, noiseLevel: 0.0002f, seed: 1320);
    float[] diffCommandSameSpeaker = SynthesizeSameSpeakerDifferentCommand(gain: 0.18f, pitchShift: 1.00f, seed: 1321);
    float[] differentSpeakerClip = SynthesizeDifferentSpeakerHeyScout(gain: 0.24f, seed: 1322);

    Check(SpeakerVoiceprintExtractor.TryExtractEmbedding(veryQuietSameSpeaker, out float[]? embQuiet) && embQuiet is not null, "voiceprint_extracts_very_quiet");
    Check(SpeakerVoiceprintExtractor.TryExtractEmbedding(diffCommandSameSpeaker, out float[]? embDiffCmd) && embDiffCmd is not null, "voiceprint_extracts_diff_command");
    Check(SpeakerVoiceprintExtractor.TryExtractEmbedding(differentSpeakerClip, out float[]? embOtherSpeaker) && embOtherSpeaker is not null, "voiceprint_extracts_other_speaker");

    float quietSpeakerScore = mtProfile.SpeakerVoiceprint!.ScoreSpeakerMatch(embQuiet!);
    float diffCmdSpeakerScore = mtProfile.SpeakerVoiceprint.ScoreSpeakerMatch(embDiffCmd!);
    float otherSpeakerScore = mtProfile.SpeakerVoiceprint.ScoreSpeakerMatch(embOtherSpeaker!);

    Check(quietSpeakerScore >= 0.78f, $"voiceprint_matches_quiet_voice (score={quietSpeakerScore:F3})");
    Check(diffCmdSpeakerScore >= 0.72f, $"voiceprint_matches_same_speaker_different_command (score={diffCmdSpeakerScore:F3})");
    Check(otherSpeakerScore < 0.62f, $"voiceprint_rejects_different_speaker (score={otherSpeakerScore:F3})");
    Check(quietSpeakerScore - otherSpeakerScore >= 0.22f,
        $"voiceprint_clear_speaker_separation (same={quietSpeakerScore:F3}, other={otherSpeakerScore:F3})");

    // 13c. Online EMA adaptation improves match on a new vocal tone
    var singleToneSession = new VoiceProfileEnrollmentSession("hey scout");
    Check(singleToneSession.TryAddSample(SynthesizeHeyScout(gain: 0.24f, pitchShift: 1.00f, seed: 1330), tVp, out _), "ema_enroll_1");
    Check(singleToneSession.TryAddSample(SynthesizeHeyScout(gain: 0.24f, pitchShift: 1.00f, seed: 1331), tVp.AddSeconds(1), out _), "ema_enroll_2");
    Check(singleToneSession.TryAddSample(SynthesizeHeyScout(gain: 0.24f, pitchShift: 1.00f, seed: 1332), tVp.AddSeconds(2), out _), "ema_enroll_3");
    VoiceWakeProfile adaptProfile = singleToneSession.BuildProfile(tVp.AddSeconds(3));

    float[] shiftedToneClip = SynthesizeHeyScout(gain: 0.024f, pitchShift: 1.09f, durationScale: 1.04f, noiseLevel: 0.0004f, seed: 1335);
    Check(SpeakerVoiceprintExtractor.TryExtractEmbedding(shiftedToneClip, out float[]? embShifted) && embShifted is not null, "ema_extracts_shifted_tone");
    float beforeAdapt = adaptProfile.SpeakerVoiceprint!.ScoreSpeakerMatch(embShifted!);
    int countBefore = adaptProfile.SpeakerVoiceprint.SampleCount;

    var adaptEngine = new AcousticWakeWordEngine(adaptProfile);
    for (int step = 0; step < 5; step++)
    {
        float[] adaptSample = SynthesizeHeyScout(gain: 0.024f, pitchShift: 1.09f, durationScale: 1.02f, noiseLevel: 0.0004f, seed: 1340 + step);
        Check(adaptEngine.TryAdaptSpeakerMemory(adaptSample, alpha: 0.12f), $"ema_adapt_step_{step}");
    }

    float afterAdapt = adaptProfile.SpeakerVoiceprint.ScoreSpeakerMatch(embShifted!);
    Check(adaptProfile.SpeakerVoiceprint.SampleCount == countBefore + 5, "ema_sample_count_incremented");
    Check(adaptProfile.SpeakerVoiceprint.IsValid, "ema_profile_remains_valid");
    Check(afterAdapt > beforeAdapt + 0.01f, $"ema_adaptation_improves_match (before={beforeAdapt:F4}, after={afterAdapt:F4})");

    // 13d. Fused AcousticWakeWordEngine accepts quiet same-speaker and rejects different speaker
    var fusedEngine = new AcousticWakeWordEngine(mtProfile);
    var fusedOpts = new WakeWordOptions(Enabled: true);
    float fusedQuietScore = FeedInChunks(fusedEngine, SynthesizeHeyScout(gain: 0.022f, pitchShift: 1.00f, durationScale: 1.00f, noiseLevel: 0.0003f, seed: 1360));
    fusedEngine.Reset();
    float fusedOtherSpeakerScore = FeedInChunks(fusedEngine, differentSpeakerClip);
    Check(fusedQuietScore >= fusedOpts.EffectiveMatchThreshold,
        $"fused_engine_accepts_quiet_same_speaker (score={fusedQuietScore:F3}, threshold={fusedOpts.EffectiveMatchThreshold:F3})");
    Check(fusedOtherSpeakerScore < fusedOpts.EffectiveMatchThreshold,
        $"fused_engine_rejects_different_speaker (score={fusedOtherSpeakerScore:F3}, threshold={fusedOpts.EffectiveMatchThreshold:F3})");

    // 13d-bis. The voiceprint is text-independent, so it may only veto: it must never raise a phrase score.
    foreach (var (clipName, clip) in new (string, float[])[]
    {
        ("different_command", diffCommandSameSpeaker),
        ("quiet_wake", veryQuietSameSpeaker),
        ("normal_wake", normalClip),
        ("other_speaker", differentSpeakerClip)
    })
    {
        float withVoiceprint = FeedInChunks(new AcousticWakeWordEngine(mtProfile), clip);
        float phraseOnly = FeedInChunks(new AcousticWakeWordEngine(legacyRestored), clip);
        Check(withVoiceprint <= phraseOnly + 1e-4f,
            $"voiceprint_never_boosts_{clipName} (with={withVoiceprint:F3}, phraseOnly={phraseOnly:F3})");
    }

    // 13e. OpenWakeWordEngine optional SpeakerVoiceprint verification gate
    using var owwGated = new OpenWakeWordEngine(
        modelsDirectory: null,
        fallbackEngine: new AcousticWakeWordEngine(mtProfile),
        speakerVoiceprint: mtProfile.SpeakerVoiceprint);
    float owwSameScore = owwGated.ApplySpeakerVerificationGate(0.90f, veryQuietSameSpeaker);
    Check(owwSameScore >= 0.80f && owwGated.LastSpeakerMatchScore >= 0.75f,
        $"oww_speaker_gate_accepts_same_speaker (fused={owwSameScore:F3}, speaker={owwGated.LastSpeakerMatchScore:F3})");

    float owwOtherScore = owwGated.ApplySpeakerVerificationGate(0.90f, differentSpeakerClip);
    Check(owwOtherScore < 0.45f, $"oww_speaker_gate_suppresses_different_speaker (fused={owwOtherScore:F3}, speaker={owwGated.LastSpeakerMatchScore:F3})");

    float owwNoiseScore = owwGated.ApplySpeakerVerificationGate(0.90f, SynthesizeWhiteNoise(16000, gain: 0.15f, seed: 1370));
    Check(owwNoiseScore == 0f, "oww_speaker_gate_suppresses_noise");

    int owwCountBefore = mtProfile.SpeakerVoiceprint.SampleCount;
    Check(owwGated.TryAdaptSpeakerMemory(normalClip, alpha: 0.08f), "oww_try_adapt_speaker_memory");
    Check(mtProfile.SpeakerVoiceprint.SampleCount == owwCountBefore + 1, "oww_adapt_increments_voiceprint_count");
}

// ============================================================================
// 14. Fail-closed verification, candidate tail and wake phrase stripping (rc7 regressions)
// ============================================================================
{
    float[] frame = new float[1600];
    Array.Fill(frame, 0.2f);

    // Without a verifier (Whisper missing) a Stage-1 hit must never open the microphone UI.
    int fired = 0;
    using (var closed = new WakeWordListenerService(new CertainWakeWordEngine(), () => false, useHardwareCapture: false) { RequireVerification = true })
    {
        closed.WakeWordTriggered += _ => fired++;
        closed.Enable(new WakeWordOptions(Enabled: true));
        Check(!closed.ProcessPcm16kFrame(frame) && fired == 0, "missing_verifier_fails_closed");
    }

    // Stage 1 can fire mid-phrase; the verifier must hear the end of the phrase too.
    int verifiedSamples = 0;
    using (var tail = new WakeWordListenerService(new CertainWakeWordEngine(), () => false, useHardwareCapture: false)
    {
        RequireVerification = true,
        CandidateTailSeconds = 0.4,
        PhraseVerifier = (pcm, _) => { verifiedSamples = pcm.Length; return Task.FromResult(true); }
    })
    {
        tail.WakeWordTriggered += _ => fired++;
        tail.Enable(new WakeWordOptions(Enabled: true));
        Check(!tail.ProcessPcm16kFrame(frame) && verifiedSamples == 0, "candidate_waits_for_tail");
        bool any = false;
        for (int i = 0; i < 4; i++) any |= tail.ProcessPcm16kFrame(frame);
        Check(any && fired == 1 && verifiedSamples == 8000, $"candidate_verified_with_tail (samples={verifiedSamples})");
        Check(tail.SnapshotRecentAudio().Length == 8000, "recent_audio_available_for_command");
    }

    Check(WakeWordListenerService.StripWakePhrase("Oye Scout, abre mis archivos.") == "abre mis archivos", "strip_oye_scout_command");
    Check(WakeWordListenerService.StripWakePhrase("bueno pues. Hey Scout abre Spotify") == "abre Spotify", "strip_drops_speech_before_phrase");
    Check(WakeWordListenerService.StripWakePhrase("Oye Scout.") == "", "strip_phrase_only_is_empty");
    Check(WakeWordListenerService.StripWakePhrase("abre mis archivos") == "abre mis archivos", "strip_without_phrase_keeps_text");
}

// 15. Parallel Stage-1 immediate detection + Stage-2 confirm/cancel events + VoiceGpuPolicy
{
    var now = new DateTimeOffset(2026, 12, 24, 18, 0, 0, TimeSpan.Zero);
    var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    int detected = 0, confirmed = 0, cancelled = 0, triggered = 0;
    string? detectedToken = null, confirmedToken = null;
    using (var listener = new WakeWordListenerService(
        new CertainWakeWordEngine(),
        isBatterySaverActive: () => false,
        utcNowProvider: () => now,
        useHardwareCapture: false,
        phraseVerifier: (_, _) => gate.Task))
    {
        listener.RequireVerification = true;
        listener.WakeWordDetected += e => { detected++; detectedToken = e.SessionToken; };
        listener.WakeWordConfirmed += e => { confirmed++; confirmedToken = e.SessionToken; };
        listener.WakeWordCancelled += _ => cancelled++;
        listener.WakeWordTriggered += _ => triggered++;
        listener.Enable(new WakeWordOptions(Enabled: true));

        float[] frame = new float[1600];
        Array.Fill(frame, 0.25f);
        listener.ProcessPcm16kFrame(frame);

        Check(detected == 1 && confirmed == 0 && cancelled == 0 && triggered == 0,
            "stage1_fires_WakeWordDetected_immediately_before_stage2_completes");

        gate.SetResult(true);
        listener.WaitForPendingVerificationAsync().GetAwaiter().GetResult();
        Check(confirmed == 1 && triggered == 1 && cancelled == 0 && confirmedToken == detectedToken,
            "stage2_confirm_matches_session_token_and_triggers");
    }

    int rejDetected = 0, rejConfirmed = 0, rejCancelled = 0, rejTriggered = 0;
    string? rejReason = null;
    using (var rejectListener = new WakeWordListenerService(
        new CertainWakeWordEngine(),
        isBatterySaverActive: () => false,
        utcNowProvider: () => now.AddSeconds(10),
        useHardwareCapture: false,
        phraseVerifier: (_, _) => Task.FromResult(false)))
    {
        rejectListener.RequireVerification = true;
        rejectListener.WakeWordDetected += _ => rejDetected++;
        rejectListener.WakeWordConfirmed += _ => rejConfirmed++;
        rejectListener.WakeWordCancelled += e => { rejCancelled++; rejReason = e.CancelReason; };
        rejectListener.WakeWordTriggered += _ => rejTriggered++;
        rejectListener.Enable(new WakeWordOptions(Enabled: true));

        float[] frame = new float[1600];
        Array.Fill(frame, 0.25f);
        rejectListener.ProcessPcm16kFrame(frame);
        rejectListener.WaitForPendingVerificationAsync().GetAwaiter().GetResult();
        Check(rejDetected == 1 && rejCancelled == 1 && rejConfirmed == 0 && rejTriggered == 0 && rejReason == "rejected",
            "stage2_rejection_cancels_silently_without_triggering");
    }

    var acRtx = VoiceGpuPolicy.Resolve(new VoiceGpuEnvironment(OnBattery: false, HasDiscreteGpu: true, FreeVramBytes: 4096L * 1024 * 1024));
    Check(acRtx.UseGpu && acRtx.GpuDevice == VoiceGpuPolicy.AutoDiscreteGpuDevice && acRtx.IdleTimeout == VoiceGpuPolicy.DefaultAcIdleTimeout && acRtx.MaxVramBytes == VoiceGpuPolicy.DefaultMaxVramBudgetBytes,
        "voice_gpu_policy_ac_rtx_auto_discrete_and_bounded_idle");

    var battery = VoiceGpuPolicy.Resolve(new VoiceGpuEnvironment(OnBattery: true, HasDiscreteGpu: true, FreeVramBytes: 4096L * 1024 * 1024));
    Check(!battery.UseGpu && battery.Reason == "battery-cpu" && battery.IdleTimeout == VoiceGpuPolicy.DefaultBatteryIdleTimeout,
        "voice_gpu_policy_battery_falls_back_to_cpu");

    var noRtx = VoiceGpuPolicy.Resolve(new VoiceGpuEnvironment(OnBattery: false, HasDiscreteGpu: false));
    Check(!noRtx.UseGpu && noRtx.Reason == "no-discrete-gpu",
        "voice_gpu_policy_no_rtx_falls_back_to_cpu");

    var lowVram = VoiceGpuPolicy.Resolve(new VoiceGpuEnvironment(OnBattery: false, HasDiscreteGpu: true, FreeVramBytes: 256L * 1024 * 1024));
    Check(!lowVram.UseGpu && lowVram.Reason == "vram-pressure",
        "voice_gpu_policy_vram_pressure_falls_back_to_cpu");
}

Console.WriteLine($"PASS: Scout.WakeWord.Checks ({passed}/{passed})");

sealed class CertainWakeWordEngine : IWakeWordEngine
{
    public string EngineId => "always-certain";
    public float EvaluateFrame(ReadOnlySpan<float> pcm16kMono) => 0.99f;
    public void Reset() { }
}

sealed class CountingWakeWordEngine : IWakeWordEngine
{
    readonly IWakeWordEngine inner;
    public int EvaluateCalls { get; private set; }

    public CountingWakeWordEngine(IWakeWordEngine inner) => this.inner = inner;

    public string EngineId => inner.EngineId;

    public float EvaluateFrame(ReadOnlySpan<float> pcm16kMono)
    {
        EvaluateCalls++;
        return inner.EvaluateFrame(pcm16kMono);
    }

    public void Reset() => inner.Reset();
}
