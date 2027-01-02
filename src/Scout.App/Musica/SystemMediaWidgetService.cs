using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Scout.Core;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace Scout;

/// <summary>Observes the Windows Global System Media Transport Controls (SMTC) session
/// off the UI thread so Scout can display live Now Playing metadata and transport controls
/// for Apple Music, Spotify, browsers, VLC, and other media apps without persisting history.</summary>
internal sealed class SystemMediaWidgetService : IDisposable
{
    const int CoalesceDelayMs = 60;
    // Some services hand over the cover at full size; it is drawn small and never kept twice.
    const int MaxThumbnailBytes = 8 * 1024 * 1024;

    readonly object _gate = new();
    readonly SemaphoreSlim _refreshLock = new(1, 1);
    readonly CancellationTokenSource _lifetimeCts = new();
    readonly Timer _coalesceTimer;
    readonly TrackCover _cover = new();

    GlobalSystemMediaTransportControlsSessionManager? _manager;
    GlobalSystemMediaTransportControlsSession? _currentSession;
    NowPlayingSnapshot _currentSnapshot = NowPlayingSnapshot.Empty;
    bool _started;
    bool _disposed;

    internal event Action<NowPlayingSnapshot>? SnapshotChanged;
    internal Func<Task>? BeforeTransportActionAsync { get; set; }

    internal NowPlayingSnapshot CurrentSnapshot
    {
        get
        {
            lock (_gate)
                return _currentSnapshot;
        }
    }

    internal SystemMediaWidgetService()
    {
        _coalesceTimer = new Timer(OnCoalesceTimerElapsed, null, Timeout.Infinite, Timeout.Infinite);
    }

