using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;

namespace Scout;

/// <summary>Coordinates off-UI-thread microphone capture and the isolated --dictation-worker
/// child process with ProcessResourceJob limits, idle retirement, crash cooldown, and
/// revision-gated events. Never persists audio or transcripts and never executes actions.</summary>
public sealed class DictationController : IDisposable, IAsyncDisposable
{
    // whisper-large-v3-turbo on Vulkan holds about 1.6 GiB of private memory.
    const long WorkerMemoryLimitBytes = 3L * 1024 * 1024 * 1024;
    const int WorkerCpuPercent = 60;
    static readonly TimeSpan WorkerStartupTimeout = TimeSpan.FromSeconds(45); // The graphics card included, cold.
    static readonly TimeSpan TranscribeRequestTimeout = TimeSpan.FromSeconds(45);
    static readonly TimeSpan DefaultCrashCooldown = TimeSpan.FromSeconds(15);
    static readonly TimeSpan DefaultPartialInterval = TimeSpan.FromMilliseconds(300);
    const int MinPartialNewSamples = 2400;   // ~150 ms of fresh 16 kHz audio
    const int MinPartialTotalSamples = 4800; // ~300 ms minimum before first partial pass
    const int CrashCooldownThreshold = 2;

    /// <summary>The session ended well but nothing came from the microphone.</summary>
    internal const string NoAudio = "no_audio";
    /// <summary>There was sound, but no words in it.</summary>
    internal const string NoSpeech = "no_speech";

    readonly Func<DictationOptions, DictationWorkerInit?> assetResolver;
    /// <summary>Hears the finished phrase again, when its model was downloaded.</summary>
    internal CarefulHearing Careful { get; init; } = new(static () => new ModelStore(ScoutSettings.ModelsDirectory));
    readonly string workerExecutable;
    readonly Func<ProcessStartInfo, Process?> processStarter;
    readonly DictationRevisionGate gate = new();
    readonly ISpeechEnhancer? speechEnhancer;
    readonly StreamingTapSpeechEnhancer streamingTap;
    readonly IMicrophoneCapture capture;
    readonly SemaphoreSlim workerGate = new(1, 1);
    readonly object sessionSync = new();
    Task microphone = Task.CompletedTask; // Guarded by sessionSync.

    Process? workerProcess;
    ProcessResourceJob? workerJob;
    Task? stderrDrain;
    /// <summary>The engine that was told to end, until Windows has taken its memory back.</summary>
    Task leaving = Task.CompletedTask;
    Timer? idleTimer;
    DictationOptions activeOptions = new();
    CancellationTokenSource? sessionCts;
    CancellationTokenSource? partialCts;
    readonly CancellationTokenSource lifetime = new();
    volatile bool engineReady;
    volatile string? engineName;
    string? workerModel; // guarded by workerGate
    volatile IReadOnlyCollection<string> appTitles = [];
    float loudest;
    long firstVoiceAt = -1;
    /// <summary>The silence after which the phrase may be over: the larger engine begins with it, and is ahead when it was.</summary>
    const int MaybeOverMs = 400, SilenceStepMs = 100;
    /// <summary>What the live engine writes this soon after that, it heard before: a word shows once it is heard twice
    /// (<see cref="SteadyWords"/>). The larger engine has that sound already.</summary>
    const int LateWordsMs = 800;
    float roomLevel = 1f;
    long liveTextAt; // When the live words changed last, by the same clock.
    long voiceAt = -1; // When the last voice was heard, by the clock of the session.
    long soundAt = -1; // The same for anything above the room, also too low to be taken for a voice.
    (CarefulHearing.Hearing Hearing, long VoiceAt, string Words, long Began)? ahead; // Guarded by sessionSync.
    float quietest = .008f;
    volatile string liveText = string.Empty;
    bool gpuFailed; // guarded by workerGate
    readonly Stopwatch sessionClock = new();
    float[] seedPcm = []; // guarded by sessionSync
    int consecutiveCrashFailures;
    long crashCooldownUntilTick;
    bool disposed;

    /// <summary>Interval between non-blocking streaming partial transcription passes while listening
    /// (default 300 ms, clamped to 200–3000 ms).</summary>
    public TimeSpan PartialTranscribeInterval { get; set; } = DefaultPartialInterval;

    /// <summary>Enables progressive word-by-word partial transcription events while listening.</summary>
    public bool EnableStreamingPartials { get; set; } = true;

    public event Action<DictationEvent>? EventRaised;
    public event Action<float>? AudioLevelChanged;

    public DictationState State => gate.CurrentState;
    public int? WorkerProcessId => workerProcess is { HasExited: false } active ? active.Id : null;
    /// <summary>False while the speech engine is still loading: the first words take seconds to appear.</summary>
    public bool IsEngineReady => engineReady;
    /// <summary>The microphone of the latest session, as Windows names it.</summary>
    public string? MicrophoneName => capture.DeviceName;
    /// <summary>How loud the voice is now, before the corrections that make every voice alike.</summary>
    public double Decibels => capture.Decibels;
    public SpeechEnhancerMetrics? SpeechEnhancerMetrics => speechEnhancer?.GetMetrics();
    public bool IsCrashCooldownActive
    {
        get
        {
            long until = Volatile.Read(ref crashCooldownUntilTick);
            return until != 0 && Environment.TickCount64 < until;
        }
    }

    public DictationController(
        Func<DictationOptions, DictationWorkerInit?>? assetResolver = null,
        string? workerExecutable = null,
        Func<ProcessStartInfo, Process?>? processStarter = null,
        ISpeechEnhancer? speechEnhancer = null)
        : this(tap => new AudioCaptureService(tap), assetResolver, workerExecutable, processStarter, speechEnhancer)
    {
    }

    internal DictationController(
        Func<ISpeechEnhancer, IMicrophoneCapture> microphone,
        Func<DictationOptions, DictationWorkerInit?>? assetResolver = null,
        string? workerExecutable = null,
        Func<ProcessStartInfo, Process?>? processStarter = null,
        ISpeechEnhancer? speechEnhancer = null)
    {
        this.assetResolver = assetResolver ?? ResolveDefaultSpeechAssets;
        this.workerExecutable = workerExecutable
            ?? Environment.ProcessPath
            ?? Path.Combine(AppContext.BaseDirectory, "Scout.exe");
        this.processStarter = processStarter ?? Process.Start;
        this.speechEnhancer = speechEnhancer;
        this.streamingTap = new StreamingTapSpeechEnhancer(speechEnhancer);
        this.capture = microphone(streamingTap);

        capture.AudioLevelChanged += OnCaptureAudioLevelChanged;
        capture.DeviceInterrupted += OnCaptureDeviceInterrupted;
    }

    public static IReadOnlyList<CaptureDeviceInfo> EnumerateMicrophones() =>
        AudioCaptureService.EnumerateCaptureDevices();

