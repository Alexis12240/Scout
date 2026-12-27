using System;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using Scout.Core;

namespace Scout;

/// <summary>Opt-in low-power background wake-word listener ("Hey Scout").
/// Captures microphone audio via WASAPI, resamples to 16 kHz mono, keeps a bounded 1.5 s
/// pre-roll ring buffer, gates frames by cheap RMS energy before calling IWakeWordEngine,
/// enforces cooldown, auto-pauses on battery saver, and securely zeroes all audio buffers
/// on disable, pause, error, or dispose. Never loads whisper.dll or persists raw audio.</summary>
public sealed class WakeWordListenerService : IDisposable
{
    static readonly Guid IeeeFloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");
    static readonly Guid PcmSubFormat = new("00000001-0000-0010-8000-00aa00389b71");

    const int EAccessDenied = unchecked((int)0x80070005);
    const int ENotFound = unchecked((int)0x80070490);
    const int AudclntEDeviceInUse = unchecked((int)0x8889000A);
    const int AudclntEDeviceInvalidated = unchecked((int)0x88890004);
    const int SilenceResetSampleThreshold = PcmAudioResampler.TargetSampleRate / 4; // 250 ms
    static readonly TimeSpan PowerPollInterval = TimeSpan.FromSeconds(10);

    readonly object sync = new();
    readonly IWakeWordEngine engine;
    readonly ISpeechEnhancer? speechEnhancer;
    readonly FarFieldAudioFrontEnd farFieldFrontEnd = new();
    readonly Func<bool> batterySaverProbe;
    readonly Func<DateTimeOffset> utcNowProvider;
    readonly bool useHardwareCapture;

    WakeWordOptions activeOptions = new();
    WakeWordState state = WakeWordState.Disabled;
    string? lastErrorCode;
    bool enabledRequested;
    bool powerEventsSubscribed;
    bool disposed;
    // Whoever stops the capture holds the lock while waiting for its thread, so that thread must not wait for the lock.
    volatile bool captureLeaving;

    MMDeviceEnumerator? enumerator;
    DeviceNotificationClient? notificationClient;
    MMDevice? device;
    WasapiCapture? capture;
    BoundedPcmRingBuffer? preRollBuffer;
    System.Threading.Timer? powerPollTimer;
    string? activeDeviceId;
    bool usingDefaultDevice;
    bool isFloat32;
    int sourceSampleRate;
    int sourceChannels;

    DateTimeOffset? lastTriggerUtc;
    int consecutiveSilentSamples;
    bool engineHasPendingSpeech;
    bool stage2VerificationInFlight;
    CancellationTokenSource? stage2Cts;
    Task? pendingStage2Task;
    Func<float[], CancellationToken, Task<bool>>? phraseVerifier;
    float[]? enhancerScratch;
    int candidateTailRemaining;
    float candidateConfidence;
    string? candidateSessionToken;

    public event Action<WakeWordCandidateEvent>? WakeWordDetected;
    public event Action<WakeWordConfirmationEvent>? WakeWordConfirmed;
    public event Action<WakeWordConfirmationEvent>? WakeWordCancelled;
    public event Action<WakeWordTriggerEvent>? WakeWordTriggered;
    public event Action<WakeWordState, string?>? StateChanged;

