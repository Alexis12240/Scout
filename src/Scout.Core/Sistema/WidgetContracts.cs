using System.Collections.ObjectModel;

namespace Scout.Core;

public enum MediaPlaybackState
{
    Unknown = 0,
    Closed = 1,
    Opened = 2,
    Changing = 3,
    Stopped = 4,
    Playing = 5,
    Paused = 6
}

/// <param name="MeasuredAt">When the application was at <paramref name="Position"/>, not when the news arrived. Empty if it does not say.</param>
/// <param name="Rate">How fast it plays: 1 is normal, 1.5 a podcast in a hurry.</param>
public sealed record NowPlayingSnapshot(
    bool IsAvailable,
    string SourceAppId,
    string SourceDisplayName,
    string Title,
    string Artist,
    string Album,
    MediaPlaybackState PlaybackState,
    bool CanPlayPause,
    bool CanNext,
    bool CanPrevious,
    TimeSpan Position,
    TimeSpan Duration,
    byte[]? ThumbnailBytes = null,
    bool CanSeek = false,
    DateTimeOffset MeasuredAt = default,
    double Rate = 1.0)
{
    public static readonly NowPlayingSnapshot Empty = new(
        IsAvailable: false,
        SourceAppId: "",
        SourceDisplayName: "",
        Title: "",
        Artist: "",
        Album: "",
        PlaybackState: MediaPlaybackState.Unknown,
        CanPlayPause: false,
        CanNext: false,
        CanPrevious: false,
        Position: TimeSpan.Zero,
        Duration: TimeSpan.Zero,
        ThumbnailBytes: null);

    public bool IsPlaying => IsAvailable && PlaybackState == MediaPlaybackState.Playing;

    public bool HasTrackMetadata =>
        IsAvailable && (!string.IsNullOrWhiteSpace(Title) || !string.IsNullOrWhiteSpace(Artist));

    public bool Equals(NowPlayingSnapshot? other)
    {
        if (ReferenceEquals(this, other))
            return true;
        if (other is null)
            return false;

        return IsAvailable == other.IsAvailable
            && string.Equals(SourceAppId, other.SourceAppId, StringComparison.Ordinal)
            && string.Equals(SourceDisplayName, other.SourceDisplayName, StringComparison.Ordinal)
            && string.Equals(Title, other.Title, StringComparison.Ordinal)
            && string.Equals(Artist, other.Artist, StringComparison.Ordinal)
            && string.Equals(Album, other.Album, StringComparison.Ordinal)
            && PlaybackState == other.PlaybackState
            && CanPlayPause == other.CanPlayPause
            && CanNext == other.CanNext
            && CanPrevious == other.CanPrevious
            && CanSeek == other.CanSeek
            && Position == other.Position
            && Duration == other.Duration
            && MeasuredAt == other.MeasuredAt
            && Rate == other.Rate
            && BytesEqual(ThumbnailBytes, other.ThumbnailBytes);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(IsAvailable);
        hash.Add(SourceAppId, StringComparer.Ordinal);
        hash.Add(SourceDisplayName, StringComparer.Ordinal);
        hash.Add(Title, StringComparer.Ordinal);
        hash.Add(Artist, StringComparer.Ordinal);
        hash.Add(Album, StringComparer.Ordinal);
        hash.Add(PlaybackState);
        hash.Add(CanPlayPause);
        hash.Add(CanNext);
        hash.Add(CanPrevious);
        hash.Add(CanSeek);
        hash.Add(Position);
        hash.Add(Duration);
        hash.Add(MeasuredAt);
        hash.Add(Rate);
        if (ThumbnailBytes is { Length: > 0 } bytes)
        {
            hash.Add(bytes.Length);
            hash.Add(bytes[0]);
            hash.Add(bytes[bytes.Length / 2]);
            hash.Add(bytes[^1]);
        }
        return hash.ToHashCode();
    }

    static bool BytesEqual(byte[]? left, byte[]? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null)
            return false;
        return left.AsSpan().SequenceEqual(right);
    }
}

public sealed record HardwareLevelsSnapshot
{
    public static readonly HardwareLevelsSnapshot Unavailable = new(0, false, false, 0, false);

    readonly int _volumePercent;
    readonly int _brightnessPercent;

