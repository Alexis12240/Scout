using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Scout.Core;

namespace Scout.Glass;

/// <summary>Liquid Glass Voice Enrollment Studio (<c>MaxWidth="640"</c>, <c>CornerRadius="22"</c>)
/// hosted inside <c>MainWindow</c>'s <c>InternalPageHost</c> for 3-step multi-tone "Hey Scout"
/// enrollment with a 60 FPS 9-bar reactive waveform, Voiceprint Memory confidence meter, and
/// live word-by-word transcript preview. Never persists raw audio.</summary>
public partial class VoiceEnrollmentView : UserControl
{
    const double MaxCaptureSeconds = 3.6;
    const float ZeroSignalPeakThreshold = 0.0008f;
    const float ZeroSignalRmsThreshold = 0.00025f;
    const double ZeroSignalWarningSeconds = 1.6;
    static readonly Geometry StopSymbolGeometry = Geometry.Parse("M6,6 H18 V18 H6 Z");

    static readonly double[] BarWeights = [0.42, 0.62, 0.80, 0.94, 1.00, 0.94, 0.80, 0.62, 0.42];
    static readonly double[] BarBaseIdle = [0.14, 0.20, 0.28, 0.36, 0.42, 0.36, 0.28, 0.20, 0.14];
    static readonly double[] BarFreqHz = [2.3, 3.1, 3.9, 4.7, 5.3, 4.5, 3.7, 2.9, 2.1];
    static readonly double[] BarPhaseOffset = [0.0, 0.7, 1.4, 2.2, 3.0, 3.8, 4.6, 5.3, 6.0];

    readonly DispatcherTimer autoStopTimer;
    readonly DispatcherTimer frameTimer;
    readonly Stopwatch frameClock = Stopwatch.StartNew();
    readonly double[] barLevels = new double[9];
    readonly ScaleTransform[] waveScales;

    VoiceProfileEnrollmentSession session = new();
    AudioCaptureService? captureService;
    ISpeechEnhancer? captureEnhancer;
    CancellationTokenSource? liveTranscribeCts;
    IDisposable? reliefAttachment;
    IDisposable? shineAttachment;

    string phrase = "hey scout";
    string? microphoneDeviceId;
    bool speechEnhancerEnabled = true;
    bool isLiveTranscriptionAvailable;
    bool isRecording;
    double targetAudioLevel;
    double displayedLevel;
    double displayedMemoryProgress;
    float peakRmsDuringCapture;
    DateTimeOffset captureStartedUtc;
    bool zeroSignalWarningShown;
    string currentTranscript = string.Empty;

    /// <summary>Raised when the user completes 3 valid multi-tone samples and clicks Save.</summary>
    public event Action<VoiceWakeProfile>? EnrollmentCompleted;

    /// <summary>Raised when the user cancels or closes the voice studio.</summary>
    public event Action? Cancelled;

    /// <summary>Optional callback invoked whenever live transcript text updates.</summary>
    public Action<string>? LiveTranscriptCallback { get; set; }

    /// <summary>Optional async transcriber invoked with captured 16 kHz mono PCM to populate
    /// the live transcript preview strip when local Whisper assets are installed.</summary>
    public Func<float[], CancellationToken, Task<string?>>? LiveTranscriber { get; set; }

    /// <summary>Indicates whether local speech transcription is available (updates placeholder copy).</summary>
    public bool IsLiveTranscriptionAvailable
    {
        get => isLiveTranscriptionAvailable;
        set
        {
            isLiveTranscriptionAvailable = value;
            UpdateTranscriptPlaceholder();
        }
    }

    /// <summary>Wake phrase to enroll (defaults to <c>"hey scout"</c>).</summary>
    public string Phrase
    {
        get => phrase;
        set
        {
            phrase = string.IsNullOrWhiteSpace(value) ? "hey scout" : value.Trim().ToLowerInvariant();
            UpdatePromptCopy();
        }
    }