    public WakeWordListenerService(
        IWakeWordEngine engine,
        Func<bool>? isBatterySaverActive = null,
        Func<DateTimeOffset>? utcNowProvider = null,
        bool useHardwareCapture = true,
        ISpeechEnhancer? speechEnhancer = null,
        Func<float[], CancellationToken, Task<bool>>? phraseVerifier = null)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.speechEnhancer = speechEnhancer;
        this.batterySaverProbe = isBatterySaverActive ?? ProbeWindowsBatterySaver;
        this.utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
        this.useHardwareCapture = useHardwareCapture;
        this.phraseVerifier = phraseVerifier;
    }

    /// <summary>Optional Stage-2 ("Hey Siri" 2-stage cascade) verifier invoked when Stage-1 acoustic
    /// detection fires. Receives a defensive copy of the 1.2–1.6 s pre-roll 16 kHz PCM ring buffer and
    /// returns true only if the wake phrase is confirmed (e.g. via Whisper + MatchesWakePhraseTranscript).
    /// When null, Stage-1 triggers directly unless <see cref="RequireVerification"/> is set.</summary>
    public Func<float[], CancellationToken, Task<bool>>? PhraseVerifier
    {
        get
        {
            lock (sync)
            {
                return phraseVerifier;
            }
        }
        set
        {
            lock (sync)
            {
                phraseVerifier = value;
            }
        }
    }

    /// <summary>Fail closed: with no <see cref="PhraseVerifier"/>, Stage-1 hits are discarded. Acoustic matching
    /// alone is not reliable enough to open the microphone UI from continuous listening.</summary>
    public bool RequireVerification { get; set; }

    /// <summary>Extra audio collected after a Stage-1 hit before verifying. Stage 1 can fire before the phrase
    /// has finished, and a truncated "oye sco" would be rejected.</summary>
    public double CandidateTailSeconds { get; set; }

    /// <summary>Most recent audio handed to the verifier, in seconds; 0 means the whole pre-roll.</summary>
    public double VerificationWindowSeconds { get; set; }

    /// <summary>Copy of the rolling pre-roll audio (empty when not listening). The caller must zero it.</summary>
    public float[] SnapshotRecentAudio()
    {
        lock (sync)
        {
            return preRollBuffer?.Snapshot() ?? [];
        }
    }

    /// <summary>Text after the wake phrase, without trailing sentence punctuation; the text unchanged when it
    /// contains no wake phrase.</summary>
    public static string StripWakePhrase(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
        {
            string token = NormalizeTranscript(words[i]);
            if (IsDirectScoutToken(token)
                || (i > 0 && IsWakeGreetingToken(NormalizeTranscript(words[i - 1])) && IsFuzzyScoutToken(token)))
            {
                return string.Join(' ', words, i + 1, words.Length - i - 1).Trim(' ', '.', ',', ';', ':', '¡', '!', '¿', '?');
            }
        }

        return text.Trim();
    }

    /// <summary>Maximum time allowed for an async Stage-2 PhraseVerifier call before rejecting.</summary>
    public TimeSpan Stage2VerificationTimeout { get; set; } = TimeSpan.FromSeconds(2.5);

    /// <summary>Awaits any currently in-flight async Stage-2 verification (useful for deterministic tests).</summary>
    public Task WaitForPendingVerificationAsync()
    {
        Task? pending;
        lock (sync)
        {
            pending = pendingStage2Task;
        }

        return pending ?? Task.CompletedTask;
    }

    /// <summary>Fuzzy wake-phrase transcript matcher for Stage-2 Whisper/ASR confirmation.
    /// Recognizes "hey scout", "oye scout", "ey scout", "ei scout", "hi scout", and "scout"
    /// with punctuation/diacritic normalization and controlled edit-distance tolerance.</summary>
    public static bool MatchesWakePhraseTranscript(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string normalized = NormalizeTranscript(text);
        if (normalized.Length == 0)
        {
            return false;
        }

        string[] tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return false;
        }

        for (int i = 0; i < tokens.Length; i++)
        {
            string tok = tokens[i];
            if (IsDirectScoutToken(tok))
            {
                return true;
            }

            if (i + 1 < tokens.Length && IsWakeGreetingToken(tok) && IsFuzzyScoutToken(tokens[i + 1]))
            {
                return true;
            }
        }

        return false;
    }

    public SpeechEnhancerMetrics? SpeechEnhancerMetrics => speechEnhancer?.GetMetrics();

    public WakeWordState State
    {
        get
        {
            lock (sync)
            {
                return state;
            }
        }
    }

    public string? LastErrorCode
    {
        get
        {
            lock (sync)
            {
                return lastErrorCode;
            }
        }
    }

    public int PreRollBufferedSamples
    {
        get
        {
            lock (sync)
            {
                return preRollBuffer?.Count ?? 0;
            }
        }
    }

    public int PreRollCapacitySamples
    {
        get
        {
            lock (sync)
            {
                return preRollBuffer?.Capacity ?? 0;
            }
        }
    }

    /// <summary>Enables wake-word listening only when options.Enabled is explicitly true.
    /// Auto-pauses if Windows Battery Saver is active and PauseOnBatterySaver is enabled.</summary>
    public void Enable(WakeWordOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        WakeWordState nextState;
        string? nextError = null;

        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            activeOptions = options;

            if (!options.Enabled)
            {
                enabledRequested = false;
                TeardownCaptureLocked(clearBuffer: true);
                StopPowerMonitoringLocked();
                nextState = SetStateLocked(WakeWordState.Disabled, null);
            }
            else
            {
                enabledRequested = true;
                StartPowerMonitoringLocked();

                if (options.PauseOnBatterySaver && SafeProbeBatterySaver())
                {
                    TeardownCaptureLocked(clearBuffer: true);
                    nextState = SetStateLocked(WakeWordState.PausedBattery, null);
                }
                else
                {
                    nextState = StartListeningLocked(options, out nextError);
                }
            }
        }

        StateChanged?.Invoke(nextState, nextError);
    }

    /// <summary>Disables wake-word listening, releases the microphone, resets the engine,
    /// and cryptographically zeroes the pre-roll audio ring buffer.</summary>
    public void Disable()
    {
        bool changed;
        lock (sync)
        {
            enabledRequested = false;
            TeardownCaptureLocked(clearBuffer: true);
            StopPowerMonitoringLocked();
            lastTriggerUtc = null;
            changed = state != WakeWordState.Disabled || lastErrorCode is not null;
            state = WakeWordState.Disabled;
            lastErrorCode = null;
        }

        if (changed)
        {
            StateChanged?.Invoke(WakeWordState.Disabled, null);
        }
    }

    /// <summary>Re-evaluates battery saver state and pauses or resumes listening accordingly.</summary>
    public void RefreshPowerState()
    {
        WakeWordState? notifiedState = null;
        string? notifiedError = null;

        lock (sync)
        {
            if (disposed || !enabledRequested || !activeOptions.Enabled)
            {
                return;
            }

            bool batterySaver = activeOptions.PauseOnBatterySaver && SafeProbeBatterySaver();
            if (batterySaver)
            {
                if (state != WakeWordState.PausedBattery)
                {
                    TeardownCaptureLocked(clearBuffer: true);
                    notifiedState = SetStateLocked(WakeWordState.PausedBattery, null);
                }
            }
            else if (state == WakeWordState.PausedBattery)
            {
                notifiedState = StartListeningLocked(activeOptions, out notifiedError);
            }
        }

        if (notifiedState.HasValue)
        {
            StateChanged?.Invoke(notifiedState.Value, notifiedError);
        }
    }

    /// <summary>Processes a single 16 kHz mono float32 PCM frame through the pre-roll buffer,
    /// cheap RMS gate, IWakeWordEngine, and cooldown gate. Safe to invoke from WASAPI callbacks
    /// or deterministic tests.</summary>
    public bool ProcessPcm16kFrame(ReadOnlySpan<float> pcm16kMono) => ProcessFrame(pcm16kMono, fromCapture: false);

    /// <summary>Takes the lock; false when it is the thread of the capture and the capture is being stopped.</summary>
    bool Enter(bool fromCapture)
    {
        if (!fromCapture)
        {
            Monitor.Enter(sync);
            return true;
        }

        while (!Monitor.TryEnter(sync, 5))
        {
            if (captureLeaving)
            {
                return false;
            }
        }

        return true;
    }

    bool ProcessFrame(ReadOnlySpan<float> pcm16kMono, bool fromCapture)
    {
        if (pcm16kMono.IsEmpty)
        {
            return false;
        }

        WakeWordTriggerEvent? triggerEvent = null;
        WakeWordCandidateEvent? candidateEvent = null;
        WakeWordConfirmationEvent? syncConfirmEvent = null;
        WakeWordConfirmationEvent? syncCancelEvent = null;
        if (!Enter(fromCapture))
        {
            return false;
        }

        try
        {
            if (disposed || state != WakeWordState.ListeningIdle || preRollBuffer is null)
            {
                return false;
            }

            WakeWordOptions options = activeOptions;
            if (enhancerScratch is null || enhancerScratch.Length < pcm16kMono.Length)
            {
                if (enhancerScratch is not null)
                {
                    CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(enhancerScratch.AsSpan()));
                }

                enhancerScratch = new float[pcm16kMono.Length];
            }

            Span<float> scratchSpan = enhancerScratch.AsSpan(0, pcm16kMono.Length);
            pcm16kMono.CopyTo(scratchSpan);
            farFieldFrontEnd.ProcessInPlace(scratchSpan);
            if (speechEnhancer is { IsActive: true })
            {
                speechEnhancer.ProcessInPlace(scratchSpan);
            }

            ReadOnlySpan<float> effectivePcm = scratchSpan;

            preRollBuffer.Write(effectivePcm);

            float confidence;
            if (candidateTailRemaining > 0)
            {
                candidateTailRemaining -= effectivePcm.Length;
                if (candidateTailRemaining > 0)
                {
                    return false;
                }

                confidence = candidateConfidence;
                goto Candidate;
            }

            // Stage 1: Cheap RMS energy gate avoids invoking the KWS engine during idle silence.
            float rms = PcmAudioResampler.ComputeRms(effectivePcm);
            if (rms < options.EffectiveRmsGateThreshold)
            {
                if (engineHasPendingSpeech)
                {
                    consecutiveSilentSamples += effectivePcm.Length;
                    if (consecutiveSilentSamples >= SilenceResetSampleThreshold)
                    {
                        engine.Reset();
                        engineHasPendingSpeech = false;
                        consecutiveSilentSamples = 0;
                    }
                }

                return false;
            }

            consecutiveSilentSamples = 0;
            engineHasPendingSpeech = true;
            confidence = engine.EvaluateFrame(effectivePcm);

            if (!float.IsFinite(confidence) || confidence < options.EffectiveMatchThreshold)
            {
                return false;
            }

            if (phraseVerifier is null && RequireVerification)
            {
                engine.Reset();
                return false;
            }

            if (phraseVerifier is not null && CandidateTailSeconds > 0)
            {
                DateTimeOffset detectedAt = utcNowProvider();
                if (lastTriggerUtc.HasValue && (detectedAt - lastTriggerUtc.Value) < options.EffectiveCooldown)
                {
                    engine.Reset();
                    return false;
                }

                engine.Reset();
                candidateConfidence = confidence;
                candidateSessionToken = Guid.NewGuid().ToString("N");
                candidateTailRemaining = (int)(CandidateTailSeconds * PcmAudioResampler.TargetSampleRate);
                candidateEvent = new WakeWordCandidateEvent(
                    TimestampUtc: detectedAt,
                    Confidence: Math.Clamp(confidence, 0f, 1f),
                    SessionToken: candidateSessionToken,
                    Phrase: options.NormalizedPhrase(),
                    EngineId: engine.EngineId);
                goto NotifyOutsideLock;
            }

        Candidate:
            DateTimeOffset now = utcNowProvider();
            if (lastTriggerUtc.HasValue && (now - lastTriggerUtc.Value) < options.EffectiveCooldown)
            {
                candidateSessionToken = null;
                return false;
            }

            string sessionToken = candidateSessionToken ?? Guid.NewGuid().ToString("N");
            bool alreadyAnnounced = candidateSessionToken is not null;
            candidateSessionToken = null;

            float[] preRollCopy = TakeVerificationWindow(preRollBuffer.Snapshot());
            engine.Reset();
            engineHasPendingSpeech = false;
            consecutiveSilentSamples = 0;

            if (!alreadyAnnounced)
            {
                candidateEvent = new WakeWordCandidateEvent(
                    TimestampUtc: now,
                    Confidence: Math.Clamp(confidence, 0f, 1f),
                    SessionToken: sessionToken,
                    Phrase: options.NormalizedPhrase(),
                    EngineId: engine.EngineId);
            }

            Func<float[], CancellationToken, Task<bool>>? verifier = phraseVerifier;
            if (verifier is not null)
            {
                if (stage2VerificationInFlight)
                {
                    CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(preRollCopy.AsSpan()));
                    if (alreadyAnnounced)
                    {
                        syncCancelEvent = new WakeWordConfirmationEvent(now, sessionToken, Confirmed: false, CancelReason: "verification_busy");
                    }
                    goto NotifyOutsideLock;
                }

                stage2VerificationInFlight = true;
                CancellationToken stage2Token = stage2Cts?.Token ?? CancellationToken.None;
                if (!HandleStage2VerificationLocked(
                        verifier,
                        preRollCopy,
                        confidence,
                        now,
                        sessionToken,
                        options.NormalizedPhrase(),
                        engine.EngineId,
                        stage2Token,
                        out triggerEvent,
                        out syncConfirmEvent,
                        out syncCancelEvent))
                {
                    goto NotifyOutsideLock;
                }
            }
            else
            {
                lastTriggerUtc = now;
                state = WakeWordState.Triggered;
                syncConfirmEvent = new WakeWordConfirmationEvent(now, sessionToken, Confirmed: true, CancelReason: null, VerificationMs: 0);
                triggerEvent = new WakeWordTriggerEvent(
                    TimestampUtc: now,
                    Confidence: Math.Clamp(confidence, 0f, 1f),
                    PreRollPcm16k: preRollCopy,
                    SessionToken: sessionToken,
                    Phrase: options.NormalizedPhrase(),
                    EngineId: engine.EngineId);
            }
        }
        finally
        {
            Monitor.Exit(sync);
        }

    NotifyOutsideLock:
        if (candidateEvent is not null)
        {
            WakeWordDetected?.Invoke(candidateEvent);
        }

        if (syncCancelEvent is not null)
        {
            WakeWordCancelled?.Invoke(syncCancelEvent);
        }

        if (syncConfirmEvent is not null)
        {
            WakeWordConfirmed?.Invoke(syncConfirmEvent);
        }

        if (triggerEvent is not null)
        {
            RaiseTriggerAndResumeIdle(triggerEvent, fromCapture);
            return true;
        }

        return false;
    }

    float[] TakeVerificationWindow(float[] recent)
    {
        int keep = (int)(VerificationWindowSeconds * PcmAudioResampler.TargetSampleRate);
        if (keep <= 0 || recent.Length <= keep)
        {
            return recent;
        }

        float[] window = recent.AsSpan(recent.Length - keep).ToArray();
        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(recent.AsSpan()));
        return window;
    }

    bool HandleStage2VerificationLocked(
        Func<float[], CancellationToken, Task<bool>> verifier,
        float[] preRollCopy,
        float confidence,
        DateTimeOffset candidateTime,
        string sessionToken,
        string phrase,
        string engineId,
        CancellationToken parentToken,
        out WakeWordTriggerEvent? syncTriggerEvent,
        out WakeWordConfirmationEvent? syncConfirmEvent,
        out WakeWordConfirmationEvent? syncCancelEvent)
    {
        syncTriggerEvent = null;
        syncConfirmEvent = null;
        syncCancelEvent = null;
        long startedTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        TimeSpan timeout = Stage2VerificationTimeout > TimeSpan.FromMilliseconds(50)
            ? Stage2VerificationTimeout
            : TimeSpan.FromSeconds(2.5);

        CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(parentToken);
        linkedCts.CancelAfter(timeout);

        Task<bool> verifyTask;
        try
        {
            verifyTask = verifier(preRollCopy, linkedCts.Token) ?? Task.FromResult(false);
        }
        catch
        {
            linkedCts.Dispose();
            stage2VerificationInFlight = false;
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(preRollCopy.AsSpan()));
            syncCancelEvent = new WakeWordConfirmationEvent(
                utcNowProvider(),
                sessionToken,
                Confirmed: false,
                CancelReason: "verifier_error",
                VerificationMs: System.Diagnostics.Stopwatch.GetElapsedTime(startedTicks).TotalMilliseconds);
            return false;
        }

        if (verifyTask.IsCompleted)
        {
            bool verified = false;
            string? cancelReason = null;
            try
            {
                verified = verifyTask.Status == TaskStatus.RanToCompletion && verifyTask.Result;
                if (!verified)
                {
                    cancelReason = verifyTask.IsCanceled ? "timeout" : "rejected";
                }
            }
            catch
            {
                verified = false;
                cancelReason = "verifier_error";
            }
            finally
            {
                linkedCts.Dispose();
                stage2VerificationInFlight = false;
            }

            double verifyMs = System.Diagnostics.Stopwatch.GetElapsedTime(startedTicks).TotalMilliseconds;
            if (!verified || disposed || !enabledRequested || state != WakeWordState.ListeningIdle)
            {
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(preRollCopy.AsSpan()));
                syncCancelEvent = new WakeWordConfirmationEvent(
                    utcNowProvider(),
                    sessionToken,
                    Confirmed: false,
                    CancelReason: cancelReason ?? "not_listening",
                    VerificationMs: verifyMs);
                return false;
            }

            lastTriggerUtc = candidateTime;
            state = WakeWordState.Triggered;
            pendingStage2Task = null;
            syncConfirmEvent = new WakeWordConfirmationEvent(candidateTime, sessionToken, Confirmed: true, CancelReason: null, VerificationMs: verifyMs);
            syncTriggerEvent = new WakeWordTriggerEvent(
                TimestampUtc: candidateTime,
                Confidence: Math.Clamp(confidence, 0f, 1f),
                PreRollPcm16k: preRollCopy,
                SessionToken: sessionToken,
                Phrase: phrase,
                EngineId: engineId);
            return true;
        }

        pendingStage2Task = CompleteStage2VerificationAsync(
            verifyTask,
            linkedCts,
            preRollCopy,
            confidence,
            candidateTime,
            sessionToken,
            phrase,
            engineId,
            startedTicks);

        return false;
    }

    async Task CompleteStage2VerificationAsync(
        Task<bool> verifyTask,
        CancellationTokenSource linkedCts,
        float[] preRollCopy,
        float confidence,
        DateTimeOffset candidateTime,
        string sessionToken,
        string phrase,
        string engineId,
        long startedTicks)
    {
        bool verified = false;
        string? cancelReason = null;
        try
        {
            verified = await verifyTask.ConfigureAwait(false);
            if (!verified) cancelReason = "rejected";
        }
        catch (OperationCanceledException)
        {
            verified = false;
            cancelReason = "timeout";
        }
        catch
        {
            verified = false;
            cancelReason = "verifier_error";
        }
        finally
        {
            linkedCts.Dispose();
        }

        double verifyMs = System.Diagnostics.Stopwatch.GetElapsedTime(startedTicks).TotalMilliseconds;
        WakeWordTriggerEvent? triggerEvent = null;
        WakeWordConfirmationEvent? confirmEvent = null;
        WakeWordConfirmationEvent? cancelEvent = null;
        lock (sync)
        {
            stage2VerificationInFlight = false;
            DateTimeOffset now = utcNowProvider();
            if (verified && !disposed && enabledRequested && state == WakeWordState.ListeningIdle)
            {
                if (!lastTriggerUtc.HasValue || (now - lastTriggerUtc.Value) >= activeOptions.EffectiveCooldown)
                {
                    lastTriggerUtc = now;
                    state = WakeWordState.Triggered;
                    confirmEvent = new WakeWordConfirmationEvent(now, sessionToken, Confirmed: true, CancelReason: null, VerificationMs: verifyMs);
                    triggerEvent = new WakeWordTriggerEvent(
                        TimestampUtc: candidateTime,
                        Confidence: Math.Clamp(confidence, 0f, 1f),
                        PreRollPcm16k: preRollCopy,
                        SessionToken: sessionToken,
                        Phrase: phrase,
                        EngineId: engineId);
                }
                else
                {
                    cancelEvent = new WakeWordConfirmationEvent(now, sessionToken, Confirmed: false, CancelReason: "cooldown", VerificationMs: verifyMs);
                }
            }
            else
            {
                cancelEvent = new WakeWordConfirmationEvent(now, sessionToken, Confirmed: false, CancelReason: cancelReason ?? "not_listening", VerificationMs: verifyMs);
            }
        }

        if (triggerEvent is null)
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(preRollCopy.AsSpan()));
            if (cancelEvent is not null)
            {
                WakeWordCancelled?.Invoke(cancelEvent);
            }
            return;
        }

        if (confirmEvent is not null)
        {
            WakeWordConfirmed?.Invoke(confirmEvent);
        }

        RaiseTriggerAndResumeIdle(triggerEvent);
    }

    void RaiseTriggerAndResumeIdle(WakeWordTriggerEvent triggerEvent, bool fromCapture = false)
    {
        StateChanged?.Invoke(WakeWordState.Triggered, null);
        WakeWordTriggered?.Invoke(triggerEvent);

        bool resumedIdle = false;
        if (!Enter(fromCapture))
        {
            return;
        }

        try
        {
            if (!disposed && enabledRequested && state == WakeWordState.Triggered)
            {
                state = WakeWordState.ListeningIdle;
                resumedIdle = true;
            }
        }
        finally
        {
            Monitor.Exit(sync);
        }

        if (resumedIdle)
        {
            StateChanged?.Invoke(WakeWordState.ListeningIdle, null);
        }
    }

    /// <summary>Handles microphone revocation or capture device error by stopping capture,
    /// zeroing pre-roll buffers, and transitioning to WakeWordState.Error.</summary>
    public void NotifyDeviceError(string errorCode)
    {
        string normalized = string.IsNullOrWhiteSpace(errorCode) ? "mic_capture_error" : errorCode.Trim();
        bool notify;
        lock (sync)
        {
            if (disposed || state == WakeWordState.Disabled)
            {
                return;
            }

            TeardownCaptureLocked(clearBuffer: true);
            SetStateLocked(WakeWordState.Error, normalized);
            notify = true;
        }

        if (notify)
        {
            StateChanged?.Invoke(WakeWordState.Error, normalized);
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
            enabledRequested = false;
            TeardownCaptureLocked(clearBuffer: true);
            StopPowerMonitoringLocked();
            state = WakeWordState.Disabled;
            lastErrorCode = null;
        }
    }

    WakeWordState StartListeningLocked(WakeWordOptions options, out string? errorCode)
    {
        errorCode = null;
        TeardownCaptureLocked(clearBuffer: true);
        stage2Cts = new CancellationTokenSource();
        preRollBuffer = new BoundedPcmRingBuffer(options.PreRollSampleCount);
        engine.Reset();
        farFieldFrontEnd.Reset();
        speechEnhancer?.Reset();
        engineHasPendingSpeech = false;
        consecutiveSilentSamples = 0;

        if (!useHardwareCapture)
        {
            return SetStateLocked(WakeWordState.ListeningIdle, null);
        }

        try
        {
            enumerator = new MMDeviceEnumerator();
            device = ResolveActiveCaptureDevice(enumerator, options.DeviceId, out usingDefaultDevice);
            if (device is null)
            {
                throw new InvalidOperationException("mic_unavailable");
            }

            try
            {
                InitializeHardwareCaptureLocked(device);
            }
            catch when (!usingDefaultDevice)
            {
                // Saved/requested DeviceId failed to open; fall back to default active mic.
                ReleaseHardwareCaptureOnlyLocked();
                device.Dispose();
                device = ResolveActiveCaptureDevice(enumerator, requestedDeviceId: null, out usingDefaultDevice);
                if (device is null)
                {
                    throw new InvalidOperationException("mic_unavailable");
                }

                InitializeHardwareCaptureLocked(device);
            }

            return SetStateLocked(WakeWordState.ListeningIdle, null);
        }
        catch (Exception ex)
        {
            TeardownCaptureLocked(clearBuffer: true);
            errorCode = MapCaptureErrorCode(ex);
            return SetStateLocked(WakeWordState.Error, errorCode);
        }
    }

    void InitializeHardwareCaptureLocked(MMDevice targetDevice)
    {
        activeDeviceId = targetDevice.ID;
        capture = new WasapiCapture(targetDevice);
        WasapiSpeechCategoryHelper.TryConfigureSpeechCategory(capture);
        WaveFormat format = capture.WaveFormat;
        sourceSampleRate = format.SampleRate;
        sourceChannels = format.Channels;

        if (IsIeeeFloat32(format))
        {
            isFloat32 = true;
        }
        else if (IsPcm16(format))
        {
            isFloat32 = false;
        }
        else
        {
            throw new InvalidOperationException("mic_unsupported_format");
        }

        notificationClient = new DeviceNotificationClient(this);
        enumerator!.RegisterEndpointNotificationCallback(notificationClient);

        capture.DataAvailable += OnDataAvailable;
        capture.RecordingStopped += OnRecordingStopped;
        captureLeaving = false;
        capture.StartRecording();
    }

    void ReleaseHardwareCaptureOnlyLocked()
    {
        if (capture is not null)
        {
            captureLeaving = true;
            capture.DataAvailable -= OnDataAvailable;
            capture.RecordingStopped -= OnRecordingStopped;
            try { capture.StopRecording(); } catch { }
            try { capture.Dispose(); } catch { }
            capture = null;
        }

        if (enumerator is not null && notificationClient is not null)
        {
            try { enumerator.UnregisterEndpointNotificationCallback(notificationClient); } catch { }
            notificationClient = null;
        }
    }

    static MMDevice? ResolveActiveCaptureDevice(MMDeviceEnumerator devEnum, string? requestedDeviceId, out bool isDefault)
    {
        if (!string.IsNullOrWhiteSpace(requestedDeviceId))
        {
            try
            {
                MMDevice candidate = devEnum.GetDevice(requestedDeviceId);
                if (candidate.State == DeviceState.Active)
                {
                    isDefault = false;
                    return candidate;
                }

                candidate.Dispose();
            }
            catch
            {
                // Requested device missing or invalidated; fall back to system default.
            }
        }

        isDefault = true;
        foreach (Role role in new[] { Role.Communications, Role.Console })
        {
            try
            {
                MMDevice def = devEnum.GetDefaultAudioEndpoint(DataFlow.Capture, role);
                if (def.State == DeviceState.Active)
                {
                    return def;
                }

                def.Dispose();
            }
            catch
            {
                // Try next default role.
            }
        }

        try
        {
            foreach (MMDevice endpoint in devEnum.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                if (endpoint.State == DeviceState.Active)
                {
                    return endpoint;
                }

                endpoint.Dispose();
            }
        }
        catch
        {
            // No active capture endpoints available.
        }

        return null;
    }

    void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0)
        {
            return;
        }

        bool floatFormat;
        int sampleRate;
        int channels;
        if (!Enter(fromCapture: true))
        {
            return;
        }

        try
        {
            if (capture is null || !ReferenceEquals(sender, capture) || state != WakeWordState.ListeningIdle)
            {
                return;
            }

            floatFormat = isFloat32;
            sampleRate = sourceSampleRate;
            channels = sourceChannels;
        }
        finally
        {
            Monitor.Exit(sync);
        }

        float[]? resampled = null;
        try
        {
            ReadOnlySpan<byte> raw = e.Buffer.AsSpan(0, e.BytesRecorded);
            resampled = floatFormat
                ? PcmAudioResampler.ResampleFloat32BytesTo16kMono(raw, sampleRate, channels)
                : PcmAudioResampler.ResampleInt16To16kMono(raw, sampleRate, channels);

            if (resampled.Length > 0)
            {
                ProcessFrame(resampled, fromCapture: true);
            }
        }
        finally
        {
            if (resampled is not null && resampled.Length > 0)
            {
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(resampled.AsSpan()));
            }
        }
    }

    void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is null)
        {
            return;
        }

        // It can be the thread of the capture, which is about to be waited for.
        Task.Run(() =>
        {
            bool isActiveCapture;
            lock (sync)
            {
                isActiveCapture = ReferenceEquals(sender, capture);
            }

            if (isActiveCapture)
            {
                NotifyDeviceError(MapCaptureErrorCode(e.Exception));
            }
        }).Observe("wakeword-stopped");
    }

    void HandleDeviceNotification(string errorCode, string? affectedDeviceId, bool isDefaultChange)
    {
        bool shouldInterrupt;
        lock (sync)
        {
            if (capture is null)
            {
                return;
            }

            shouldInterrupt = isDefaultChange
                ? usingDefaultDevice && !string.Equals(affectedDeviceId, activeDeviceId, StringComparison.OrdinalIgnoreCase)
                : string.Equals(affectedDeviceId, activeDeviceId, StringComparison.OrdinalIgnoreCase);
        }

        if (shouldInterrupt)
        {
            NotifyDeviceError(errorCode);
        }
    }

    void TeardownCaptureLocked(bool clearBuffer)
    {
        if (capture is not null)
        {
            captureLeaving = true;
            capture.DataAvailable -= OnDataAvailable;
            capture.RecordingStopped -= OnRecordingStopped;
            try
            {
                capture.StopRecording();
            }
            catch
            {
            }

            try
            {
                capture.Dispose();
            }
            catch
            {
            }

            capture = null;
        }

        if (enumerator is not null && notificationClient is not null)
        {
            try
            {
                enumerator.UnregisterEndpointNotificationCallback(notificationClient);
            }
            catch
            {
            }
        }

        notificationClient = null;

        if (device is not null)
        {
            try
            {
                device.Dispose();
            }
            catch
            {
            }

            device = null;
        }

        if (enumerator is not null)
        {
            try
            {
                enumerator.Dispose();
            }
            catch
            {
            }

            enumerator = null;
        }

        activeDeviceId = null;
        usingDefaultDevice = false;
        consecutiveSilentSamples = 0;
        engineHasPendingSpeech = false;
        stage2VerificationInFlight = false;
        candidateTailRemaining = 0;
        if (stage2Cts is not null)
        {
            try
            {
                stage2Cts.Cancel();
            }
            catch
            {
            }

            stage2Cts.Dispose();
            stage2Cts = null;
        }

        engine.Reset();
        farFieldFrontEnd.Reset();
        speechEnhancer?.Reset();

        if (enhancerScratch is not null)
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(enhancerScratch.AsSpan()));
        }

        if (clearBuffer && preRollBuffer is not null)
        {
            preRollBuffer.ClearAndZero();
            preRollBuffer = null;
        }
    }

    void StartPowerMonitoringLocked()
    {
        if (!powerEventsSubscribed)
        {
            try
            {
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
                powerEventsSubscribed = true;
            }
            catch
            {
            }
        }

        powerPollTimer ??= new System.Threading.Timer(_ => PollPowerState(), null, PowerPollInterval, PowerPollInterval);
    }

    void StopPowerMonitoringLocked()
    {
        if (powerEventsSubscribed)
        {
            try
            {
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            }
            catch
            {
            }

            powerEventsSubscribed = false;
        }

        if (powerPollTimer is not null)
        {
            powerPollTimer.Dispose();
            powerPollTimer = null;
        }
    }

    void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e) => PollPowerState();

    /// <summary>Nobody catches what a timer throws, and Scout would close.</summary>
    void PollPowerState()
    {
        try { RefreshPowerState(); }
        catch (Exception error) { FailureLog.RecordTolerated(error, "wakeword-power"); }
    }

    WakeWordState SetStateLocked(WakeWordState nextState, string? errorCode)
    {
        state = nextState;
        lastErrorCode = errorCode;
        return nextState;
    }

    bool SafeProbeBatterySaver()
    {
        try
        {
            return batterySaverProbe();
        }
        catch
        {
            return false;
        }
    }

    static bool ProbeWindowsBatterySaver()
    {
        if (GetSystemPowerStatus(out SystemPowerStatus status))
        {
            // SystemStatusFlag bit 0 == 1 indicates Windows Battery Saver is ON.
            return (status.SystemStatusFlag & 1) != 0;
        }

        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);

    static bool IsIeeeFloat32(WaveFormat format) =>
        format.BitsPerSample == 32
        && (format.Encoding == WaveFormatEncoding.IeeeFloat
            || (format is WaveFormatExtensible ext && ext.SubFormat == IeeeFloatSubFormat));

    static bool IsPcm16(WaveFormat format) =>
        format.BitsPerSample == 16
        && (format.Encoding == WaveFormatEncoding.Pcm
            || (format is WaveFormatExtensible ext && ext.SubFormat == PcmSubFormat));

    static string MapCaptureErrorCode(Exception ex)
    {
        if (ex is InvalidOperationException ioe && !string.IsNullOrWhiteSpace(ioe.Message) && ioe.Message.StartsWith("mic_", StringComparison.Ordinal))
        {
            return ioe.Message;
        }

        if (ex is UnauthorizedAccessException)
        {
            return "mic_access_denied";
        }

        if (ex is COMException com)
        {
            return com.HResult switch
            {
                EAccessDenied => "mic_access_denied",
                ENotFound => "mic_unavailable",
                AudclntEDeviceInUse => "mic_in_use",
                AudclntEDeviceInvalidated => "mic_disconnected",
                _ => "mic_capture_error"
            };
        }

        return "mic_capture_error";
    }

    static string NormalizeTranscript(string input)
    {
        string decomposed = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        bool lastWasSpace = true;

        for (int i = 0; i < decomposed.Length; i++)
        {
            char c = decomposed[i];
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
                lastWasSpace = false;
            }
            else if (!lastWasSpace)
            {
                sb.Append(' ');
                lastWasSpace = true;
            }
        }

        return sb.ToString().Trim();
    }

    static bool IsWakeGreetingToken(string token) =>
        token is "hey" or "oye" or "ey" or "ei" or "hi" or "ay" or "oi" or "he" or "eh" or "hay" or "ok" or "okay";

    static bool IsDirectScoutToken(string token) =>
        token is "scout" or "scaut" or "skout" or "escout" or "escaut" or "scouts";

    static bool IsFuzzyScoutToken(string token)
    {
        if (IsDirectScoutToken(token))
        {
            return true;
        }

        string candidate = token.StartsWith("esc", StringComparison.Ordinal) || token.StartsWith("esk", StringComparison.Ordinal)
            ? token[1..]
            : token;

        if (candidate.Length is < 4 or > 7)
        {
            return false;
        }

        return ComputeLevenshteinDistance(candidate, "scout") <= 2;
    }

    static int ComputeLevenshteinDistance(string a, string b)
    {
        int n = a.Length;
        int m = b.Length;
        if (n == 0) return m;
        if (m == 0) return n;

        Span<int> prev = stackalloc int[m + 1];
        Span<int> curr = stackalloc int[m + 1];
        for (int j = 0; j <= m; j++)
        {
            prev[j] = j;
        }

        for (int i = 1; i <= n; i++)
        {
            curr[0] = i;
            for (int j = 1; j <= m; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(
                    Math.Min(prev[j] + 1, curr[j - 1] + 1),
                    prev[j - 1] + cost);
            }

            curr.CopyTo(prev);
        }

        return prev[m];
    }

    sealed class DeviceNotificationClient : IMMNotificationClient
    {
        readonly WakeWordListenerService owner;

        internal DeviceNotificationClient(WakeWordListenerService owner) => this.owner = owner;

        public void OnDeviceStateChanged(string deviceId, DeviceState newState)
        {
            if (newState != DeviceState.Active)
            {
                Notify("mic_disconnected", deviceId, isDefaultChange: false);
            }
        }

        public void OnDeviceAdded(string pwstrDeviceId) { }

        public void OnDeviceRemoved(string deviceId) =>
            Notify("mic_disconnected", deviceId, isDefaultChange: false);

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == DataFlow.Capture && role is Role.Communications or Role.Console)
            {
                Notify("mic_default_changed", defaultDeviceId, isDefaultChange: true);
            }
        }

        /// <summary>Off the Windows thread that calls: unregistering inside its own callback can block it.</summary>
        void Notify(string errorCode, string? deviceId, bool isDefaultChange) =>
            Task.Run(() => owner.HandleDeviceNotification(errorCode, deviceId, isDefaultChange)).Observe("wakeword-device");

        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
    }
}