    public HardwareLevelsSnapshot(
        int volumePercent,
        bool isMuted,
        bool volumeAvailable,
        int brightnessPercent,
        bool brightnessAvailable)
    {
        _volumePercent = WidgetMath.ClampPercent(volumePercent);
        IsMuted = isMuted;
        VolumeAvailable = volumeAvailable;
        _brightnessPercent = WidgetMath.ClampPercent(brightnessPercent);
        BrightnessAvailable = brightnessAvailable;
    }

    public int VolumePercent
    {
        get => _volumePercent;
        init => _volumePercent = WidgetMath.ClampPercent(value);
    }

    public bool IsMuted { get; init; }

    public bool VolumeAvailable { get; init; }

    public int BrightnessPercent
    {
        get => _brightnessPercent;
        init => _brightnessPercent = WidgetMath.ClampPercent(value);
    }

    public bool BrightnessAvailable { get; init; }
}

public sealed record WebWidgetDescriptor(
    string Id,
    string Title,
    string Url,
    string IconKey,
    int UnloadAfterIdleSeconds = WebWidgetCatalog.DefaultUnloadAfterIdleSeconds,
    bool IsOptIn = true);

public static class WebWidgetCatalog
{
    public const int DefaultUnloadAfterIdleSeconds = 180;
    public const int MinUnloadAfterIdleSeconds = 30;

    static readonly ReadOnlyCollection<WebWidgetDescriptor> CuratedPresets = Array.AsReadOnly(
    [
        new WebWidgetDescriptor(
            Id: "whatsapp-web",
            Title: "WhatsApp Web",
            Url: "https://web.whatsapp.com/",
            IconKey: "message-circle",
            UnloadAfterIdleSeconds: DefaultUnloadAfterIdleSeconds,
            IsOptIn: true),
        new WebWidgetDescriptor(
            Id: "apple-music-web",
            Title: "Apple Music",
            Url: "https://music.apple.com/",
            IconKey: "music",
            UnloadAfterIdleSeconds: DefaultUnloadAfterIdleSeconds,
            IsOptIn: true),
        new WebWidgetDescriptor(
            Id: "spotify-web",
            Title: "Spotify",
            Url: "https://open.spotify.com/",
            IconKey: "music",
            UnloadAfterIdleSeconds: DefaultUnloadAfterIdleSeconds,
            IsOptIn: true),
        new WebWidgetDescriptor(
            Id: "google-calendar",
            Title: "Google Calendar",
            Url: "https://calendar.google.com/",
            IconKey: "calendar",
            UnloadAfterIdleSeconds: DefaultUnloadAfterIdleSeconds,
            IsOptIn: true),
        new WebWidgetDescriptor(
            Id: "outlook-calendar",
            Title: "Outlook Calendar",
            Url: "https://outlook.live.com/calendar/",
            IconKey: "calendar",
            UnloadAfterIdleSeconds: DefaultUnloadAfterIdleSeconds,
            IsOptIn: true),
        new WebWidgetDescriptor(
            Id: "youtube-music",
            Title: "YouTube Music",
            Url: "https://music.youtube.com/",
            IconKey: "music",
            UnloadAfterIdleSeconds: DefaultUnloadAfterIdleSeconds,
            IsOptIn: true)
    ]);

    public static IReadOnlyList<WebWidgetDescriptor> Presets => CuratedPresets;

    public static WebWidgetDescriptor? FindById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        var trimmed = id.Trim();
        foreach (var preset in CuratedPresets)
        {
            if (string.Equals(preset.Id, trimmed, StringComparison.OrdinalIgnoreCase))
                return preset;
        }
        return null;
    }

    public static bool IsAllowedWidgetUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return false;

        return string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(uri.Host);
    }

    /// <summary>Returns only curated presets explicitly opted into by the user, deduplicated
    /// in user order. Web widgets are strictly opt-in and never enabled by default.</summary>
    public static IReadOnlyList<WebWidgetDescriptor> ResolveEnabled(IEnumerable<string>? optedInIds)
    {
        if (optedInIds is null)
            return [];

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<WebWidgetDescriptor>();
        foreach (var id in optedInIds)
        {
            var preset = FindById(id);
            if (preset is not null && seen.Add(preset.Id))
                result.Add(preset);
        }
        return result;
    }
}