    /// <summary>Optional WASAPI capture device ID; null uses the system default microphone.</summary>
    public string? MicrophoneDeviceId
    {
        get => microphoneDeviceId;
        set
        {
            microphoneDeviceId = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            RefreshMicrophonePill();
        }
    }

    /// <summary>When true, applies real-time speech enhancement during enrollment so enrolled
    /// acoustic templates match live wake-word audio.</summary>
    public bool SpeechEnhancerEnabled
    {
        get => speechEnhancerEnabled;
        set => speechEnhancerEnabled = value;
    }

    public VoiceEnrollmentView()
    {
        InitializeComponent();

        waveScales =
        [
            WaveScale0, WaveScale1, WaveScale2, WaveScale3, WaveScale4,
            WaveScale5, WaveScale6, WaveScale7, WaveScale8
        ];

        for (int i = 0; i < barLevels.Length; i++)
            barLevels[i] = BarBaseIdle[i];

        autoStopTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(MaxCaptureSeconds)
        };
        autoStopTimer.Tick += OnAutoStopTick;

        // 60 FPS smooth render loop for the 9-bar reactive waveform, pulse rings, and memory bar.
        frameTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        frameTimer.Tick += OnFrameTick;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ThemePalette.Changed += OnThemeChanged;

        ApplyLocalizedCopy();
        RefreshMicrophonePill();
        UpdateUiState();
    }

    /// <summary>Updates the live word-by-word transcript preview strip inside the voice studio.
    /// Thread-safe: marshals onto the UI dispatcher if called from a background thread.</summary>
    public void SetLiveTranscript(string? text)
    {
        if (Dispatcher.HasShutdownStarted)
            return;

        string normalized = string.IsNullOrWhiteSpace(text) ? string.Empty : text.Trim();
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => SetLiveTranscript(normalized)));
            return;
        }

        currentTranscript = normalized;
        if (string.IsNullOrEmpty(normalized))
        {
            UpdateTranscriptPlaceholder();
            return;
        }

        LiveTranscriptText.Text = normalized;
        LiveTranscriptText.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        LiveTranscriptCallback?.Invoke(normalized);
    }

    /// <summary>Resets the enrollment session and optionally updates phrase, microphone device, and enhancer mode.</summary>
    public void ResetSession(string? newPhrase = null, string? deviceId = null, bool? speechEnhancer = null)
    {
        StopCapture(discard: true);
        CancelLiveTranscribe();
        if (newPhrase is not null)
            phrase = string.IsNullOrWhiteSpace(newPhrase) ? "hey scout" : newPhrase.Trim().ToLowerInvariant();
        if (deviceId is not null)
            microphoneDeviceId = string.IsNullOrWhiteSpace(deviceId) ? null : deviceId.Trim();
        if (speechEnhancer.HasValue)
            speechEnhancerEnabled = speechEnhancer.Value;

        session = new VoiceProfileEnrollmentSession(phrase);
        targetAudioLevel = 0.0;
        displayedLevel = 0.0;
        currentTranscript = string.Empty;
        zeroSignalWarningShown = false;

        ApplyLocalizedCopy();
        RefreshMicrophonePill();
        UpdateTranscriptPlaceholder();
        ApplyAudioVisuals(0.0, 0.0);
        UpdatePromptCopy();
        UpdateUiState();
    }

    /// <summary>Syncs the embedded <see cref="MascotView"/> with the active Scout brand color.</summary>
    public void SetMascotColor(string brandColor)
    {
        if (!string.IsNullOrWhiteSpace(brandColor))
            Mascot.SetColor(brandColor);
    }

    /// <summary>Refreshes Liquid Glass chrome brushes after a theme or High Contrast change.</summary>
    public void RefreshTheme()
    {
        CardBackdrop.Background = LiquidBrushes.CreatePanelTint();
        CardBackdrop.BorderBrush = LiquidBrushes.CreateGlassBorder();
        CardPolish.Background = LiquidBrushes.CreatePolish();
        UpdateStepCards();
        RefreshMicrophonePill();
    }

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyLocalizedCopy();
        RefreshTheme();
        if (CardRelief.Visibility == Visibility.Visible)
            reliefAttachment ??= LiquidRelief.Attach(CardRelief, cornerRadius: 16.0, opacity: 0.72);
        if (CardShine.Visibility == Visibility.Visible)
            shineAttachment ??= LiquidBrushes.AttachCursorShine(CardRoot, CardShine);
        UpdatePromptCopy();
        UpdateUiState();
        if (!frameTimer.IsEnabled)
            frameTimer.Start();
    }

    void OnUnloaded(object sender, RoutedEventArgs e)
    {
        StopCapture(discard: true);
        CancelLiveTranscribe();
        frameTimer.Stop();
        reliefAttachment?.Dispose();
        reliefAttachment = null;
        shineAttachment?.Dispose();
        shineAttachment = null;
        ThemePalette.Changed -= OnThemeChanged;
    }

    void OnThemeChanged()
    {
        if (Dispatcher.HasShutdownStarted)
            return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RefreshTheme));
    }

    void ApplyLocalizedCopy()
    {
        TitleText.Text = UiText.Get(UiStrings.VoiceEnrollmentTitle);
        SubtitleText.Text = UiText.Get(UiStrings.VoiceStudioSubtitle);
        MemoryLabelText.Text = UiText.Get(UiStrings.VoiceStudioMemoryLabel);

        Step1ToneText.Text = UiText.Get(UiStrings.VoiceStudioStep1Tone);
        Step1PromptText.Text = GetStepPrompt(0);
        Step2ToneText.Text = UiText.Get(UiStrings.VoiceStudioStep2Tone);
        Step2PromptText.Text = GetStepPrompt(1);
        Step3ToneText.Text = UiText.Get(UiStrings.VoiceStudioStep3Tone);
        Step3PromptText.Text = GetStepPrompt(2);

        CancelButton.Content = UiText.Get(UiStrings.Cancel);
        RetryButton.Content = UiText.Get(UiStrings.VoiceStudioRetry);
        SaveButton.Content = UiText.Get(UiStrings.VoiceStudioSave);
        UpdateTranscriptPlaceholder();
    }

    void UpdateTranscriptPlaceholder()
    {
        if (!string.IsNullOrEmpty(currentTranscript))
            return;

        LiveTranscriptText.Text = isLiveTranscriptionAvailable || LiveTranscriber is not null
            ? UiText.Get(UiStrings.VoiceStudioTranscriptPlaceholder)
            : UiText.Get(UiStrings.VoiceStudioTranscriptOffline);
        LiveTranscriptText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
    }

    void RefreshMicrophonePill()
    {
        if (zeroSignalWarningShown && isRecording)
        {
            MicStatusText.Text = UiText.Get(UiStrings.VoiceStudioMicNoSignal);
            MicStatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
            MicPillIcon.Fill = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
            return;
        }

        string resolvedName = ResolveMicrophoneDisplayName(microphoneDeviceId);
        MicStatusText.Text = resolvedName;
        if (isRecording)
        {
            MicStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Accent");
            MicPillIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Accent");
        }
        else
        {
            MicStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Muted");
            MicPillIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Muted");
        }
    }

    static string ResolveMicrophoneDisplayName(string? deviceId)
    {
        try
        {
            IReadOnlyList<CaptureDeviceInfo> devices = AudioCaptureService.EnumerateCaptureDevices();
            if (!string.IsNullOrWhiteSpace(deviceId))
            {
                for (int i = 0; i < devices.Count; i++)
                {
                    if (string.Equals(devices[i].Id, deviceId, StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(devices[i].FriendlyName))
                    {
                        return devices[i].FriendlyName;
                    }
                }
            }

            for (int i = 0; i < devices.Count; i++)
            {
                if (devices[i].IsDefault && !string.IsNullOrWhiteSpace(devices[i].FriendlyName))
                    return devices[i].FriendlyName;
            }
        }
        catch
        {
            // Fall back cleanly to localized default label.
        }

        return UiText.Get(UiStrings.SettingsMicrophoneDefault);
    }

    string GetStepTone(int stepIndex) => stepIndex switch
    {
        0 => UiText.Get(UiStrings.VoiceStudioStep1Tone),
        1 => UiText.Get(UiStrings.VoiceStudioStep2Tone),
        _ => UiText.Get(UiStrings.VoiceStudioStep3Tone)
    };

    string GetStepPrompt(int stepIndex)
    {
        bool customPhrase = !string.Equals(phrase.Trim(), "hey scout", StringComparison.OrdinalIgnoreCase);
        if (customPhrase)
            return $"«{FormatDisplayPhrase(phrase)}»";

        return stepIndex switch
        {
            0 => UiText.Get(UiStrings.VoiceStudioStep1Prompt),
            1 => UiText.Get(UiStrings.VoiceStudioStep2Prompt),
            _ => UiText.Get(UiStrings.VoiceStudioStep3Prompt)
        };
    }

    void UpdatePromptCopy()
    {
        Step1PromptText.Text = GetStepPrompt(0);
        Step2PromptText.Text = GetStepPrompt(1);
        Step3PromptText.Text = GetStepPrompt(2);

        if (!isRecording && !session.IsReady)
        {
            int step = Math.Clamp(session.SampleCount, 0, VoiceWakeProfile.RequiredSamples - 1);
            StatusText.Text = UiText.Get(UiStrings.VoiceStudioPromptReady, step + 1, GetStepPrompt(step), GetStepTone(step));
        }
    }

    void OnRecordClick(object sender, RoutedEventArgs e)
    {
        if (isRecording)
            FinishCurrentCapture();
        else
            StartCurrentCapture();
    }

    void OnRetryClick(object sender, RoutedEventArgs e)
    {
        ResetSession();
        Mascot.Greet();
    }

    void OnSaveClick(object sender, RoutedEventArgs e)
    {
        StopCapture(discard: true);
        if (!session.IsReady)
            return;

        try
        {
            VoiceWakeProfile profile = session.BuildProfile(DateTimeOffset.UtcNow);
            Mascot.Launch();
            EnrollmentCompleted?.Invoke(profile);
        }
        catch (Exception ex)
        {
            StatusText.Text = UiText.Get(UiStrings.VoiceErrorGeneric, ex.Message);
        }
    }

    void OnCancelClick(object sender, RoutedEventArgs e)
    {
        StopCapture(discard: true);
        CancelLiveTranscribe();
        Cancelled?.Invoke();
    }

    void StartCurrentCapture()
    {
        if (session.IsReady)
            return;

        StopCapture(discard: true);
        CancelLiveTranscribe();
        currentTranscript = string.Empty;
        UpdateTranscriptPlaceholder();

        ISpeechEnhancer? enhancer = speechEnhancerEnabled
            ? new FastDpdfNetEnhancer(new SpeechEnhancerOptions(Enabled: true))
            : null;
        var svc = new AudioCaptureService(enhancer);
        svc.AudioLevelChanged += OnAudioLevelChanged;
        svc.DeviceInterrupted += OnDeviceInterrupted;

        try
        {
            svc.Start(microphoneDeviceId, maxUtteranceSeconds: 5);
            captureEnhancer = enhancer;
            captureService = svc;
            isRecording = true;
            targetAudioLevel = 0.0;
            peakRmsDuringCapture = 0f;
            captureStartedUtc = DateTimeOffset.UtcNow;
            zeroSignalWarningShown = false;
            autoStopTimer.Start();
            if (!frameTimer.IsEnabled)
                frameTimer.Start();

            int step = Math.Clamp(session.SampleCount, 0, VoiceWakeProfile.RequiredSamples - 1);
            StatusText.Text = UiText.Get(UiStrings.VoiceStudioListening, GetStepPrompt(step), GetStepTone(step));
            Mascot.Typing(true);
            RefreshMicrophonePill();
            UpdateUiState();
        }
        catch (Exception ex)
        {
            svc.AudioLevelChanged -= OnAudioLevelChanged;
            svc.DeviceInterrupted -= OnDeviceInterrupted;
            svc.Dispose();
            enhancer?.Dispose();
            isRecording = false;
            StatusText.Text = MapCaptureError(ex.Message);
            RefreshMicrophonePill();
            UpdateUiState();
        }
    }

    void OnAutoStopTick(object? sender, EventArgs e)
    {
        autoStopTimer.Stop();
        if (isRecording)
            FinishCurrentCapture();
    }

    void FinishCurrentCapture()
    {
        autoStopTimer.Stop();
        if (!isRecording)
            return;

        isRecording = false;
        targetAudioLevel = 0.0;
        float[] pcm = [];
        if (captureService is not null)
        {
            captureService.AudioLevelChanged -= OnAudioLevelChanged;
            captureService.DeviceInterrupted -= OnDeviceInterrupted;
            try
            {
                pcm = captureService.StopAndDrain();
            }
            finally
            {
                captureService.Dispose();
                captureService = null;
                captureEnhancer?.Dispose();
                captureEnhancer = null;
            }
        }

        Mascot.Typing(false);

        bool accepted;
        string? rejectionReason;
        float[]? transcriberCopy = null;
        try
        {
            if (pcm.Length == 0 || ComputePeakAbs(pcm) < ZeroSignalPeakThreshold)
            {
                accepted = false;
                rejectionReason = "zero_mic_signal";
            }
            else
            {
                accepted = session.TryAddSample(pcm, DateTimeOffset.UtcNow, out rejectionReason);
                if (LiveTranscriber is not null && pcm.Length > 0)
                {
                    transcriberCopy = new float[pcm.Length];
                    Array.Copy(pcm, transcriberCopy, pcm.Length);
                }
            }
        }
        finally
        {
            // Zero raw PCM immediately; never retain or persist raw audio.
            if (pcm.Length > 0)
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(pcm.AsSpan()));
        }

        if (transcriberCopy is not null)
            _ = RunLiveTranscriberAsync(transcriberCopy);

        if (accepted)
        {
            Mascot.Selection();
            if (session.IsReady)
            {
                StatusText.Text = UiText.Get(UiStrings.VoiceStudioAllCaptured);
            }
            else
            {
                int nextStep = Math.Clamp(session.SampleCount, 0, VoiceWakeProfile.RequiredSamples - 1);
                StatusText.Text = UiText.Get(
                    UiStrings.VoiceStudioSampleCaptured,
                    session.SampleCount,
                    $"{GetStepTone(nextStep)}: {GetStepPrompt(nextStep)}");
            }
        }
        else
        {
            StatusText.Text = MapRejectionReason(rejectionReason);
        }

        zeroSignalWarningShown = false;
        RefreshMicrophonePill();
        UpdateUiState();
    }

    async Task RunLiveTranscriberAsync(float[] pcmCopy)
    {
        var transcriber = LiveTranscriber;
        if (transcriber is null)
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(pcmCopy.AsSpan()));
            return;
        }

        CancelLiveTranscribe();
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3.0));
        liveTranscribeCts = cts;
        try
        {
            string? text = await transcriber(pcmCopy, cts.Token).ConfigureAwait(false);
            if (!cts.IsCancellationRequested && !string.IsNullOrWhiteSpace(text))
                SetLiveTranscript(text);
        }
        catch
        {
            // Graceful fallback: keep waveform & guided prompt uninterrupted if offline or busy.
        }
        finally
        {
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(pcmCopy.AsSpan()));
            if (ReferenceEquals(liveTranscribeCts, cts))
                liveTranscribeCts = null;
            cts.Dispose();
        }
    }

    void CancelLiveTranscribe()
    {
        var cts = Interlocked.Exchange(ref liveTranscribeCts, null);
        if (cts is null)
            return;
        try { cts.Cancel(); } catch { }
        try { cts.Dispose(); } catch { }
    }

    void StopCapture(bool discard)
    {
        autoStopTimer.Stop();
        isRecording = false;
        targetAudioLevel = 0.0;
        if (captureService is null)
            return;

        captureService.AudioLevelChanged -= OnAudioLevelChanged;
        captureService.DeviceInterrupted -= OnDeviceInterrupted;
        try
        {
            if (discard)
                captureService.Cancel();
        }
        finally
        {
            captureService.Dispose();
            captureService = null;
            captureEnhancer?.Dispose();
            captureEnhancer = null;
        }
    }

    void OnAudioLevelChanged(float rms)
    {
        if (Dispatcher.HasShutdownStarted)
            return;

        double normalized = ComputeMeterLevel(rms);
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            if (!isRecording)
                return;
            if (rms > peakRmsDuringCapture)
                peakRmsDuringCapture = rms;
            targetAudioLevel = normalized;
            if (!frameTimer.IsEnabled)
                frameTimer.Start();
        }));
    }

    void OnDeviceInterrupted(string errorCode)
    {
        if (Dispatcher.HasShutdownStarted)
            return;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            StopCapture(discard: true);
            StatusText.Text = MapCaptureError(errorCode);
            RefreshMicrophonePill();
            UpdateUiState();
        }));
    }

    void OnFrameTick(object? sender, EventArgs e)
    {
        if (isRecording && !zeroSignalWarningShown
            && (DateTimeOffset.UtcNow - captureStartedUtc).TotalSeconds >= ZeroSignalWarningSeconds
            && peakRmsDuringCapture < ZeroSignalRmsThreshold)
        {
            zeroSignalWarningShown = true;
            StatusText.Text = UiText.Get(UiStrings.VoiceStudioZeroSignalWarning);
            RefreshMicrophonePill();
        }

        // Smooth attack / release envelope for the primary RMS level.
        if (isRecording)
        {
            displayedLevel = targetAudioLevel > displayedLevel
                ? displayedLevel + ((targetAudioLevel - displayedLevel) * 0.42)
                : Math.Max(displayedLevel * 0.88, targetAudioLevel);
            targetAudioLevel *= 0.90;
        }
        else
        {
            displayedLevel *= 0.82;
            if (displayedLevel < 0.005)
                displayedLevel = 0.0;
        }

        // Smoothly interpolate Voiceprint Memory confidence bar (0 -> 33% -> 67% -> 100%).
        double targetMemory = Math.Clamp((double)session.SampleCount / VoiceWakeProfile.RequiredSamples, 0.0, 1.0);
        if (Math.Abs(targetMemory - displayedMemoryProgress) > 0.002)
            displayedMemoryProgress += (targetMemory - displayedMemoryProgress) * 0.22;
        else
            displayedMemoryProgress = targetMemory;
        MemoryProgressScale.ScaleX = LiquidSpring.Sat(displayedMemoryProgress);

        ApplyAudioVisuals(displayedLevel, frameClock.Elapsed.TotalSeconds);
    }

    void ApplyAudioVisuals(double level, double elapsedSeconds)
    {
        double clamped = LiquidSpring.Sat(level);

        if (!LiquidSpring.MotionEnabled)
        {
            InnerRingScale.ScaleX = InnerRingScale.ScaleY = 1.0;
            OuterRingScale.ScaleX = OuterRingScale.ScaleY = 1.0;
            OuterPulseRing.Opacity = isRecording ? 0.48 : 0.20;
            for (int i = 0; i < waveScales.Length; i++)
                waveScales[i].ScaleY = Math.Clamp(BarBaseIdle[i] + clamped * 0.65 * BarWeights[i], 0.12, 1.0);
            return;
        }

        // Concentric pulse rings around mascot
        double idleBreath = isRecording ? Math.Sin(elapsedSeconds * 4.2) * 0.03 : Math.Sin(elapsedSeconds * 1.6) * 0.015;
        double inner = 1.0 + clamped * 0.14 + idleBreath;
        double outer = 1.0 + clamped * 0.25 + (isRecording ? 0.05 : 0.0) + idleBreath * 1.4;
        InnerRingScale.ScaleX = InnerRingScale.ScaleY = inner;
        OuterRingScale.ScaleX = OuterRingScale.ScaleY = outer;
        OuterPulseRing.Opacity = (isRecording ? 0.34 : 0.18) + clamped * 0.56;

        // 9-bar harmonic reactive waveform at 60 FPS
        for (int i = 0; i < waveScales.Length; i++)
        {
            double targetBar;
            if (isRecording)
            {
                double wave1 = 0.5 + 0.5 * Math.Sin((elapsedSeconds * BarFreqHz[i] * 2.0 * Math.PI) + BarPhaseOffset[i]);
                double wave2 = 0.5 + 0.5 * Math.Sin((elapsedSeconds * (BarFreqHz[i] * 0.63) * 2.0 * Math.PI) - BarPhaseOffset[i] * 0.5);
                double harmonic = (wave1 * 0.65) + (wave2 * 0.35);
                // Even quiet speech (clamped ~0.18..0.35) drives clearly visible organic movement.
                double activeBoost = (0.14 + clamped * 0.86) * BarWeights[i] * (0.45 + 0.55 * harmonic);
                targetBar = Math.Clamp(BarBaseIdle[i] * 0.85 + activeBoost, 0.14, 1.0);
            }
            else
            {
                double idleWave = 0.04 * Math.Sin((elapsedSeconds * 1.8) + BarPhaseOffset[i] * 0.6);
                targetBar = Math.Clamp(BarBaseIdle[i] + idleWave, 0.12, 0.55);
            }

            barLevels[i] += (targetBar - barLevels[i]) * (targetBar > barLevels[i] ? 0.45 : 0.24);
            waveScales[i].ScaleY = barLevels[i];
        }
    }

    void UpdateUiState()
    {
        UpdateStepCards();

        int pct = (int)Math.Round(Math.Clamp((double)session.SampleCount / VoiceWakeProfile.RequiredSamples, 0.0, 1.0) * 100.0);
        MemoryPercentText.Text = $"{pct} %";

        RecordButton.IsEnabled = !session.IsReady || isRecording;
        RecordButtonLabel.Text = isRecording ? UiText.Get(UiStrings.VoiceStudioStop) : UiText.Get(UiStrings.VoiceStudioRecord);
        if (isRecording)
            RecordIconPath.Data = StopSymbolGeometry;
        else
            RecordIconPath.SetResourceReference(System.Windows.Shapes.Path.DataProperty, "MicMaterialIcon");

        RetryButton.IsEnabled = !isRecording && session.SampleCount > 0;
        SaveButton.IsEnabled = !isRecording && session.IsReady;
        // The accent travels with the step: the microphone while there are samples left to record, then Save.
        RecordButton.SetResourceReference(StyleProperty, SaveButton.IsEnabled ? "LargeButton" : "LargePrimaryButton");
    }

    void UpdateStepCards()
    {
        int count = session.SampleCount;
        Border[] cards = [StepCard1, StepCard2, StepCard3];
        Border[] badges = [StepBadge1, StepBadge2, StepBadge3];
        TextBlock[] badgeTexts = [StepBadge1Text, StepBadge2Text, StepBadge3Text];
        TextBlock[] toneTexts = [Step1ToneText, Step2ToneText, Step3ToneText];
        TextBlock[] promptTexts = [Step1PromptText, Step2PromptText, Step3PromptText];

        for (int i = 0; i < cards.Length; i++)
        {
            bool completed = i < count;
            bool active = i == count && !session.IsReady;

            if (completed)
            {
                cards[i].Background = Brushes.Transparent;
                badges[i].SetResourceReference(Border.BackgroundProperty, "Accent");
                badges[i].SetResourceReference(Border.BorderBrushProperty, "Accent");
                badgeTexts[i].Text = "✓";
                badgeTexts[i].SetResourceReference(TextBlock.ForegroundProperty, "AccentInk");
                toneTexts[i].SetResourceReference(TextBlock.ForegroundProperty, "Ink");
                promptTexts[i].SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            }
            else if (active)
            {
                cards[i].SetResourceReference(Border.BackgroundProperty, "AccentSoft");
                badges[i].Background = Brushes.Transparent;
                badges[i].SetResourceReference(Border.BorderBrushProperty, "Accent");
                badgeTexts[i].Text = (i + 1).ToString();
                badgeTexts[i].SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                toneTexts[i].SetResourceReference(TextBlock.ForegroundProperty, "Ink");
                promptTexts[i].SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            }
            else
            {
                cards[i].Background = Brushes.Transparent;
                badges[i].Background = Brushes.Transparent;
                badges[i].SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                badgeTexts[i].Text = (i + 1).ToString();
                badgeTexts[i].SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                toneTexts[i].SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                promptTexts[i].SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            }
        }
    }

    static string FormatDisplayPhrase(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "Hey Scout";
        if (string.Equals(raw.Trim(), "hey scout", StringComparison.OrdinalIgnoreCase))
            return "Hey Scout";
        return raw.Trim();
    }

    static double ComputeMeterLevel(float rms)
    {
        if (!float.IsFinite(rms) || rms <= 1e-5f)
            return 0.0;

        // Non-linear dB mapping [-64 dB .. -20 dB] -> [0..1] so even quiet speaking voice
        // (RMS 0.0015..0.030) clearly animates the 9-bar reactive waveform.
        double db = 20.0 * Math.Log10(rms);
        return LiquidSpring.Sat((db + 64.0) / 44.0);
    }

    static float ComputePeakAbs(ReadOnlySpan<float> pcm)
    {
        float peak = 0f;
        for (int i = 0; i < pcm.Length; i++)
        {
            float v = pcm[i];
            if (float.IsFinite(v))
            {
                float a = MathF.Abs(v);
                if (a > peak)
                    peak = a;
            }
        }

        return peak;
    }

    static string MapRejectionReason(string? code) => code switch
    {
        "zero_mic_signal" => UiText.Get(UiStrings.VoiceStudioZeroSignalWarning),
        "utterance_too_short" or "audio_too_short" or "speech_too_short" => "La muestra fue muy corta. Intenta decir la frase completa con claridad.",
        "insufficient_speech_activity" or "audio_too_quiet" or "no_speech_detected" => "No se detectó suficiente voz. Habla con naturalidad cerca del micrófono o revisa su volumen en Windows.",
        "enrollment_sample_limit_reached" => "Ya alcanzaste el máximo de muestras. Pulsa Guardar perfil o Reintentar.",
        _ => "No se pudo validar la muestra. Intenta grabarla de nuevo."
    };

    static string MapCaptureError(string? code) => code switch
    {
        "mic_permission_denied" or "mic_access_denied" => UiText.Get(UiStrings.VoiceErrorMicDenied),
        "mic_unavailable" or "mic_not_found" or "mic_in_use" => UiText.Get(UiStrings.VoiceErrorMicUnavailable),
        _ => UiText.Get(UiStrings.VoiceErrorGeneric, string.IsNullOrWhiteSpace(code) ? "mic" : code)
    };
}
