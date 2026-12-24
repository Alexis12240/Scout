using System;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Scout.Core;

namespace Scout;

/// <summary>Provides live Master Volume (via NAudio WASAPI) and screen brightness (via WMI)
/// control off the UI thread with graceful fallback when no audio endpoint exists or when
/// an external desktop display does not expose WMI brightness.</summary>
internal sealed class HardwareSliderService : IDisposable
{
    readonly object _gate = new();
    readonly CancellationTokenSource _lifetimeCts = new();
    readonly EndpointChangeListener _endpointListener;

    MMDeviceEnumerator? _enumerator;
    MMDevice? _renderDevice;
    AudioEndpointVolume? _endpointVolume;
    volatile HardwareLevelsSnapshot _currentLevels = HardwareLevelsSnapshot.Unavailable;
    int _refreshInFlight;
    bool _started;
    bool _disposed;

    internal event Action<HardwareLevelsSnapshot>? LevelsChanged;

    internal HardwareLevelsSnapshot CurrentLevels => _currentLevels;

    internal HardwareSliderService()
    {
        _endpointListener = new EndpointChangeListener(this);
    }

    internal Task<HardwareLevelsSnapshot> StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_disposed)
                return Task.FromResult(HardwareLevelsSnapshot.Unavailable);
            if (_started)
                return RefreshAsync(cancellationToken);
            _started = true;
        }

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            InitializeAudioEndpoint();
            return RefreshCore();
        }, cancellationToken);
    }

    internal Task<HardwareLevelsSnapshot> RefreshAsync(CancellationToken cancellationToken = default)
        => RefreshAsync(includeBrightness: true, cancellationToken);

    internal Task<HardwareLevelsSnapshot> RefreshAsync(bool includeBrightness, CancellationToken cancellationToken = default)
    {
        if (IsDisposed)
            return Task.FromResult(HardwareLevelsSnapshot.Unavailable);

        if (Interlocked.CompareExchange(ref _refreshInFlight, 1, 0) != 0)
            return Task.FromResult(_currentLevels);

        return Task.Run(() =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return RefreshCore(includeBrightness);
            }
            finally
            {
                Interlocked.Exchange(ref _refreshInFlight, 0);
            }
        }, cancellationToken);
    }

    internal Task<bool> TrySetVolumePercentAsync(int percent, CancellationToken cancellationToken = default)
    {
        if (IsDisposed)
            return Task.FromResult(false);

        var clamped = WidgetMath.ClampPercent(percent);
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_disposed)
                    return false;

                EnsureAudioEndpointLocked();
                if (_endpointVolume is null)
                    return false;

                try
                {
                    _endpointVolume.MasterVolumeLevelScalar = WidgetMath.PercentToScalar(clamped);
                    var next = _currentLevels with
                    {
                        VolumePercent = WidgetMath.ScalarToPercent(_endpointVolume.MasterVolumeLevelScalar),
                        IsMuted = _endpointVolume.Mute,
                        VolumeAvailable = true
                    };
                    PublishLevelsLocked(next, out var handler);
                    if (handler is not null)
                        NotifyOffLock(handler, next);
                    return true;
                }
                catch (Exception ex) when (IsRecoverableHardwareError(ex))
                {
                    ReleaseAudioEndpointLocked();
                    return false;
                }
            }
        }, cancellationToken);
    }

    internal Task<bool> TrySetVolumeAndMuteAsync(int percent, bool muted, CancellationToken cancellationToken = default)
    {
        if (IsDisposed)
            return Task.FromResult(false);

        var clamped = WidgetMath.ClampPercent(percent);
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_disposed)
                    return false;

                EnsureAudioEndpointLocked();
                if (_endpointVolume is null)
                    return false;

                try
                {
                    _endpointVolume.MasterVolumeLevelScalar = WidgetMath.PercentToScalar(clamped);
                    _endpointVolume.Mute = muted;
                    var next = _currentLevels with
                    {
                        VolumePercent = WidgetMath.ScalarToPercent(_endpointVolume.MasterVolumeLevelScalar),
                        IsMuted = _endpointVolume.Mute,
                        VolumeAvailable = true
                    };
                    PublishLevelsLocked(next, out var handler);
                    if (handler is not null)
                        NotifyOffLock(handler, next);
                    return true;
                }
                catch (Exception ex) when (IsRecoverableHardwareError(ex))
                {
                    ReleaseAudioEndpointLocked();
                    return false;
                }
            }
        }, cancellationToken);
    }

    internal Task<bool> TrySetMutedAsync(bool muted, CancellationToken cancellationToken = default)
    {
        if (IsDisposed)
            return Task.FromResult(false);

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_disposed)
                    return false;

                EnsureAudioEndpointLocked();
                if (_endpointVolume is null)
                    return false;

                try
                {
                    _endpointVolume.Mute = muted;
                    var next = _currentLevels with
                    {
                        VolumePercent = WidgetMath.ScalarToPercent(_endpointVolume.MasterVolumeLevelScalar),
                        IsMuted = _endpointVolume.Mute,
                        VolumeAvailable = true
                    };
                    PublishLevelsLocked(next, out var handler);
                    if (handler is not null)
                        NotifyOffLock(handler, next);
                    return true;
                }
                catch (Exception ex) when (IsRecoverableHardwareError(ex))
                {
                    ReleaseAudioEndpointLocked();
                    return false;
                }
            }
        }, cancellationToken);
    }

    internal Task<bool> TryToggleMuteAsync(CancellationToken cancellationToken = default)
    {
        if (IsDisposed)
            return Task.FromResult(false);

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_disposed)
                    return false;

                EnsureAudioEndpointLocked();
                if (_endpointVolume is null)
                    return false;

                try
                {
                    _endpointVolume.Mute = !_endpointVolume.Mute;
                    var next = _currentLevels with
                    {
                        VolumePercent = WidgetMath.ScalarToPercent(_endpointVolume.MasterVolumeLevelScalar),
                        IsMuted = _endpointVolume.Mute,
                        VolumeAvailable = true
                    };
                    PublishLevelsLocked(next, out var handler);
                    if (handler is not null)
                        NotifyOffLock(handler, next);
                    return true;
                }
                catch (Exception ex) when (IsRecoverableHardwareError(ex))
                {
                    ReleaseAudioEndpointLocked();
                    return false;
                }
            }
        }, cancellationToken);
    }

    internal Task<bool> TrySetBrightnessPercentAsync(int percent, CancellationToken cancellationToken = default)
    {
        if (IsDisposed)
            return Task.FromResult(false);

        var clamped = (byte)WidgetMath.ClampPercent(percent);
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryWriteWmiBrightness(clamped))
            {
                UpdateBrightnessState(0, available: false);
                return false;
            }

            UpdateBrightnessState(clamped, available: true);
            return true;
        }, cancellationToken);
    }

    void InitializeAudioEndpoint()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            try
            {
                _enumerator ??= new MMDeviceEnumerator();
                _enumerator.RegisterEndpointNotificationCallback(_endpointListener);
            }
            catch (Exception ex) when (IsRecoverableHardwareError(ex))
            {
                _enumerator?.Dispose();
                _enumerator = null;
                return;
            }

            BindDefaultRenderDeviceLocked();
        }
    }

    void EnsureAudioEndpointLocked()
    {
        if (_endpointVolume is not null)
            return;

        if (_enumerator is null)
        {
            try
            {
                _enumerator = new MMDeviceEnumerator();
                _enumerator.RegisterEndpointNotificationCallback(_endpointListener);
            }
            catch (Exception ex) when (IsRecoverableHardwareError(ex))
            {
                _enumerator?.Dispose();
                _enumerator = null;
                return;
            }
        }

        BindDefaultRenderDeviceLocked();
    }

    void BindDefaultRenderDeviceLocked()
    {
        ReleaseAudioEndpointLocked();
        if (_enumerator is null)
            return;

        try
        {
            var device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var volume = device.AudioEndpointVolume;
            volume.OnVolumeNotification += OnAudioVolumeNotification;
            _renderDevice = device;
            _endpointVolume = volume;
        }
        catch (Exception ex) when (IsRecoverableHardwareError(ex))
        {
            ReleaseAudioEndpointLocked();
        }
    }

    void ReleaseAudioEndpointLocked()
    {
        if (_endpointVolume is not null)
        {
            try
            {
                _endpointVolume.OnVolumeNotification -= OnAudioVolumeNotification;
            }
            catch (Exception ex) when (IsRecoverableHardwareError(ex))
            {
            }
            _endpointVolume = null;
        }

        if (_renderDevice is not null)
        {
            try
            {
                _renderDevice.Dispose();
            }
            catch (Exception ex) when (IsRecoverableHardwareError(ex))
            {
            }
            _renderDevice = null;
        }
    }

    HardwareLevelsSnapshot RefreshCore(bool includeBrightness = true)
    {
        int volumePercent = 0;
        bool isMuted = false;
        bool volumeAvailable = false;

        lock (_gate)
        {
            if (_disposed)
                return HardwareLevelsSnapshot.Unavailable;

            EnsureAudioEndpointLocked();
            if (_endpointVolume is not null)
            {
                try
                {
                    volumePercent = WidgetMath.ScalarToPercent(_endpointVolume.MasterVolumeLevelScalar);
                    isMuted = _endpointVolume.Mute;
                    volumeAvailable = true;
                }
                catch (Exception ex) when (IsRecoverableHardwareError(ex))
                {
                    ReleaseAudioEndpointLocked();
                }
            }
        }

        var cached = _currentLevels;
        var (brightnessAvailable, brightnessPercent) = includeBrightness
            ? TryReadWmiBrightness()
            : (cached.BrightnessAvailable, cached.BrightnessPercent);
        var next = new HardwareLevelsSnapshot(volumePercent, isMuted, volumeAvailable, brightnessPercent, brightnessAvailable);

        Action<HardwareLevelsSnapshot>? handler;
        lock (_gate)
        {
            if (_disposed)
                return HardwareLevelsSnapshot.Unavailable;
            PublishLevelsLocked(next, out handler);
        }

        handler?.Invoke(next);
        return next;
    }

    void OnAudioVolumeNotification(AudioVolumeNotificationData data)
    {
        Action<HardwareLevelsSnapshot>? handler;
        HardwareLevelsSnapshot next;
        lock (_gate)
        {
            if (_disposed)
                return;

            next = _currentLevels with
            {
                VolumePercent = WidgetMath.ScalarToPercent(data.MasterVolume),
                IsMuted = data.Muted,
                VolumeAvailable = true
            };
            PublishLevelsLocked(next, out handler);
        }

        handler?.Invoke(next);
    }

    void OnDefaultRenderDeviceChanged()
    {
        if (IsDisposed)
            return;

        _ = Task.Run(() =>
        {
            if (IsDisposed)
                return;

            lock (_gate)
            {
                if (_disposed)
                    return;
                BindDefaultRenderDeviceLocked();
            }

            RefreshCore();
        });
    }

    void UpdateBrightnessState(int percent, bool available)
    {
        Action<HardwareLevelsSnapshot>? handler;
        HardwareLevelsSnapshot next;
        lock (_gate)
        {
            if (_disposed)
                return;

            next = _currentLevels with
            {
                BrightnessPercent = available ? WidgetMath.ClampPercent(percent) : 0,
                BrightnessAvailable = available
            };
            PublishLevelsLocked(next, out handler);
        }

        handler?.Invoke(next);
    }

    void PublishLevelsLocked(HardwareLevelsSnapshot next, out Action<HardwareLevelsSnapshot>? handler)
    {
        if (_currentLevels.Equals(next))
        {
            handler = null;
            return;
        }

        _currentLevels = next;
        handler = LevelsChanged;
    }

    static void NotifyOffLock(Action<HardwareLevelsSnapshot> handler, HardwareLevelsSnapshot snapshot)
    {
        _ = Task.Run(() =>
        {
            try
            {
                handler(snapshot);
            }
            catch
            {
            }
        });
    }

    static (bool Available, int Percent) TryReadWmiBrightness()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            using var displays = searcher.Get();
            foreach (ManagementObject display in displays)
            {
                using (display)
                {
                    var raw = display["CurrentBrightness"];
                    if (raw is not null)
                        return (true, WidgetMath.ClampPercent(Convert.ToInt32(raw)));
                }
            }
            return (false, 0);
        }
        catch (Exception ex) when (IsRecoverableHardwareError(ex))
        {
            return (false, 0);
        }
    }

    static bool TryWriteWmiBrightness(byte percent)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
            using var displays = searcher.Get();
            if (displays.Count == 0)
                return false;

            bool updatedAny = false;
            foreach (ManagementObject display in displays)
            {
                using (display)
                {
                    display.InvokeMethod("WmiSetBrightness", new object[] { 1u, percent });
                    updatedAny = true;
                }
            }
            return updatedAny;
        }
        catch (Exception ex) when (IsRecoverableHardwareError(ex))
        {
            return false;
        }
    }

    bool IsDisposed
    {
        get
        {
            lock (_gate)
                return _disposed;
        }
    }

    static bool IsRecoverableHardwareError(Exception ex) =>
        ex is COMException
            or ManagementException
            or UnauthorizedAccessException
            or InvalidOperationException
            or NotSupportedException
            or ObjectDisposedException
            or FormatException
            or OverflowException;

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;

            ReleaseAudioEndpointLocked();
            if (_enumerator is not null)
            {
                try
                {
                    _enumerator.UnregisterEndpointNotificationCallback(_endpointListener);
                }
                catch (Exception ex) when (IsRecoverableHardwareError(ex))
                {
                }
                try
                {
                    _enumerator.Dispose();
                }
                catch (Exception ex) when (IsRecoverableHardwareError(ex))
                {
                }
                _enumerator = null;
            }
        }

        try
        {
            _lifetimeCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        _lifetimeCts.Dispose();
    }

    sealed class EndpointChangeListener : IMMNotificationClient
    {
        readonly HardwareSliderService _owner;

        internal EndpointChangeListener(HardwareSliderService owner) => _owner = owner;

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == DataFlow.Render && (role == Role.Multimedia || role == Role.Console))
                _owner.OnDefaultRenderDeviceChanged();
        }

        public void OnDeviceAdded(string pwstrDeviceId) { }
        public void OnDeviceRemoved(string deviceId) { }
        public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
    }
}