public static class WidgetMath
{
    public static int ClampPercent(int value) => Math.Clamp(value, 0, 100);

    public static int ClampPercent(double value)
    {
        if (double.IsNaN(value) || double.IsNegativeInfinity(value))
            return 0;
        if (double.IsPositiveInfinity(value))
            return 100;

        return (int)Math.Round(Math.Clamp(value, 0.0, 100.0), MidpointRounding.AwayFromZero);
    }

    public static float PercentToScalar(int percent) => ClampPercent(percent) / 100f;

    public static int ScalarToPercent(float scalar) =>
        float.IsNaN(scalar) ? 0 : ClampPercent((double)scalar * 100.0);

    public static string FormatMediaTime(TimeSpan time)
    {
        if (time <= TimeSpan.Zero)
            return "0:00";

        var wholeSeconds = (long)Math.Floor(time.TotalSeconds);
        var hours = wholeSeconds / 3600;
        var minutes = (wholeSeconds % 3600) / 60;
        var seconds = wholeSeconds % 60;

        return hours > 0
            ? $"{hours}:{minutes:D2}:{seconds:D2}"
            : $"{minutes}:{seconds:D2}";
    }

    public static string FriendlyMediaAppName(string? sourceAppId)
    {
        if (string.IsNullOrWhiteSpace(sourceAppId))
            return "";

        var raw = sourceAppId.Trim();
        var lower = raw.ToLowerInvariant();

        if (lower.Contains("applemusic", StringComparison.Ordinal) || lower.Contains("apple.music", StringComparison.Ordinal))
            return "Apple Music";
        if (lower.Contains("itunes", StringComparison.Ordinal))
            return "iTunes";
        if (lower.Contains("spotify", StringComparison.Ordinal))
            return "Spotify";
        if (lower.Contains("music.youtube", StringComparison.Ordinal) || lower.Contains("youtubemusic", StringComparison.Ordinal))
            return "YouTube Music";
        if (lower.Contains("msedge", StringComparison.Ordinal) || lower.Contains("microsoftedge", StringComparison.Ordinal))
            return "Microsoft Edge";
        if (lower.Contains("chrome", StringComparison.Ordinal))
            return "Google Chrome";
        if (lower.Contains("firefox", StringComparison.Ordinal) || lower.Contains("308046b0af4a39cb", StringComparison.Ordinal))
            return "Firefox";
        if (lower.Contains("brave", StringComparison.Ordinal))
            return "Brave";
        if (lower.Contains("opera", StringComparison.Ordinal))
            return "Opera";
        if (lower.Contains("vivaldi", StringComparison.Ordinal))
            return "Vivaldi";
        if (lower.Contains("thebrowsercompany.arc", StringComparison.Ordinal) || lower.EndsWith("arc.exe", StringComparison.Ordinal))
            return "Arc";
        if (lower.Contains("vlc", StringComparison.Ordinal))
            return "VLC";
        if (lower.Contains("zunemusic", StringComparison.Ordinal)
            || lower.Contains("windowsmediaplayer", StringComparison.Ordinal)
            || lower.Contains("wmplayer", StringComparison.Ordinal))
            return "Media Player";
        if (lower.Contains("foobar2000", StringComparison.Ordinal))
            return "foobar2000";
        if (lower.Contains("tidal", StringComparison.Ordinal))
            return "TIDAL";
        if (lower.Contains("amazonmusic", StringComparison.Ordinal) || lower.Contains("amazon.music", StringComparison.Ordinal))
            return "Amazon Music";
        if (lower.Contains("deezer", StringComparison.Ordinal))
            return "Deezer";

        // Fallback: clean AUMID / executable path into a readable label.
        var name = raw;
        var bang = name.IndexOf('!');
        if (bang > 0)
            name = name[..bang];

        var slash = Math.Max(name.LastIndexOf('\\'), name.LastIndexOf('/'));
        if (slash >= 0 && slash + 1 < name.Length)
            name = name[(slash + 1)..];

        var underscore = name.IndexOf('_');
        if (underscore > 0)
            name = name[..underscore];

        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];

        var dot = name.LastIndexOf('.');
        if (dot >= 0 && dot + 1 < name.Length)
            name = name[(dot + 1)..];

        return name.Replace('-', ' ').Trim();
    }
}