    /// <summary>Returns true when a verified local speech runtime and Whisper model are available
    /// for <paramref name="options"/> (or a live worker is already running).</summary>
    public bool AreSpeechAssetsAvailable(DictationOptions? options = null)
    {
        if (disposed)
        {
            return false;
        }

        if (workerProcess is { HasExited: false })
        {
            return true;
        }

        try
        {
            return assetResolver(options ?? new DictationOptions()) is not null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Explicitly starts microphone capture and warms the isolated dictation worker.
    /// Safe to call from UI handlers; all audio/process work runs off the UI thread.
    /// <paramref name="precedingAudio"/> is read once the microphone is open and transcribed ahead of it, so a
    /// command spoken right after the wake phrase is not lost.</summary>
    public async Task StartListeningAsync(
        DictationOptions options,
        CancellationToken token = default,
        Func<float[]>? precedingAudio = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(disposed, this);

        Cancel();

        if (IsCrashCooldownActive)
        {
            var (coolSession, coolRev) = gate.BeginSession();
            var coolEvt = new DictationEvent(coolSession, coolRev, DictationState.Error, string.Empty, IsFinal: true, ErrorCode: "worker_cooldown");
            gate.TryAccept(coolEvt);
            EventRaised?.Invoke(coolEvt);
            return;
        }

        CancellationTokenSource localCts;
        CancellationToken sessionToken, partialToken;
        long sessionId;
        long startRev;
        lock (sessionSync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            activeOptions = options;
            (sessionId, startRev) = gate.BeginSession();
            sessionCts = localCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            partialCts = CancellationTokenSource.CreateLinkedTokenSource(sessionCts.Token);
            sessionToken = sessionCts.Token;
            partialToken = partialCts.Token;
            sessionClock.Restart();
            // Nothing of the one before.
            loudest = 0f;
            firstVoiceAt = voiceAt = soundAt = -1;
            liveTextAt = 0;
            roomLevel = 1f;
            liveText = string.Empty;
            TakeAhead()?.Hearing.Stop();
        }

        // Fail fast before opening the microphone if speech assets are missing so the user
        // receives immediate feedback instead of speaking and failing only after Stop.
        // Looking for them reads files, so the window does not wait for it.
        DictationWorkerInit? resolvedAssets;
        try
        {
            resolvedAssets = await Task.Run(() => assetResolver(options)).ConfigureAwait(false);
        }
        catch
        {
            resolvedAssets = null;
        }

        if (sessionToken.IsCancellationRequested || gate.CurrentSessionId != sessionId || !gate.IsActive)
        {
            GiveUp(localCts);
            return;
        }

        if (resolvedAssets is null && workerProcess is not { HasExited: false })
        {
            PublishError(sessionId, "speech_runtime_unavailable");
            return;
        }

        // The live engine was trained with noise: with the sound cleaned it gets twice as many words wrong.
        bool live = resolvedAssets?.WritesLive == true;
        if (live)
        {
            options = options with { IdleTimeout = LiveIdleTimeout(options) };
            lock (sessionSync)
            {
                if (ReferenceEquals(sessionCts, localCts))
                {
                    activeOptions = options;
                }
            }

        }

        EventRaised?.Invoke(new DictationEvent(sessionId, startRev, DictationState.Starting, string.Empty, IsFinal: false));

        try
        {
            await OnMicrophone(() =>
            {
                sessionToken.ThrowIfCancellationRequested();
                capture.Untreated = streamingTap.Untreated = live;
                quietest = live ? .001f : .008f;
                streamingTap.Configure(options.EffectiveMaxUtteranceSeconds * PcmAudioResampler.TargetSampleRate);
                capture.Start(options.DeviceId, options.EffectiveMaxUtteranceSeconds);
                return true;
            }).ConfigureAwait(false);

            if (sessionToken.IsCancellationRequested || !gate.TryAdvance(sessionId, DictationState.Listening, out long listenRev))
            {
                GiveUp(localCts);
                return;
            }

            if (precedingAudio is not null)
            {
                float[] preceding = precedingAudio() ?? [];
                lock (sessionSync)
                {
                    if (ReferenceEquals(sessionCts, localCts))
                    {
                        seedPcm = preceding;
                    }
                }
            }

            EventRaised?.Invoke(new DictationEvent(sessionId, listenRev, DictationState.Listening, string.Empty, IsFinal: false));

            // Pre-warm the isolated Whisper worker and run non-blocking word-by-word partial
            // transcription while the user speaks without blocking mic capture.
            _ = Task.Run(
                () => RunStreamingPartialLoopAsync(sessionId, options, partialToken, sessionToken),
                CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            GiveUp(localCts);
        }
        catch (Exception ex)
        {
            CloseMicrophone(sessionId);
            string errorCode = ex is InvalidOperationException ioe && ioe.Message.StartsWith("mic_", StringComparison.Ordinal)
                ? ioe.Message
                : "mic_start_failed";
            PublishError(sessionId, errorCode);
        }
    }

    /// <summary>Stops microphone capture, zeroes the capture ring buffer, transcribes the
    /// captured audio in the isolated worker, and publishes a revision-gated final event.</summary>
    public async Task<DictationEvent?> StopAndFinalizeAsync(CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);

        long sessionId;
        DictationOptions options;
        CancellationTokenSource? activeCts;
        CancellationTokenSource? activePartialCts;
        lock (sessionSync)
        {
            sessionId = gate.CurrentSessionId;
            options = activeOptions;
            activeCts = sessionCts;
            activePartialCts = partialCts;
            partialCts = null;
        }

        // Immediately stop scheduling any further partial passes before draining audio.
        try
        {
            activePartialCts?.Cancel();
            activePartialCts?.Dispose();
        }
        catch
        {
        }

        if (sessionId == 0 || !gate.IsActive)
        {
            streamingTap.Reset();
            return null;
        }

        float[] pcm = PrependSeed(await OnMicrophone(capture.StopAndDrain).ConfigureAwait(false), consume: true);
        streamingTap.Reset();
        try
        {
            if (token.IsCancellationRequested || (activeCts?.IsCancellationRequested ?? false))
            {
                Cancel();
                return null;
            }

            if (!PcmAudioResampler.HasSpeechActivityAnywhere(pcm, quietest))
            {
                if (!gate.TryAdvance(sessionId, DictationState.Finalized, out long emptyRev))
                {
                    return null;
                }

                var emptyEvent = new DictationEvent(sessionId, emptyRev, DictationState.Finalized, string.Empty, IsFinal: true,
                    ErrorCode: PcmAudioResampler.IsDeadSilence(pcm) ? NoAudio : NoSpeech);
                EventRaised?.Invoke(emptyEvent);
                return emptyEvent;
            }

            if (!gate.TryAdvance(sessionId, DictationState.Transcribing, out long transcribingRev))
            {
                return null;
            }

            EventRaised?.Invoke(new DictationEvent(sessionId, transcribingRev, DictationState.Transcribing, string.Empty, IsFinal: false));

            using var linkedCts = activeCts is not null
                ? CancellationTokenSource.CreateLinkedTokenSource(token, activeCts.Token)
                : CancellationTokenSource.CreateLinkedTokenSource(token);

            var finalClock = Stopwatch.StartNew();
            long stoppedAt = sessionClock.ElapsedMilliseconds;
            var begun = TakeAhead();
            bool early = begun is { } first && first.VoiceAt == Volatile.Read(ref voiceAt);
            var hearing = !capture.Untreated ? null : early ? begun!.Value.Hearing : Careful.Begin(pcm);
            string transcript = await TranscribeInWorkerAsync(options, pcm, DictationMessageKind.Transcribe, linkedCts.Token).ConfigureAwait(false);

            if (linkedCts.IsCancellationRequested)
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(transcript))
            {
                // The final pass discards what it does not take for a voice, also when the words were already in the bar.
                transcript = liveText;
            }

            transcript = Meant(transcript);
            Console.WriteLine(FormattableString.Invariant($"  oido {sessionClock.ElapsedMilliseconds} para {stoppedAt} adelantado {early} escrito «{transcript}» en vivo «{liveText}» voz {Volatile.Read(ref voiceAt)}"));
            string? answer = await Careful.AnswerAsync(hearing, linkedCts.Token).ConfigureAwait(false);
            Console.WriteLine(FormattableString.Invariant($"  oido {sessionClock.ElapsedMilliseconds} respuesta «{answer}»"));
            // Said afterwards, so low that only the live engine noticed: what was begun lacks it. Without any sound since
            // then, the words that the live engine has of more are guesses at the last one.
            if (early && answer is not null && Volatile.Read(ref soundAt) > begun!.Value.Began && stoppedAt - begun.Value.Began > LateWordsMs
                && DictationText.Letters(transcript).Length > Math.Max(DictationText.Letters(begun.Value.Words).Length, DictationText.Letters(answer).Length) + 2)
            {
                early = false;
                Console.WriteLine(FormattableString.Invariant($"  oido {sessionClock.ElapsedMilliseconds} otra vez, empezó {begun!.Value.Began}"));
                answer = await Careful.AnswerAsync(Careful.Begin(pcm), linkedCts.Token).ConfigureAwait(false);
            }

            if (answer is { } heardAgain)
            {
                transcript = SecondHearing.Choose(transcript, Meant(heardAgain), Understood);
                RecordTiming("heard-again", finalClock.ElapsedMilliseconds, Careful.Device + (early ? "-ahead" : ""));
            }
            else if (capture.Untreated)
            {
                RecordTiming("not-heard-again", finalClock.ElapsedMilliseconds, Careful.State);
            }

            if (linkedCts.IsCancellationRequested)
            {
                return null;
            }

            if (!gate.TryAdvance(sessionId, DictationState.Finalized, out long finalRev))
            {
                // Stale result after Escape/hide/new session: discard silently.
                return null;
            }

            RecordTiming(transcript.Length == 0 ? "final-empty" : "final-text", finalClock.ElapsedMilliseconds,
                FormattableString.Invariant($"{pcm.Length / (double)PcmAudioResampler.TargetSampleRate:0.0}s-level-{loudest:0.0000}-{options.NormalizedLanguage()}"));
            var finalEvent = new DictationEvent(sessionId, finalRev, DictationState.Finalized, transcript, IsFinal: true,
                ErrorCode: string.IsNullOrWhiteSpace(transcript) ? NoSpeech : null);
            EventRaised?.Invoke(finalEvent);
            return finalEvent;
        }
        catch (OperationCanceledException)
        {
            Cancel();
            return null;
        }
        catch (TimeoutException)
        {
            return PublishError(sessionId, "transcription_timeout");
        }
        catch (Exception ex)
        {
            string code = ex is InvalidOperationException ioe && !string.IsNullOrWhiteSpace(ioe.Message)
                ? ioe.Message
                : "transcription_failed";
            return PublishError(sessionId, code);
        }
        finally
        {
            if (pcm.Length > 0)
            {
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(pcm.AsSpan()));
            }
        }
    }

