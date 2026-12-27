using System;
using Scout.Core;

namespace Scout.Glass;

/// <summary>How far the song is. Windows reports the position only now and then; in between it is worked out here.
/// No WPF: the island only sets the width of the line.</summary>
/// <param name="Position">Where the song was at <paramref name="MeasuredAt"/>.</param>
/// <param name="Duration">Zero for live radio.</param>
/// <param name="MeasuredAt">Milliseconds of a clock that never goes back.</param>
/// <param name="Rate">1 while it plays, 0 in pause.</param>
internal readonly record struct TrackLine(TimeSpan Position, TimeSpan Duration, long MeasuredAt, double Rate)
{
    /// <summary>Live radio, or an application that does not say how long the song is, has no line.</summary>
    internal bool Visible => Duration >= TimeSpan.FromSeconds(1);

    TimeSpan Where(long now) => Position + TimeSpan.FromMilliseconds(Math.Max(0, now - MeasuredAt)) * Rate;

    /// <summary>From 0 to 1.</summary>
    internal double At(long now) => Visible ? Math.Clamp(Where(now) / Duration, 0, 1) : 0;

    /// <summary>How often it is worth drawing: the time it takes to advance one pixel. Null when nothing moves.</summary>
    internal TimeSpan? Step(double pixels) => !Visible || Rate <= 0 || pixels <= 0
        ? null : TimeSpan.FromSeconds(Math.Clamp(Duration.TotalSeconds / Rate / pixels, .25, 2));

    /// <summary>
    /// The line after a new report. A change of title art or a pause repeats the last position the application gave,
    /// which may be old by now: when it is the same one, the line goes on from where it is instead of jumping back.
    /// </summary>
    internal static TrackLine Follow(TrackLine line, NowPlayingSnapshot before, NowPlayingSnapshot next, long now)
    {
        bool repeated = line.Visible && before.Position == next.Position && before.Duration == next.Duration
            && before.Title == next.Title && before.Artist == next.Artist && before.SourceAppId == next.SourceAppId;
        return new(repeated ? line.Where(now) : next.Position, next.Duration, now, next.IsPlaying ? 1 : 0);
    }
}