/// <summary>Configures <c>IAudioClient2::SetClientProperties</c> with <c>AudioCategory_Speech</c>
/// on an uninitialized <see cref="WasapiCapture"/> so OEM laptop microphone-array beamforming and
/// hardware AGC activate automatically, falling back silently if unsupported.</summary>
internal static class WasapiSpeechCategoryHelper
{
    static readonly FieldInfo? WasapiAudioClientField =
        typeof(WasapiCapture).GetField("audioClient", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo? AudioClientInterfaceField =
        typeof(AudioClient).GetField("audioClientInterface", BindingFlags.Instance | BindingFlags.NonPublic);

    internal static bool TryConfigureSpeechCategory(WasapiCapture capture)
    {
        if (capture is null)
        {
            return false;
        }

        try
        {
            object? audioClient = WasapiAudioClientField?.GetValue(capture);
            object? rawClient = audioClient is not null ? AudioClientInterfaceField?.GetValue(audioClient) : null;
            if (rawClient is not IAudioClient2 client2)
            {
                return false;
            }

            var props = new AudioClientProperties
            {
                cbSize = (uint)Marshal.SizeOf<AudioClientProperties>(),
                bIsOffload = false,
                eCategory = AudioStreamCategory.Speech,
                Options = AudioClientStreamOptions.None
            };

            return client2.SetClientProperties(ref props) == 0;
        }
        catch
        {
            // Driver or OS does not support IAudioClient2/AudioCategory_Speech; continue with standard capture.
            return false;
        }
    }

    enum AudioStreamCategory : int
    {
        Other = 0,
        Speech = 9,
        FarFieldSpeech = 12
    }

    [Flags]
    enum AudioClientStreamOptions : int
    {
        None = 0
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AudioClientProperties
    {
        public uint cbSize;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bIsOffload;
        public AudioStreamCategory eCategory;
        public AudioClientStreamOptions Options;
    }

    [ComImport]
    [Guid("726778CD-F60A-4eda-82DE-E47610CD78AA")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient2
    {
        // IAudioClient vtable slots (12 methods)
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint pNumBufferFrames);
        [PreserveSig] int GetStreamLatency(out long phnsLatency);
        [PreserveSig] int GetCurrentPadding(out uint pNumPaddingFrames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
        [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);

        // IAudioClient2 vtable slots
        [PreserveSig] int IsOffloadCapable(AudioStreamCategory category, [MarshalAs(UnmanagedType.Bool)] out bool pbOffloadCapable);
        [PreserveSig] int SetClientProperties(ref AudioClientProperties pProperties);
        [PreserveSig] int GetBufferSizeLimits(IntPtr pFormat, [MarshalAs(UnmanagedType.Bool)] bool bEventDriven, out long phnsMinBufferDuration, out long phnsMaxBufferDuration);
    }
}