    (CarefulHearing.Hearing Hearing, long VoiceAt, string Words, long Began)? TakeAhead()
    {
        lock (sessionSync)
        {
            var taken = ahead;
            ahead = null;
            return taken;
        }
    }

    /// <summary>Apart from the live engine: on a slow computer each of its turns lasts, and the silence would be noticed late.</summary>
    async Task FollowSilenceAsync(long sessionId, CancellationToken token)
    {
        try
        {
            while (gate.CurrentSessionId == sessionId && gate.CurrentState == DictationState.Listening)
            {
                HearAhead(sessionId);
                await Task.Delay(SilenceStepMs, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Scout has stopped listening.
        }
    }

    bool HearingAhead
    {
        get { lock (sessionSync) { return ahead is not null; } }
    }

    /// <summary>The silence that ends a dictation is time that the larger engine can use. If the person goes on, it was for
    /// nothing and it is left.</summary>
    void HearAhead(long sessionId)
    {
        long voice = Volatile.Read(ref voiceAt);
        if (!capture.Untreated || !Careful.Ready || voice < 0)
        {
            return;
        }

        lock (sessionSync)
        {
            if (gate.CurrentSessionId != sessionId || gate.CurrentState != DictationState.Listening)
            {
                return;
            }

            if (ahead is { } begun)
            {
                if (begun.VoiceAt != voice)
                {
                    Console.WriteLine(FormattableString.Invariant($"  oido {sessionClock.ElapsedMilliseconds} deja: voz {begun.VoiceAt} a {voice}"));
                    begun.Hearing.Stop();
                    ahead = null;
                }
                else if (Volatile.Read(ref liveTextAt) - begun.Began <= LateWordsMs)
                {
                    // Words that change without another voice do not begin it again: the live engine goes on guessing at
                    // the last sound during the silence. Whether something is missing is looked at when Scout stops listening.
                    ahead = begun with { Words = liveText };
                }
            }

            if (ahead is null && liveText.Length > 0 && sessionClock.ElapsedMilliseconds - voice >= MaybeOverMs)
            {
                float[] soFar = PrependSeed(streamingTap.Snapshot(out _), consume: false);
                try
                {
                    if (Careful.Begin(soFar) is { } hearing)
                    {
                        ahead = (hearing, voice, liveText, sessionClock.ElapsedMilliseconds); Console.WriteLine(FormattableString.Invariant($"  oido {sessionClock.ElapsedMilliseconds} empieza: voz {voice} muestras {soFar.Length} «{liveText}»"));
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(soFar.AsSpan()));
                }
            }
        }
    }

    /// <summary>What was heard, with the names as they are and without what was corrected or repeated while speaking.</summary>
    string Meant(string heard) => SpokenRepair.Clean(DictationText.FixOrders(heard, appTitles), appTitles);

    bool Understood(string text)
    {
        string plain = DictationText.ForSearch(text);
        return VoiceOrders.Understood(plain, appTitles) || WidgetOrders.Parse(plain) is { Whole: true } || MusicOrder.Parse(plain)?.Page is not null
            // «Pon pausa y baja el volumen al veinte».
            || new OrderPlan(name => VoiceOrders.Understood("abre " + name, appTitles)).Parse(plain, DateTime.Now) is not null;
    }

    /// <summary>Immediately cancels active listening or transcription (Escape, hide, exit),
    /// releases the microphone, zeroes audio buffers, and invalidates pending callbacks.</summary>
    public void Cancel()
    {
        CancellationTokenSource? toCancel;
        CancellationTokenSource? toCancelPartial;
        lock (sessionSync)
        {
            toCancel = sessionCts;
            sessionCts = null;
            toCancelPartial = partialCts;
            partialCts = null;
        }

        try
        {
            toCancelPartial?.Cancel();
            toCancelPartial?.Dispose();
        }
        catch
        {
        }

        try
        {
            toCancel?.Cancel();
            toCancel?.Dispose();
        }
        catch
        {
        }

        CloseMicrophone();
        PrependSeed([], consume: true);
        loudest = 0f;
        firstVoiceAt = -1;
        voiceAt = soundAt = -1;
        TakeAhead()?.Hearing.Stop();
        liveText = string.Empty;

        DictationEvent? cancelled = gate.Cancel();
        if (cancelled is not null)
        {
            EventRaised?.Invoke(cancelled);
        }
    }

    /// <summary>Everything the microphone is asked for, one thing after another and never on the caller's thread: opening or
    /// closing it can take Windows half a second, and a window that waited for it would freeze.</summary>
    Task<T> OnMicrophone<T>(Func<T> act)
    {
        lock (sessionSync)
        {
            var turn = microphone.ContinueWith(_ => act(), CancellationToken.None, TaskContinuationOptions.DenyChildAttach, TaskScheduler.Default);
            microphone = turn;
            return turn;
        }
    }

    void CloseMicrophone() => OnMicrophone(() =>
    {
        capture.Cancel();
        streamingTap.Reset();
        return true;
    }).Observe("dictation-microphone");

    /// <summary>Closes it for this session only: when another one has begun, the microphone is already of that one.</summary>
    void CloseMicrophone(long sessionId)
    {
        lock (sessionSync)
        {
            if (gate.CurrentSessionId == sessionId)
            {
                CloseMicrophone();
            }
        }
    }

    /// <summary>A start that is no longer wanted. If <see cref="Cancel"/> ended it, everything is already closed.</summary>
    void GiveUp(CancellationTokenSource session)
    {
        lock (sessionSync)
        {
            if (!ReferenceEquals(sessionCts, session))
            {
                return;
            }
        }

        Cancel();
    }

    /// <summary>Returns seed + <paramref name="pcm"/>, zeroing the buffers it replaces.</summary>
    float[] PrependSeed(float[] pcm, bool consume)
    {
        lock (sessionSync)
        {
            if (seedPcm.Length == 0)
            {
                return pcm;
            }

            float[] joined = new float[seedPcm.Length + pcm.Length];
            seedPcm.CopyTo(joined, 0);
            pcm.CopyTo(joined, seedPcm.Length);
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(pcm.AsSpan()));
            if (consume)
            {
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(seedPcm.AsSpan()));
                seedPcm = [];
            }

            return joined;
        }
    }

