namespace Scout.Core;

/// <summary>Keeps the cover of the song that is playing. Players report their position every
/// few seconds, and each report used to read the cover again (whole each time, also
/// with Scout hidden). The cover is read when the song changes, when the player says its data
/// changed, when there was none, and now and then for players that change it without saying.</summary>
public sealed class TrackCover(TimeProvider? timeProvider = null)
{
    /// <summary>A player that swaps the cover silently is caught up with after this long.</summary>
    public static readonly TimeSpan Recheck = TimeSpan.FromSeconds(30);
    readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    readonly object gate = new();
    (string App, string Title, string Artist, string Album) track;
    byte[]? bytes;
    long readAt, announced, readAnnouncement;

    /// <summary>The player announced new data; it may arrive on any thread.</summary>
    public void Announce() { lock (gate) announced++; }

    /// <summary>The cover kept for this song, or a call to <paramref name="read"/>.</summary>
    public async Task<byte[]?> GetAsync(string app, string title, string artist, string album, Func<Task<byte[]?>> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var current = (app, title, artist, album);
        long announcement;
        lock (gate)
        {
            if (bytes is not null && track == current && readAnnouncement == announced && clock.GetElapsedTime(readAt) < Recheck)
                return bytes;
            announcement = announced;
        }
        var fresh = await read().ConfigureAwait(false);
        lock (gate)
        {
            // Data announced while reading leaves the older number, so the next call reads again.
            // The same song keeps the cover it had when its player, on pausing or changing page, stops giving it.
            bool same = track == current;
            track = current;
            // An equal cover keeps its array: nothing downstream has to compare or draw it again.
            if (fresh is null ? !same : bytes is null || !bytes.AsSpan().SequenceEqual(fresh)) bytes = fresh;
            readAt = clock.GetTimestamp();
            readAnnouncement = announcement;
            return bytes;
        }
    }

    /// <summary>Nothing is playing: the picture is let go.</summary>
    public void Clear() { lock (gate) { bytes = null; track = default; } }
}
