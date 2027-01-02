using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using Scout.Core;

namespace Scout;

public sealed record CaptureDeviceInfo(string Id, string FriendlyName, bool IsDefault);

/// <summary>What dictation needs from a microphone, so it can also be tried with recorded audio.</summary>
internal interface IMicrophoneCapture : IDisposable
{
    event Action<string>? DeviceInterrupted;
    event Action<float>? AudioLevelChanged;
    /// <summary>The device in use, or the last one used.</summary>
    string? DeviceName { get; }
    /// <summary>How loud the last piece of sound was without what the computer plays, before any other correction, in decibels; 0 is the most there can be.</summary>
    double Decibels => -90;
    /// <summary>Hand over the sound as Windows gives it, without cleaning the noise. The level is still told as always.</summary>
    bool Untreated { get; set; }
    void Start(string? deviceId, int maxUtteranceSeconds);
    float[] StopAndDrain();
    void Cancel();
}

/// <summary>Off-UI-thread WASAPI microphone capture with device change monitoring,
/// live resampling to 16 kHz mono float32, bounded ring buffer, and zero-on-stop.</summary>
internal sealed class AudioCaptureService : IMicrophoneCapture
{
    static readonly Guid IeeeFloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");
    static readonly Guid PcmSubFormat = new("00000001-0000-0010-8000-00aa00389b71");

    const int EAccessDenied = unchecked((int)0x80070005);
    const int ENotFound = unchecked((int)0x80070490);
    const int AudclntEDeviceInUse = unchecked((int)0x8889000A);
    const int AudclntEDeviceInvalidated = unchecked((int)0x88890004);

    readonly object sync = new();
    readonly ISpeechEnhancer? speechEnhancer;
    readonly FarFieldAudioFrontEnd farFieldFrontEnd = new();
    readonly bool keepPlayback;
    /// <summary>A song that goes on is taken for a voice: Scout never stopped listening, and the words were worse understood.</summary>
    readonly PlaybackCanceller withoutPlayback = new();
    PlaybackTap? playing;
    MMDeviceEnumerator? enumerator;
    DeviceNotificationClient? notificationClient;
    MMDevice? device;
    WasapiCapture? capture;
    BoundedPcmRingBuffer? ringBuffer;
    string? activeDeviceId;
    bool usingDefaultDevice;
    bool isFloat32;
    int sourceSampleRate;
    int sourceChannels;
    bool disposed;

    public bool Untreated { get; set; }

    public event Action<string>? DeviceInterrupted;
    public event Action<float>? AudioLevelChanged;

    static AudioCaptureService()
    {
        EnsureNativeRmsAcceleratorRegistered();
    }

    internal static void EnsureNativeRmsAcceleratorRegistered()
    {
        if (PcmAudioResampler.NativeRmsSpanAccelerator is null && NativeIdentity.IsRmsAvailable)
        {
            PcmAudioResampler.NativeRmsSpanAccelerator = NativeIdentity.TryComputeRms;
        }
    }

    /// <param name="keepPlayback">For the tests where the voice itself is what the computer plays.</param>
    internal AudioCaptureService(ISpeechEnhancer? speechEnhancer = null, bool keepPlayback = false)
    {
        this.keepPlayback = keepPlayback;
        this.speechEnhancer = speechEnhancer;
    }

    public string? DeviceName { get; private set; }

    double decibels = -90;
    public double Decibels => Volatile.Read(ref decibels);

    internal static IReadOnlyList<CaptureDeviceInfo> EnumerateMicrophones() =>
        EnumerateCaptureDevices();

    internal static IReadOnlyList<CaptureDeviceInfo> EnumerateCaptureDevices()
    {
        var result = new List<CaptureDeviceInfo>();
        try
        {
            using var devEnum = new MMDeviceEnumerator();
            string? defaultId = null;
            try
            {
                using var def = devEnum.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                defaultId = def.ID;
            }
            catch
            {
                try
                {
                    using var def = devEnum.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
                    defaultId = def.ID;
                }
                catch
                {
                    // No default capture device available.
                }
            }

            foreach (var endpoint in devEnum.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                using (endpoint)
                {
                    result.Add(new CaptureDeviceInfo(
                        endpoint.ID,
                        endpoint.FriendlyName,
                        string.Equals(endpoint.ID, defaultId, StringComparison.OrdinalIgnoreCase)));
                }
            }
        }
        catch
        {
            // Audio stack unavailable; return empty list.
        }

        return result;
    }