    async Task RunStreamingPartialLoopAsync(
        long sessionId,
        DictationOptions options,
        CancellationToken partialToken,
        CancellationToken sessionToken)
    {
        // Always warm the worker first so StopAndFinalizeAsync is instant even if partials are skipped.
        if (await WarmWorkerAsync(options, sessionToken).ConfigureAwait(false) is { } startError)
        {
            // Said now, not after the user has spoken to an engine that is not there.
            // With Stop already pressed, the final pass tries once more and reports it.
            if (!partialToken.IsCancellationRequested && gate.CurrentState == DictationState.Listening
                && PublishError(sessionId, startError) is not null)
            {
                CloseMicrophone(sessionId);
            }

            return;
        }

        if (capture.Untreated)
        {
            // After the live engine and not at once: its words come first, and this one reads more than 2 GB from the disk.
            Careful.Prepare();
        }

        if (!EnableStreamingPartials)
        {
            return;
        }

        if (capture.Untreated)
        {
            FollowSilenceAsync(sessionId, partialToken).Observe("dictation-silence");
        }

        TimeSpan interval = TimeSpan.FromMilliseconds(
            Math.Clamp(PartialTranscribeInterval.TotalMilliseconds, 200, 3000));
        long lastSamplePosition = 0;
        long lastPass = 0; // When the live engine was last given the sound, by the clock of the session.
        int failuresInARow = 0;
        string lastEmittedText = string.Empty;

        while (!partialToken.IsCancellationRequested && !sessionToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(interval, partialToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (partialToken.IsCancellationRequested
                || sessionToken.IsCancellationRequested
                || gate.CurrentSessionId != sessionId
                || gate.CurrentState != DictationState.Listening)
            {
                break;
            }

            float[] snapshot = PrependSeed(streamingTap.Snapshot(out long currentSamplePosition), consume: false);
            try
            {
                if (lastPass - Math.Max(Volatile.Read(ref voiceAt), Volatile.Read(ref soundAt)) >= LateWordsMs && HearingAhead)
                {
                    // Only silence since then: it would go on guessing, and take the processor from the larger engine.
                    continue;
                }

                if (currentSamplePosition - lastSamplePosition < MinPartialNewSamples
                    || snapshot.Length < MinPartialTotalSamples
                    || !PcmAudioResampler.HasSpeechActivityAnywhere(snapshot, quietest))
                {
                    continue;
                }

                // Pass sessionToken (not partialToken) so StopAndFinalizeAsync never kills a warm
                // worker mid-frame; workerGate serializes the final pass cleanly right after.
                long pass = sessionClock.ElapsedMilliseconds;
                string rawTranscript = await TranscribeInWorkerAsync(options, snapshot, DictationMessageKind.TranscribePartial, sessionToken).ConfigureAwait(false);
                lastSamplePosition = currentSamplePosition;
                lastPass = pass;
                failuresInARow = 0;

                if (partialToken.IsCancellationRequested
                    || sessionToken.IsCancellationRequested
                    || gate.CurrentSessionId != sessionId
                    || gate.CurrentState != DictationState.Listening)
                {
                    break;
                }

                string cleaned = Meant((rawTranscript ?? string.Empty).Trim());
                if (string.IsNullOrEmpty(cleaned)
                    || string.Equals(cleaned, lastEmittedText, StringComparison.Ordinal))
                {
                    continue;
                }

                IReadOnlyList<string> wordSteps = ComputeProgressiveWordSteps(lastEmittedText, cleaned);
                for (int i = 0; i < wordSteps.Count; i++)
                {
                    if (partialToken.IsCancellationRequested
                        || sessionToken.IsCancellationRequested
                        || gate.CurrentSessionId != sessionId
                        || gate.CurrentState != DictationState.Listening)
                    {
                        return;
                    }

                    string stepText = wordSteps[i];
                    if (!gate.TryAdvance(sessionId, DictationState.Listening, out long partialRev))
                    {
                        return;
                    }

                    if (lastEmittedText.Length == 0)
                    {
                        RecordTiming("first-words", detail: FormattableString.Invariant($"{engineName}-voice-at-{firstVoiceAt}ms"));
                    }

                    lastEmittedText = liveText = stepText;
                    Volatile.Write(ref liveTextAt, sessionClock.ElapsedMilliseconds);
                    Console.WriteLine(FormattableString.Invariant($"  oido {sessionClock.ElapsedMilliseconds} «{stepText}»"));
                    EventRaised?.Invoke(new DictationEvent(
                        sessionId,
                        partialRev,
                        DictationState.Listening,
                        stepText,
                        IsFinal: false));
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                // One failure may be transient; the next one is said instead of listening to no one.
                if (++failuresInARow >= 2 && !partialToken.IsCancellationRequested
                    && PublishError(sessionId, ErrorCodeOf(ex, "transcription_failed")) is not null)
                {
                    CloseMicrophone(sessionId);
                    return;
                }
            }
            finally
            {
                if (snapshot.Length > 0)
                {
                    CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(snapshot.AsSpan()));
                }
            }
        }
    }

    internal static IReadOnlyList<string> ComputeProgressiveWordSteps(string previousText, string nextText)
    {
        string trimmedNext = (nextText ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmedNext))
        {
            return Array.Empty<string>();
        }

        string trimmedPrev = (previousText ?? string.Empty).Trim();
        if (string.Equals(trimmedPrev, trimmedNext, StringComparison.Ordinal))
        {
            return Array.Empty<string>();
        }

        string[] nextWords = trimmedNext.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string[] prevWords = string.IsNullOrEmpty(trimmedPrev)
            ? Array.Empty<string>()
            : trimmedPrev.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        int commonPrefix = 0;
        int minLen = Math.Min(prevWords.Length, nextWords.Length);
        while (commonPrefix < minLen
            && string.Equals(prevWords[commonPrefix], nextWords[commonPrefix], StringComparison.OrdinalIgnoreCase))
        {
            commonPrefix++;
        }

        // If Whisper revised an earlier word or shortened the text, emit the corrected transcript directly.
        if (commonPrefix < prevWords.Length || nextWords.Length <= prevWords.Length)
        {
            return [trimmedNext];
        }

        var steps = new List<string>(nextWords.Length - commonPrefix);
        for (int end = commonPrefix + 1; end <= nextWords.Length; end++)
        {
            steps.Add(string.Join(' ', nextWords, 0, end));
        }

        return steps;
    }

