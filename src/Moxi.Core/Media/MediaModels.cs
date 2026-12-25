namespace Moxi.Core.Media;

/// <summary>
/// Normalized playback state reported by a system media session.
/// </summary>
public enum MediaPlaybackState
{
    None,
    Playing,
    Paused,
    Stopped,
}

/// <summary>
/// Capabilities supported by the active media session.
/// </summary>
public sealed record MediaCapabilities(
    bool CanPlayPause,
    bool CanSkipNext,
    bool CanSkipPrevious,
    bool CanSeek)
{
    public static MediaCapabilities None { get; } = new(false, false, false, false);
}

/// <summary>
/// Immutable metadata and timeline snapshot for the active media item.
/// </summary>
public sealed record MediaTrack(
    string Title,
    string Artist,
    string SourceName,
    byte[]? ArtworkBytes,
    string? AccentHex,
    TimeSpan Duration,
    TimeSpan Position,
    DateTimeOffset PositionUpdatedAtUtc)
{
    public bool HasKnownDuration => Duration > TimeSpan.Zero;
}

/// <summary>
/// Complete snapshot of an active media session.
/// </summary>
public sealed record MediaSessionSnapshot(
    string SessionId,
    MediaPlaybackState State,
    MediaTrack? Track,
    MediaCapabilities Capabilities)
{
    public static MediaSessionSnapshot Empty { get; } =
        new(string.Empty, MediaPlaybackState.None, null, MediaCapabilities.None);

    public bool HasActiveSession => State != MediaPlaybackState.None && Track is not null;
}

/// <summary>
/// Lightweight summary used when multiple media sessions are active.
/// </summary>
public sealed record MediaSessionSummary(
    string SessionId,
    string SourceName,
    MediaPlaybackState State,
    bool IsCurrent,
    string TrackTitle = "");