    public void Start(string? deviceId, int maxUtteranceSeconds = 60)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            TeardownLocked(clearBuffer: true);
            // Whatever is playing goes down while the microphone is open, and comes back wherever it closes.
            OtherSounds.Music.Begin(this);

            try
            {
                enumerator = new MMDeviceEnumerator();
                device = ResolveActiveCaptureDevice(enumerator, deviceId, out usingDefaultDevice);
                if (device is null)
                {
                    throw new InvalidOperationException("mic_unavailable");
                }

                try
                {
                    InitializeCaptureLocked(device, maxUtteranceSeconds);
                }
                catch when (!usingDefaultDevice)
                {
                    // Saved/requested MicrophoneId failed to open; fall back to default active mic.
                    ReleaseCaptureOnlyLocked();
                    device.Dispose();
                    device = ResolveActiveCaptureDevice(enumerator, requestedDeviceId: null, out usingDefaultDevice);
                    if (device is null)
                    {
                        throw new InvalidOperationException("mic_unavailable");
                    }

                    InitializeCaptureLocked(device, maxUtteranceSeconds);
                }
            }
            catch (Exception ex)
            {
                TeardownLocked(clearBuffer: true);
                throw new InvalidOperationException(MapCaptureErrorCode(ex), ex);
            }
        }
    }

    public float[] StopAndDrain()
    {
        lock (sync)
        {
            if (ringBuffer is not null && !keepPlayback)
            {
                float[] last = withoutPlayback.Rest();
                Keep(last, ringBuffer);
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(last.AsSpan()));
            }

            float[] samples = ringBuffer?.DrainAndZero() ?? [];
            TeardownLocked(clearBuffer: true);
            return samples;
        }
    }

    public void Cancel()
    {
        lock (sync)
        {
            TeardownLocked(clearBuffer: true);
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
            TeardownLocked(clearBuffer: true);
        }
    }

    void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0)
        {
            return;
        }

        BoundedPcmRingBuffer? targetBuffer;
        bool floatFormat;
        int sampleRate;
        int channels;
        // Never waits: whoever stops the capture holds the lock while joining this very thread.
        if (!Monitor.TryEnter(sync))
        {
            return;
        }

        try
        {
            if (capture is null || ringBuffer is null || !ReferenceEquals(sender, capture))
            {
                return;
            }

            targetBuffer = ringBuffer;
            floatFormat = isFloat32;
            sampleRate = sourceSampleRate;
            channels = sourceChannels;
        }
        finally
        {
            Monitor.Exit(sync);
        }

        double arrived = PlaybackTap.Now;
        float[]? resampled = null;
        try
        {
            ReadOnlySpan<byte> raw = e.Buffer.AsSpan(0, e.BytesRecorded);
            resampled = floatFormat
                ? PcmAudioResampler.ResampleFloat32BytesTo16kMono(raw, sampleRate, channels)
                : PcmAudioResampler.ResampleInt16To16kMono(raw, sampleRate, channels);

            if (!keepPlayback)
            {
                float[] clean = withoutPlayback.Hear(resampled, arrived);
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(resampled.AsSpan()));
                resampled = clean;
            }

            if (resampled.Length > 0)
            {
                Volatile.Write(ref decibels, 20 * Math.Log10(Math.Max(PcmAudioResampler.ComputeRms(resampled), 0.00003f)));
                if (Keep(resampled, targetBuffer))
                {
                    farFieldFrontEnd.ProcessInPlace(resampled); // Only to tell the level.
                }

                float rms = PcmAudioResampler.ComputeRms(resampled);
                AudioLevelChanged?.Invoke(rms);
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

    /// <summary>Gives it to whoever writes and keeps it. True when the sound was left untreated.</summary>
    bool Keep(float[] sound, BoundedPcmRingBuffer buffer)
    {
        bool untreated = Untreated;
        if (sound.Length == 0)
        {
            return untreated;
        }

        if (!untreated)
        {
            farFieldFrontEnd.ProcessInPlace(sound);
        }

        if (speechEnhancer is { IsActive: true })
        {
            speechEnhancer.ProcessInPlace(sound);
        }

        buffer.Write(sound);
        return untreated;
    }

    void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is null)
        {
            return;
        }

        string errorCode = MapCaptureErrorCode(e.Exception);
        bool notify;
        lock (sync)
        {
            notify = ReferenceEquals(sender, capture);
            if (notify)
            {
                TeardownLocked(clearBuffer: true);
            }
        }

        if (notify)
        {
            DeviceInterrupted?.Invoke(errorCode);
        }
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

            // Windows announces each default role apart; only the one Scout listens to matters.
            shouldInterrupt = isDefaultChange
                ? usingDefaultDevice && !string.Equals(CurrentDefaultDeviceId(), activeDeviceId, StringComparison.OrdinalIgnoreCase)
                : string.Equals(affectedDeviceId, activeDeviceId, StringComparison.OrdinalIgnoreCase);

            if (shouldInterrupt)
            {
                TeardownLocked(clearBuffer: true);
            }
        }

        if (shouldInterrupt)
        {
            DeviceInterrupted?.Invoke(errorCode);
        }
    }

    static string? CurrentDefaultDeviceId()
    {
        using var devices = new MMDeviceEnumerator();
        using MMDevice? current = ResolveActiveCaptureDevice(devices, requestedDeviceId: null, out _);
        return current?.ID;
    }

    void InitializeCaptureLocked(MMDevice targetDevice, int maxUtteranceSeconds)
    {
        activeDeviceId = targetDevice.ID;
        try { DeviceName = targetDevice.FriendlyName; } catch { DeviceName = null; }
        // Do not ask Windows for its speech category: its processing deforms the voice and Whisper writes something else.
        capture = new WasapiCapture(targetDevice);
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

        int capacitySamples = Math.Clamp(maxUtteranceSeconds, 1, 120) * PcmAudioResampler.TargetSampleRate;
        ringBuffer = new BoundedPcmRingBuffer(capacitySamples);
        farFieldFrontEnd.Reset();
        speechEnhancer?.Reset();
        if (!keepPlayback)
        {
            withoutPlayback.Reset();
            playing ??= new PlaybackTap((sound, at) => withoutPlayback.Play(sound, at));
        }

        notificationClient = new DeviceNotificationClient(this);
        enumerator!.RegisterEndpointNotificationCallback(notificationClient);

        capture.DataAvailable += OnDataAvailable;
        capture.RecordingStopped += OnRecordingStopped;
        capture.StartRecording();
    }

    void ReleaseCaptureOnlyLocked()
    {
        if (capture is not null)
        {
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

    void TeardownLocked(bool clearBuffer)
    {
        OtherSounds.Music.End(this);
        playing?.Dispose();
        playing = null;
        if (capture is not null)
        {
            capture.DataAvailable -= OnDataAvailable;
            capture.RecordingStopped -= OnRecordingStopped;
            try
            {
                capture.StopRecording();
            }
            catch
            {
                // Device may already be invalidated or stopped.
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

        if (clearBuffer)
        {
            ringBuffer?.ClearAndZero();
            ringBuffer = null;
            withoutPlayback.Reset();
            farFieldFrontEnd.Reset();
            speechEnhancer?.Reset();
        }
    }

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

    sealed class DeviceNotificationClient : IMMNotificationClient
    {
        readonly AudioCaptureService owner;

        internal DeviceNotificationClient(AudioCaptureService owner) => this.owner = owner;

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
            _ = Task.Run(() =>
            {
                try { owner.HandleDeviceNotification(errorCode, deviceId, isDefaultChange); }
                catch (Exception error) { FailureLog.RecordTolerated(error, "microphone-change"); }
            });

        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
    }
}