    /// <summary>Loads the live engine before the microphone is opened, so the first words are written as they are said. The
    /// others weigh too much to be waiting.</summary>
    public async Task WarmUpAsync(DictationOptions options)
    {
        if (disposed || IsCrashCooldownActive || gate.IsActive)
        {
            return;
        }

        await Task.Run(async () =>
        {
            DictationWorkerInit? assets;
            try { assets = assetResolver(options); }
            catch { return; }
            if (assets?.WritesLive == true && !gate.IsActive)
            {
                await WarmWorkerAsync(options with { IdleTimeout = LiveIdleTimeout(options) }, lifetime.Token, ahead: true).ConfigureAwait(false);
                Careful.PrepareAtRest();
            }
        }).ConfigureAwait(false);
    }

    /// <summary>Starts the engine ahead of the first words. Returns the error code when it cannot start.</summary>
    async Task<string?> WarmWorkerAsync(DictationOptions options, CancellationToken token, bool ahead = false)
    {
        try
        {
            await workerGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                appTitles = [.. ReadCachedAppTitles(ScoutSettings.DataDirectory), .. WebWidgetCatalog.Presets.Select(page => page.Title.Replace(" Web", ""))];
                if (workerProcess is { HasExited: false }
                    && assetResolver(gpuFailed ? options with { UseGpu = false } : options) is { } wanted && ModelOf(wanted) != workerModel)
                {
                    // Another language or another model since the last time.
                    StopWorkerLocked();
                }

                try
                {
                    await EnsureWorkerLockedAsync(options, lifetime.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (TryLeaveGpu(options, ex))
                {
                    await EnsureWorkerLockedAsync(options, lifetime.Token).ConfigureAwait(false);
                }

                ResetIdleTimer(options.EffectiveIdleTimeout);
                if (!ahead) RecordTiming("engine-ready");
                return null;
            }
            finally
            {
                workerGate.Release();
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            return null;
        }
        catch (Exception ex)
        {
            return ErrorCodeOf(ex, "worker_start_failed");
        }
    }

    /// <summary>With the graphics card failing, dictation goes on with the processor and the model that suits it
    /// until Scout is closed. Call while holding the worker gate.</summary>
    bool TryLeaveGpu(DictationOptions options, Exception error)
    {
        if (gpuFailed || !options.UseGpu || lifetime.IsCancellationRequested || error is OperationCanceledException or ObjectDisposedException)
        {
            return false;
        }

        gpuFailed = true;
        StopWorkerLocked();
        Interlocked.Exchange(ref consecutiveCrashFailures, 0);
        Volatile.Write(ref crashCooldownUntilTick, 0);
        FailureLog.Record(error, "dictation", component: "dictation", stateTransition: "gpu-to-cpu-" + ErrorCodeOf(error, "failed"));
        return true;
    }

    /// <summary>How long each step takes, by default since the microphone was opened, and with which engine. Never what was said.</summary>
    void RecordTiming(string moment, long? milliseconds = null, string? detail = null) =>
        _ = DiagnosticEventLog.Record(DiagnosticEventLog.Create("dictation", "dictation", moment, detail ?? engineName, elapsedMs: milliseconds ?? sessionClock.ElapsedMilliseconds), static () => ScoutSettings.DataDirectory);

    static string ErrorCodeOf(Exception error, string fallback) =>
        error is InvalidOperationException or TimeoutException && !string.IsNullOrWhiteSpace(error.Message) && !error.Message.Contains(' ')
            ? error.Message
            : fallback;

    /// <summary>Cancelling only drops the answer. The engine finishes the request and stays loaded: stopping it
    /// here made the next dictation pay the cold start again, about ten seconds on a GPU.</summary>
    async Task<string> TranscribeInWorkerAsync(DictationOptions options, float[] pcm16kMono, DictationMessageKind kind, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Encoded before waiting, because the caller zeroes its audio as soon as it gives up.
        byte[] requestBody = DictationFraming.EncodeTranscribe(
            kind == DictationMessageKind.TranscribePartial ? options.NormalizedLiveLanguage() : options.NormalizedFinalLanguage(), pcm16kMono);
        Task<string> exchange = ExchangeWithWorkerAsync(options, requestBody, kind, token);
        try
        {
            return await exchange.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!exchange.IsCompleted)
        {
            _ = exchange.ContinueWith(static task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            throw;
        }
    }

    async Task<string> ExchangeWithWorkerAsync(DictationOptions options, byte[] requestBody, DictationMessageKind kind, CancellationToken token)
    {
        try
        {
            await workerGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                try
                {
                    return await ExchangeLockedAsync(options, requestBody, kind, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (TryLeaveGpu(options, ex))
                {
                    return await ExchangeLockedAsync(options, requestBody, kind, token).ConfigureAwait(false);
                }
            }
            finally
            {
                workerGate.Release();
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(requestBody);
        }
    }

    async Task<string> ExchangeLockedAsync(DictationOptions options, byte[] requestBody, DictationMessageKind kind, CancellationToken token)
    {
        StopIdleTimer();
        await EnsureWorkerLockedAsync(options, lifetime.Token).ConfigureAwait(false);
        ResetIdleTimer(options.EffectiveIdleTimeout);
        token.ThrowIfCancellationRequested();
        StopIdleTimer();

        Process proc = workerProcess ?? throw new InvalidOperationException("worker_not_running");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        deadline.CancelAfter(TranscribeRequestTimeout);
        try
        {
            await DictationFraming.WriteFrameAsync(
                proc.StandardInput.BaseStream,
                kind,
                requestBody,
                DictationFraming.MaxTranscribeFrameBytes,
                deadline.Token).ConfigureAwait(false);

            var response = await DictationFraming.ReadFrameAsync(
                proc.StandardOutput.BaseStream,
                DictationFraming.MaxResponseFrameBytes,
                deadline.Token).ConfigureAwait(false);

            if (response is null)
            {
                RecordWorkerCrash();
                StopWorkerLocked();
                throw new InvalidOperationException("worker_exited");
            }

            Interlocked.Exchange(ref consecutiveCrashFailures, 0);
            ResetIdleTimer(options.EffectiveIdleTimeout);

            return response.Value.Kind switch
            {
                DictationMessageKind.Transcript => DictationFraming.DecodeTranscript(response.Value.Body),
                DictationMessageKind.Error => throw new InvalidOperationException(DictationFraming.DecodeError(response.Value.Body)),
                _ => throw new InvalidDataException("unexpected_worker_response")
            };
        }
        catch (OperationCanceledException) when (!lifetime.IsCancellationRequested)
        {
            StopWorkerLocked();
            throw new TimeoutException("transcription_timeout");
        }
        catch (OperationCanceledException)
        {
            StopWorkerLocked();
            throw;
        }
        catch (IOException)
        {
            RecordWorkerCrash();
            StopWorkerLocked();
            throw new InvalidOperationException("worker_io_failed");
        }
    }

    async Task EnsureWorkerLockedAsync(DictationOptions options, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (workerProcess is { HasExited: false })
        {
            return;
        }

        if (gpuFailed)
        {
            options = options with { UseGpu = false };
        }

        if (IsCrashCooldownActive)
        {
            throw new InvalidOperationException("worker_cooldown");
        }

        StopWorkerLocked();
        // Two at once would need twice the memory, also that of the graphics card.
        await leaving.WaitAsync(token).ConfigureAwait(false);

        DictationWorkerInit init = assetResolver(options)
            ?? throw new InvalidOperationException("speech_runtime_unavailable");

        var startInfo = new ProcessStartInfo(workerExecutable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(workerExecutable) ?? AppContext.BaseDirectory
        };
        startInfo.ArgumentList.Add("--dictation-worker");

        workerProcess = processStarter(startInfo)
            ?? throw new InvalidOperationException("worker_start_failed");

        try
        {
            workerJob = new ProcessResourceJob(WorkerMemoryLimitBytes, WorkerCpuPercent);
            workerJob.Assign(workerProcess);
            stderrDrain = DrainStreamAsync(workerProcess.StandardError);

            using var startupCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            startupCts.CancelAfter(WorkerStartupTimeout);

            byte[] initPayload = DictationFraming.EncodeInit(init);
            await DictationFraming.WriteFrameAsync(
                workerProcess.StandardInput.BaseStream,
                DictationMessageKind.Init,
                initPayload,
                DictationFraming.MaxControlFrameBytes,
                startupCts.Token).ConfigureAwait(false);

            var reply = await DictationFraming.ReadFrameAsync(
                workerProcess.StandardOutput.BaseStream,
                DictationFraming.MaxResponseFrameBytes,
                startupCts.Token).ConfigureAwait(false);

            if (reply is null)
            {
                RecordWorkerCrash();
                throw new InvalidOperationException("worker_exited_during_init");
            }

            if (reply.Value.Kind == DictationMessageKind.Error)
            {
                throw new InvalidOperationException(DictationFraming.DecodeError(reply.Value.Body));
            }

            if (reply.Value.Kind != DictationMessageKind.Ready)
            {
                throw new InvalidOperationException("worker_unexpected_init_reply");
            }

            Interlocked.Exchange(ref consecutiveCrashFailures, 0);
            engineName = $"{(reply.Value.Body.AsSpan().SequenceEqual("gpu"u8) ? "gpu" : "cpu")}-{Path.GetFileNameWithoutExtension(ModelOf(init))}";
            workerModel = ModelOf(init);
            engineReady = true;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            StopWorkerLocked();
            throw new TimeoutException("worker_startup_timeout");
        }
        catch
        {
            StopWorkerLocked();
            throw;
        }
    }

    /// <summary>It weighs a sixth of the large Whisper, so it waits longer for the next order: loading it takes two seconds.</summary>
    /// <summary>The model that writes Spanish while the person speaks, of the ones that are downloaded.</summary>
    internal static CatalogModel? LiveDictation(ModelStore store) =>
        TinyRecognizer.Built && store.Installed(ModelCatalog.SpanishDictation) ? ModelCatalog.SpanishDictation
        : store.Installed(ModelCatalog.EarlierDictation) ? ModelCatalog.EarlierDictation
        : null;

    static TimeSpan LiveIdleTimeout(DictationOptions options) =>
        options.IdleTimeout > TimeSpan.Zero ? options.IdleTimeout : TimeSpan.FromMinutes(5);

    static string ModelOf(DictationWorkerInit init) => init.Tiny?.Words.Path ?? init.Live?.Encoder.Path ?? init.ModelPath;

    void RecordWorkerCrash()
    {
        int count = Interlocked.Increment(ref consecutiveCrashFailures);
        if (count >= CrashCooldownThreshold)
        {
            Volatile.Write(ref crashCooldownUntilTick, Environment.TickCount64 + (long)DefaultCrashCooldown.TotalMilliseconds);
        }
    }

    void ResetIdleTimer(TimeSpan timeout)
    {
        StopIdleTimer();
        if (disposed)
        {
            return;
        }

        idleTimer = new Timer(_ => _ = RetireIdleWorkerAsync(), null, timeout, Timeout.InfiniteTimeSpan);
    }

    void StopIdleTimer()
    {
        Timer? existing = Interlocked.Exchange(ref idleTimer, null);
        existing?.Dispose();
    }

    async Task RetireIdleWorkerAsync()
    {
        if (disposed)
        {
            return;
        }

        if (!await workerGate.WaitAsync(0).ConfigureAwait(false))
        {
            return; // In use: whoever holds the engine sets the timer again.
        }

        try
        {
            if (gate.IsActive)
            {
                // The session may end without using the engine, and then nobody else would unload it.
                ResetIdleTimer(activeOptions.EffectiveIdleTimeout);
                return;
            }

            if (workerProcess is { HasExited: false } active)
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await DictationFraming.WriteFrameAsync(
                        active.StandardInput.BaseStream,
                        DictationMessageKind.Shutdown,
                        ReadOnlyMemory<byte>.Empty,
                        DictationFraming.MaxControlFrameBytes,
                        cts.Token).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            StopWorkerLocked();
        }
        finally
        {
            workerGate.Release();
        }
    }

    void StopWorkerLocked()
    {
        StopIdleTimer();
        engineReady = false;
        if (workerProcess is not null)
        {
            try
            {
                if (!workerProcess.HasExited)
                {
                    workerProcess.Kill(entireProcessTree: true);
                }
            }
            catch
            {
            }

            leaving = GoneAsync(workerProcess);
            workerProcess = null;
        }

        workerJob?.Dispose();
        workerJob = null;
        stderrDrain = null;
    }

    static async Task GoneAsync(Process ended)
    {
        using (ended)
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await ended.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // It is not waited for any longer: the next one starts anyway.
            }
        }
    }

    DictationEvent? PublishError(long sessionId, string errorCode)
    {
        if (!gate.TryAdvance(sessionId, DictationState.Error, out long rev))
        {
            return null;
        }

        var evt = new DictationEvent(sessionId, rev, DictationState.Error, string.Empty, IsFinal: true, ErrorCode: errorCode);
        EventRaised?.Invoke(evt);
        return evt;
    }

    void OnCaptureAudioLevelChanged(float rms)
    {
        if (gate.CurrentState == DictationState.Listening)
        {
            loudest = Math.Max(loudest, rms);
            if (firstVoiceAt < 0 && rms >= quietest)
            {
                firstVoiceAt = sessionClock.ElapsedMilliseconds;
            }

            roomLevel = Math.Min(roomLevel * 1.002f, Math.Max(rms, .0005f));
            if (rms > Math.Max(.0015f, roomLevel * 1.6f))
            {
                Volatile.Write(ref soundAt, sessionClock.ElapsedMilliseconds);
            }

            if (rms > Math.Max(.006f, roomLevel * 3f))
            {
                Volatile.Write(ref voiceAt, sessionClock.ElapsedMilliseconds);
            }

            AudioLevelChanged?.Invoke(rms);
        }
    }

    void OnCaptureDeviceInterrupted(string errorCode)
    {
        long sessionId = gate.CurrentSessionId;
        if (sessionId == 0 || !gate.IsActive)
        {
            return;
        }

        PublishError(sessionId, errorCode);
    }

    static DictationWorkerInit? ResolveDefaultSpeechAssets(DictationOptions options)
    {
        string? speechModelChoice = null;
        try
        {
            speechModelChoice = ScoutSettings.Load().SpeechModel;
        }
        catch
        {
            speechModelChoice = ModelCatalog.Automatic;
        }

        return ResolveSpeechAssets(
            options,
            appBase: AppContext.BaseDirectory,
            localAppData: Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            modelsDirectory: ScoutSettings.ModelsDirectory,
            speechModelChoice: speechModelChoice,
            dataDirectory: ScoutSettings.DataDirectory);
    }

    internal static DictationWorkerInit? ResolveSpeechAssets(
        DictationOptions options,
        string? appBase = null,
        string? localAppData = null,
        string? modelsDirectory = null,
        string? speechModelChoice = null,
        string? dataDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        string resolvedAppBase = string.IsNullOrWhiteSpace(appBase) ? AppContext.BaseDirectory : appBase;
        string resolvedLocalAppData = string.IsNullOrWhiteSpace(localAppData)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : localAppData;
        string resolvedModelsDir = string.IsNullOrWhiteSpace(modelsDirectory)
            ? ScoutSettings.ModelsDirectory
            : modelsDirectory;
        string effectiveChoice = string.IsNullOrWhiteSpace(speechModelChoice)
            ? ModelCatalog.Automatic
            : speechModelChoice;

        var manifestCandidates = new List<string>(3)
        {
            Path.Combine(resolvedAppBase, "runtime", "speech-tools.json")
        };

        if (!string.IsNullOrWhiteSpace(dataDirectory))
        {
            string dataManifest = Path.Combine(dataDirectory, "runtime", "speech-tools.json");
            if (!manifestCandidates.Exists(p => string.Equals(p, dataManifest, StringComparison.OrdinalIgnoreCase)))
            {
                manifestCandidates.Add(dataManifest);
            }
        }

        if (!string.IsNullOrWhiteSpace(resolvedLocalAppData))
        {
            string localManifest = Path.Combine(resolvedLocalAppData, "Scout", "runtime", "speech-tools.json");
            if (!manifestCandidates.Exists(p => string.Equals(p, localManifest, StringComparison.OrdinalIgnoreCase)))
            {
                manifestCandidates.Add(localManifest);
            }
        }

        var store = new ModelStore(resolvedModelsDir);

        // In Spanish the live engine writes sooner and gets more words right than Whisper. In any other language, Whisper.
        if (options.NormalizedLiveLanguage() == "es" && LiveDictation(store) is { } spanish)
        {
            SpeechModelFile File(CatalogModel model) => new(Path.GetFullPath(store.PathOf(model)), model.Sha256);
            var parts = spanish.Parts;
            var init = new DictationWorkerInit("", "", "", "", null, null, [], UseGpu: false, options.GpuDevice, Threads: 1,
                IdleTimeoutSeconds: (int)Math.Clamp(LiveIdleTimeout(options).TotalSeconds, 15, 600));
            return spanish == ModelCatalog.SpanishDictation
                ? init with { Tiny = new(File(spanish), File(parts[0])) }
                : init with { Live = new(File(spanish), File(parts[0]), File(parts[1]), File(parts[2])) };
        }

        foreach (string manifest in manifestCandidates)
        {
            if (!File.Exists(manifest))
            {
                continue;
            }

            try
            {
                var tools = RuntimeAssetPaths.ReadManifest<SpeechTools>(manifest);
                RuntimeAssetPaths.ValidateDependencies(tools.Dependencies);
                var whisperCli = RuntimeAssetPaths.Resolve(manifest, tools.Whisper);
                var bundledModel = RuntimeAssetPaths.Resolve(manifest, tools.Model);
                MediaArtifact? vad = tools.Vad is not null ? RuntimeAssetPaths.Resolve(manifest, tools.Vad) : null;

                if (!tools.Dependencies.TryGetValue("whisper.dll", out string? whisperDllSha256)
                    || string.IsNullOrWhiteSpace(whisperDllSha256))
                {
                    continue;
                }

                string? whisperDllPath = FindWhisperDll(manifest, whisperCli.Path, resolvedAppBase);
                if (string.IsNullOrWhiteSpace(whisperDllPath))
                {
                    continue;
                }

                bool canUseGpu = options.UseGpu && tools.Dependencies.ContainsKey("ggml-vulkan.dll");
                var (modelPath, modelSha256) = ResolveWhisperModel(bundledModel, effectiveChoice, canUseGpu, store);
                if (string.IsNullOrWhiteSpace(modelPath) || string.IsNullOrWhiteSpace(modelSha256))
                {
                    continue;
                }

                string? initialPrompt = string.IsNullOrWhiteSpace(options.InitialPrompt)
                    ? BuildCachedAppHotwordPrompt(dataDirectory)
                    : options.InitialPrompt.Trim();

                return new DictationWorkerInit(
                    WhisperDllPath: whisperDllPath,
                    WhisperDllSha256: whisperDllSha256,
                    ModelPath: modelPath,
                    ModelSha256: modelSha256,
                    VadModelPath: vad is { IsConfigured: true } && File.Exists(vad.Path) ? vad.Path : null,
                    VadModelSha256: vad is { IsConfigured: true } && File.Exists(vad.Path) ? vad.Sha256 : null,
                    Dependencies: new Dictionary<string, string>(tools.Dependencies, StringComparer.OrdinalIgnoreCase),
                    UseGpu: canUseGpu,
                    GpuDevice: options.GpuDevice,
                    Threads: options.EffectiveThreads,
                    IdleTimeoutSeconds: (int)Math.Clamp(options.EffectiveIdleTimeout.TotalSeconds, 15, 600),
                    InitialPrompt: initialPrompt,
                    RequireGpu: canUseGpu && ModelCatalog.FindBySha256(ModelCatalog.Speech, modelSha256)?.Hardware == ModelHardware.Gpu);
            }
            catch
            {
                // Try the next manifest location if this one is incomplete or corrupt.
            }
        }

        return null;
    }

    static string? BuildCachedAppHotwordPrompt(string? dataDirectory) =>
        ReadCachedAppTitles(dataDirectory) is { Count: > 0 } titles ? DictationHotwordPrompt.Build(titles) : null;

    static IReadOnlyCollection<string> ReadCachedAppTitles(string? dataDirectory)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            return [];
        }

        try
        {
            string cachePath = Path.Combine(dataDirectory, "apps-cache-v1.json");
            if (!File.Exists(cachePath) || (File.GetAttributes(cachePath) & FileAttributes.ReparsePoint) != 0)
            {
                return [];
            }

            var info = new FileInfo(cachePath);
            if (info.Length <= 2 || info.Length > 512 * 1024)
            {
                return [];
            }

            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(cachePath));
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array)
            {
                return [];
            }

            var titles = new List<string>(64);
            foreach (var elem in doc.RootElement.EnumerateArray())
            {
                if (elem.TryGetProperty("Title", out var titleProp) && titleProp.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    string? title = titleProp.GetString();
                    if (!string.IsNullOrWhiteSpace(title))
                    {
                        titles.Add(title);
                    }
                }
            }

            return titles;
        }
        catch
        {
            return [];
        }
    }

    static string? FindWhisperDll(string manifestPath, string whisperCliPath, string appBase)
    {
        string manifestDir = Path.GetDirectoryName(manifestPath) ?? "";
        string whisperDir = Path.GetDirectoryName(whisperCliPath) ?? "";
        string[] candidates =
        [
            Path.Combine(whisperDir, "whisper.dll"),
            Path.Combine(manifestDir, "speech", "Release", "whisper.dll"),
            Path.Combine(manifestDir, "speech", "whisper.dll"),
            Path.Combine(manifestDir, "whisper.dll"),
            Path.Combine(appBase, "runtime", "speech", "Release", "whisper.dll"),
            Path.Combine(appBase, "runtime", "speech", "whisper.dll"),
            Path.Combine(appBase, "whisper.dll")
        ];

        for (int i = 0; i < candidates.Length; i++)
        {
            if (!string.IsNullOrWhiteSpace(candidates[i]) && File.Exists(candidates[i]))
            {
                return Path.GetFullPath(candidates[i]);
            }
        }

        return null;
    }

    static (string? Path, string? Sha256) ResolveWhisperModel(
        MediaArtifact bundledModel,
        string speechModelChoice,
        bool canUseGpu,
        ModelStore store)
    {
        bool bundledExists = bundledModel.IsConfigured && File.Exists(bundledModel.Path);

        bool Available(CatalogModel model) =>
            model.Bundled
                ? bundledExists && string.Equals(model.Sha256, bundledModel.Sha256, StringComparison.OrdinalIgnoreCase)
                : store.Installed(model);

        CatalogModel? chosen = ModelCatalog.Choose(ModelCatalog.Speech, speechModelChoice, canUseGpu, Available);
        if (chosen is not null)
        {
            if (!chosen.Bundled)
            {
                string storePath = store.PathOf(chosen);
                if (File.Exists(storePath))
                {
                    return (Path.GetFullPath(storePath), chosen.Sha256);
                }
            }
            else if (bundledExists)
            {
                return (Path.GetFullPath(bundledModel.Path), bundledModel.Sha256);
            }
        }

        if (bundledExists)
        {
            return (Path.GetFullPath(bundledModel.Path), bundledModel.Sha256);
        }

        foreach (CatalogModel model in ModelCatalog.All)
        {
            if (model.Kind == ModelCatalog.Speech && store.Installed(model))
            {
                string storePath = store.PathOf(model);
                if (File.Exists(storePath))
                {
                    return (Path.GetFullPath(storePath), model.Sha256);
                }
            }
        }

        return (null, null);
    }

    static async Task DrainStreamAsync(StreamReader reader)
    {
        char[] buffer = new char[1024];
        try
        {
            while (await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false) > 0)
            {
                // Discard without logging to avoid any accidental leak.
            }
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        Cancel();
        lifetime.Cancel();
        capture.AudioLevelChanged -= OnCaptureAudioLevelChanged;
        capture.DeviceInterrupted -= OnCaptureDeviceInterrupted;
        capture.Dispose();
        streamingTap.Dispose();
        Careful.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));

        workerGate.Wait();
        try
        {
            StopWorkerLocked();
        }
        finally
        {
            workerGate.Release();
            workerGate.Dispose();
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>Transparent <see cref="ISpeechEnhancer"/> decorator that forwards enhancement to
    /// any caller-supplied enhancer while tapping 16 kHz mono audio into a bounded ring buffer for
    /// non-blocking streaming partial transcription. Zeroes all buffered audio on Reset/Dispose.</summary>
    sealed class StreamingTapSpeechEnhancer : ISpeechEnhancer
    {
        readonly object tapSync = new();
        readonly ISpeechEnhancer? inner;
        BoundedPcmRingBuffer? tapBuffer;
        long totalSamplesWritten;

        internal StreamingTapSpeechEnhancer(ISpeechEnhancer? inner)
        {
            this.inner = inner;
        }

        /// <summary>Only keep the sound, without passing it through the cleaner.</summary>
        internal bool Untreated { get; set; }

        public string EnhancerId => inner?.EnhancerId ?? "dictation-streaming-tap";
        public bool IsActive => true;

        internal void Configure(int capacitySamples)
        {
            int bounded = Math.Clamp(capacitySamples, PcmAudioResampler.TargetSampleRate, 120 * PcmAudioResampler.TargetSampleRate);
            lock (tapSync)
            {
                tapBuffer?.ClearAndZero();
                tapBuffer = new BoundedPcmRingBuffer(bounded);
                Interlocked.Exchange(ref totalSamplesWritten, 0);
            }
        }

        internal float[] Snapshot(out long samplePosition)
        {
            lock (tapSync)
            {
                samplePosition = Interlocked.Read(ref totalSamplesWritten);
                return tapBuffer?.Snapshot() ?? [];
            }
        }

        public int ProcessInPlace(Span<float> pcm16kMono)
        {
            int processed = !Untreated && inner is { IsActive: true }
                ? inner.ProcessInPlace(pcm16kMono)
                : pcm16kMono.Length;

            if (!pcm16kMono.IsEmpty)
            {
                lock (tapSync)
                {
                    tapBuffer?.Write(pcm16kMono);
                }

                Interlocked.Add(ref totalSamplesWritten, pcm16kMono.Length);
            }

            return processed;
        }

        public void Reset()
        {
            lock (tapSync)
            {
                tapBuffer?.ClearAndZero();
                Interlocked.Exchange(ref totalSamplesWritten, 0);
            }

            inner?.Reset();
        }

        public SpeechEnhancerMetrics GetMetrics() =>
            inner?.GetMetrics() ?? new SpeechEnhancerMetrics("none", IsActive: false, BypassedByRtf: false, 0, 0, 0, 0d, 0d, 0d, 0f);

        public void Dispose()
        {
            lock (tapSync)
            {
                tapBuffer?.ClearAndZero();
                tapBuffer = null;
                Interlocked.Exchange(ref totalSamplesWritten, 0);
            }
        }
    }
}
