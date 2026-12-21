namespace Moxi.Core.Media;

/// <summary>
/// Centralizes lifecycle rules deciding when decorative media animations and progress timers may run.
/// Keeps visibility, system suspension, display power-off, and reduced-motion behavior deterministic and testable.
/// </summary>
public static class MediaActivityPolicy
{
    public static bool ShouldAnimatePlaybackBars(
        bool isVisible,
        bool isSystemSuspended,
        bool isDisplayOn,
        bool hasActiveMedia,
        bool isPlaying,
        bool isExpandedOrExpanding,
        bool reduceMotion) =>
        isVisible
        && !isSystemSuspended
        && isDisplayOn
        && hasActiveMedia
        && isPlaying
        && !isExpandedOrExpanding
        && !reduceMotion;

    public static bool ShouldRunProgressTimer(
        bool isVisible,
        bool isSystemSuspended,
        bool isDisplayOn,
        bool hasActiveMedia,
        bool isPlaying,
        bool isExpandedOrExpanding) =>
        isVisible
        && !isSystemSuspended
        && isDisplayOn
        && hasActiveMedia
        && isPlaying
        && isExpandedOrExpanding;
}
