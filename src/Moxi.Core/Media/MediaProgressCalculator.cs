namespace Moxi.Core.Media;

/// <summary>
/// Pure playback timeline estimation, seek clamping, and time-label formatting helpers.
/// </summary>
public static class MediaProgressCalculator
{
    public static TimeSpan EstimatePosition(MediaSessionSnapshot snapshot, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var track = snapshot.Track;
        if (track is null)
        {
            return TimeSpan.Zero;
        }

        var position = track.Position < TimeSpan.Zero ? TimeSpan.Zero : track.Position;
        if (snapshot.State == MediaPlaybackState.Playing && nowUtc > track.PositionUpdatedAtUtc)
        {
            position += nowUtc - track.PositionUpdatedAtUtc;
        }

        if (track.HasKnownDuration && position > track.Duration)
        {
            return track.Duration;
        }

        return position;
    }

    public static double CalculateFraction(TimeSpan position, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            return 0.0;
        }

        return Math.Clamp(position.TotalSeconds / duration.TotalSeconds, 0.0, 1.0);
    }

    public static TimeSpan ClampSeekTarget(TimeSpan target, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero || target <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        return target > duration ? duration : target;
    }

    public static TimeSpan FractionToPosition(double fraction, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        var clamped = Math.Clamp(fraction, 0.0, 1.0);
        return TimeSpan.FromSeconds(duration.TotalSeconds * clamped);
    }

    public static string FormatTime(TimeSpan value)
    {
        if (value < TimeSpan.Zero)
        {
            value = TimeSpan.Zero;
        }

        return value.TotalHours >= 1.0
            ? value.ToString(@"h\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture)
            : value.ToString(@"m\:ss", System.Globalization.CultureInfo.InvariantCulture);
    }
}