    internal async Task StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_disposed || _started)
                return;
            _started = true;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token, cancellationToken);
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(linked.Token).ConfigureAwait(false);
            if (manager is null)
            {
                PublishSnapshot(NowPlayingSnapshot.Empty);
                return;
            }

            lock (_gate)
            {
                if (_disposed)
                    return;
                _manager = manager;
                _manager.CurrentSessionChanged += OnCurrentSessionChanged;
                _manager.SessionsChanged += OnSessionsChanged;
            }

            AttachCurrentSession(Heard(manager));
            await RefreshAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableMediaError(ex))
        {
            PublishSnapshot(NowPlayingSnapshot.Empty);
        }
    }

    internal async Task<NowPlayingSnapshot> RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (IsDisposed)
            return NowPlayingSnapshot.Empty;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token, cancellationToken);
        try
        {
            await _refreshLock.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return CurrentSnapshot;
        }
        catch (ObjectDisposedException)
        {
            return NowPlayingSnapshot.Empty;
        }

        try
        {
            if (IsDisposed)
                return NowPlayingSnapshot.Empty;

            GlobalSystemMediaTransportControlsSessionManager? manager;
            lock (_gate)
                manager = _manager;

            if (manager is null)
            {
                PublishSnapshot(NowPlayingSnapshot.Empty);
                return NowPlayingSnapshot.Empty;
            }

            GlobalSystemMediaTransportControlsSession? session;
            try
            {
                session = Heard(manager);
            }
            catch (Exception ex) when (IsRecoverableMediaError(ex))
            {
                AttachCurrentSession(null);
                PublishSnapshot(NowPlayingSnapshot.Empty);
                return NowPlayingSnapshot.Empty;
            }

            AttachCurrentSession(session);
            if (session is null)
            {
                _cover.Clear();
                PublishSnapshot(NowPlayingSnapshot.Empty);
                return NowPlayingSnapshot.Empty;
            }

            var snapshot = await ReadSessionSnapshotAsync(session, linked.Token).ConfigureAwait(false);
            PublishSnapshot(snapshot);
            return snapshot;
        }
        catch (OperationCanceledException)
        {
            return CurrentSnapshot;
        }
        catch (Exception ex) when (IsRecoverableMediaError(ex))
        {
            PublishSnapshot(NowPlayingSnapshot.Empty);
            return NowPlayingSnapshot.Empty;
        }
        finally
        {
            try
            {
                _refreshLock.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>Asks the application to play or to pause. True means that Windows passed it on, not that it was done.</summary>
    internal Task<bool> TrySetPlayingAsync(bool playing, CancellationToken cancellationToken = default) =>
        ExecuteTransportActionAsync(async s =>
        {
            bool handled = playing
                ? await s.TryPlayAsync().AsTask().ConfigureAwait(false)
                : await s.TryPauseAsync().AsTask().ConfigureAwait(false);
            // The other way round of what is already as it was asked for would undo it.
            return handled || IsPlaying(s) != playing && await s.TryTogglePlayPauseAsync().AsTask().ConfigureAwait(false);
        }, cancellationToken);

    /// <summary>Pauses the music applications that are playing. Windows offers no way to lower them little by little.</summary>
    internal async Task PauseMusicAppsAsync()
    {
        GlobalSystemMediaTransportControlsSessionManager? manager;
        lock (_gate)
            manager = _disposed ? null : _manager;
        if (manager is null)
            return;
        try
        {
            foreach (var session in manager.GetSessions())
                if (PlayingPages.IsMusicApp(session.SourceAppUserModelId ?? "")
                    && session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                    await session.TryPauseAsync().AsTask(_lifetimeCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableMediaError(ex))
        {
            FailureLog.RecordTolerated(ex, "music-apps");
        }
    }

    internal Task<bool> TryNextAsync(CancellationToken cancellationToken = default) =>
        ExecuteTransportActionAsync(static s => s.TrySkipNextAsync().AsTask(), cancellationToken);

    internal Task<bool> TryPreviousAsync(CancellationToken cancellationToken = default) =>
        ExecuteTransportActionAsync(static s => s.TrySkipPreviousAsync().AsTask(), cancellationToken);

    internal Task<bool> TrySeekAsync(TimeSpan position, CancellationToken cancellationToken = default) =>
        ExecuteTransportActionAsync(s =>
        {
            var timeline = s.GetTimelineProperties();
            var start = timeline?.StartTime ?? TimeSpan.Zero;
            var end = timeline?.EndTime ?? TimeSpan.Zero;
            var clamped = position < TimeSpan.Zero ? TimeSpan.Zero : position;
            var target = start + clamped;
            if (end > start && target > end)
                target = end;
            return s.TryChangePlaybackPositionAsync(target.Ticks).AsTask();
        }, cancellationToken);

    async Task<bool> ExecuteTransportActionAsync(
        Func<GlobalSystemMediaTransportControlsSession, Task<bool>> action,
        CancellationToken cancellationToken)
    {
        if (IsDisposed)
            return false;

        var session = GetActiveSession();
        if (session is null)
            return false;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token, cancellationToken);
        try
        {
            var before = BeforeTransportActionAsync;
            if (before is not null)
            {
                try
                {
                    await before().WaitAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
                catch
                {
                }
            }
            var result = await action(session).WaitAsync(linked.Token).ConfigureAwait(false);
            ScheduleCoalescedRefresh();
            return result;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex) when (IsRecoverableMediaError(ex))
        {
            ScheduleCoalescedRefresh();
            return false;
        }
    }

    GlobalSystemMediaTransportControlsSession? GetActiveSession()
    {
        lock (_gate)
        {
            if (_disposed)
                return null;
            if (_currentSession is not null)
                return _currentSession;
            if (_manager is null)
                return null;
        }

        try
        {
            GlobalSystemMediaTransportControlsSessionManager? manager;
            lock (_gate)
                manager = _manager;
            var session = manager is null ? null : Heard(manager);
            AttachCurrentSession(session);
            return session;
        }
        catch (Exception ex) when (IsRecoverableMediaError(ex))
        {
            return null;
        }
    }

    void AttachCurrentSession(GlobalSystemMediaTransportControlsSession? session)
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            if (ReferenceEquals(_currentSession, session))
                return;

            DetachSessionLocked();
            _currentSession = session;
            if (_currentSession is not null)
            {
                _currentSession.MediaPropertiesChanged += OnSessionMediaPropertiesChanged;
                _currentSession.PlaybackInfoChanged += OnSessionPlaybackInfoChanged;
                _currentSession.TimelinePropertiesChanged += OnSessionTimelinePropertiesChanged;
            }
        }
    }

    void DetachSessionLocked()
    {
        if (_currentSession is null)
            return;

        try
        {
            _currentSession.MediaPropertiesChanged -= OnSessionMediaPropertiesChanged;
            _currentSession.PlaybackInfoChanged -= OnSessionPlaybackInfoChanged;
            _currentSession.TimelinePropertiesChanged -= OnSessionTimelinePropertiesChanged;
        }
        catch (Exception ex) when (IsRecoverableMediaError(ex))
        {
        }
        _currentSession = null;
    }

    void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        try
        {
            AttachCurrentSession(Heard(sender));
        }
        catch (Exception ex) when (IsRecoverableMediaError(ex))
        {
            AttachCurrentSession(null);
        }
        ScheduleCoalescedRefresh();
    }

    void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args) => ScheduleCoalescedRefresh();

    /// <summary>Windows goes on naming the one before for a while after another starts: the one that plays goes first.</summary>
    static GlobalSystemMediaTransportControlsSession? Heard(GlobalSystemMediaTransportControlsSessionManager manager)
    {
        var current = manager.GetCurrentSession();
        if (current is null || IsPlaying(current))
            return current;
        foreach (var other in manager.GetSessions())
            if (IsPlaying(other))
                return other;
        return current;
    }

    static bool IsPlaying(GlobalSystemMediaTransportControlsSession session)
    {
        try { return session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
        catch (Exception ex) when (IsRecoverableMediaError(ex)) { return false; }
    }

    /// <summary>Another one may be playing now, without Windows having said so.</summary>
    internal void LookAgain() => ScheduleCoalescedRefresh();

    void OnSessionMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        _cover.Announce();
        ScheduleCoalescedRefresh();
    }

    void OnSessionPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) =>
        ScheduleCoalescedRefresh();

    void OnSessionTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args) =>
        ScheduleCoalescedRefresh();

    void ScheduleCoalescedRefresh()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            try
            {
                _coalesceTimer.Change(CoalesceDelayMs, Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    void OnCoalesceTimerElapsed(object? state)
    {
        if (IsDisposed)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                await RefreshAsync(_lifetimeCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (IsRecoverableMediaError(ex))
            {
            }
        });
    }

    async Task<NowPlayingSnapshot> ReadSessionSnapshotAsync(
        GlobalSystemMediaTransportControlsSession session,
        CancellationToken cancellationToken)
    {
        var sourceAppId = session.SourceAppUserModelId ?? "";
        var sourceDisplayName = WidgetMath.FriendlyMediaAppName(sourceAppId);

        string title = "";
        string artist = "";
        string album = "";
        byte[]? thumbnailBytes = null;

        try
        {
            var props = await session.TryGetMediaPropertiesAsync().AsTask(cancellationToken).ConfigureAwait(false);
            if (props is not null)
            {
                title = props.Title ?? "";
                artist = props.Artist ?? "";
                album = props.AlbumTitle ?? "";
                thumbnailBytes = await _cover.GetAsync(sourceAppId, title, artist, album,
                    () => props.Thumbnail is { } thumbnail ? TryReadThumbnailAsync(thumbnail, cancellationToken) : Task.FromResult<byte[]?>(null)).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsRecoverableMediaError(ex))
        {
        }

        var playbackState = MediaPlaybackState.Unknown;
        bool canPlayPause = false;
        bool canNext = false;
        bool canPrevious = false;
        bool canSeek = false;
        double rate = 1.0;

        try
        {
            var playback = session.GetPlaybackInfo();
            if (playback is not null)
            {
                playbackState = MapPlaybackState(playback.PlaybackStatus);
                // Many applications leave it empty, and then it is the normal one.
                if (playback.PlaybackRate is { } said && double.IsFinite(said))
                    rate = Math.Max(0.0, said);
                var controls = playback.Controls;
                if (controls is not null)
                {
                    canPlayPause = controls.IsPlayPauseToggleEnabled || controls.IsPlayEnabled || controls.IsPauseEnabled;
                    canNext = controls.IsNextEnabled;
                    canPrevious = controls.IsPreviousEnabled;
                    canSeek = controls.IsPlaybackPositionEnabled;
                }
            }
        }
        catch (Exception ex) when (IsRecoverableMediaError(ex))
        {
        }

        var position = TimeSpan.Zero;
        var duration = TimeSpan.Zero;
        DateTimeOffset measuredAt = default;
        try
        {
            var timeline = session.GetTimelineProperties();
            if (timeline is not null)
            {
                position = timeline.Position - timeline.StartTime;
                if (position < TimeSpan.Zero)
                    position = TimeSpan.Zero;
                measuredAt = timeline.LastUpdatedTime;
                var span = timeline.EndTime - timeline.StartTime;
                duration = span < TimeSpan.Zero ? TimeSpan.Zero : span;
            }
        }
        catch (Exception ex) when (IsRecoverableMediaError(ex))
        {
        }

        return new NowPlayingSnapshot(
            IsAvailable: true,
            SourceAppId: sourceAppId,
            SourceDisplayName: sourceDisplayName,
            Title: title,
            Artist: artist,
            Album: album,
            PlaybackState: playbackState,
            CanPlayPause: canPlayPause,
            CanNext: canNext,
            CanPrevious: canPrevious,
            Position: position,
            Duration: duration,
            ThumbnailBytes: thumbnailBytes,
            CanSeek: canSeek,
            MeasuredAt: measuredAt,
            Rate: rate);
    }

    static async Task<byte[]?> TryReadThumbnailAsync(IRandomAccessStreamReference thumbnailRef, CancellationToken cancellationToken)
    {
        try
        {
            using var winrtStream = await thumbnailRef.OpenReadAsync().AsTask(cancellationToken).ConfigureAwait(false);
            if (winrtStream is null || winrtStream.Size == 0 || winrtStream.Size > MaxThumbnailBytes)
                return null;

            using var managed = winrtStream.AsStreamForRead();
            using var buffer = new MemoryStream((int)winrtStream.Size);
            await managed.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            return buffer.Length > 0 ? buffer.ToArray() : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsRecoverableMediaError(ex))
        {
            return null;
        }
    }

    static MediaPlaybackState MapPlaybackState(GlobalSystemMediaTransportControlsSessionPlaybackStatus status) => status switch
    {
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed => MediaPlaybackState.Closed,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Opened => MediaPlaybackState.Opened,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing => MediaPlaybackState.Changing,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped => MediaPlaybackState.Stopped,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => MediaPlaybackState.Playing,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => MediaPlaybackState.Paused,
        _ => MediaPlaybackState.Unknown
    };

    void PublishSnapshot(NowPlayingSnapshot next)
    {
        Action<NowPlayingSnapshot>? handler;
        lock (_gate)
        {
            if (_disposed || _currentSnapshot.Equals(next))
                return;
            _currentSnapshot = next;
            handler = SnapshotChanged;
        }

        handler?.Invoke(next);
    }

    bool IsDisposed
    {
        get
        {
            lock (_gate)
                return _disposed;
        }
    }

    static bool IsRecoverableMediaError(Exception ex) =>
        ex is COMException
            or UnauthorizedAccessException
            or InvalidOperationException
            or ObjectDisposedException
            or IOException
            or NotSupportedException;

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;

            DetachSessionLocked();
            if (_manager is not null)
            {
                try
                {
                    _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
                    _manager.SessionsChanged -= OnSessionsChanged;
                }
                catch (Exception ex) when (IsRecoverableMediaError(ex))
                {
                }
                _manager = null;
            }
        }

        try
        {
            _lifetimeCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _coalesceTimer.Dispose();
        _lifetimeCts.Dispose();
        _refreshLock.Dispose();
    }
}
