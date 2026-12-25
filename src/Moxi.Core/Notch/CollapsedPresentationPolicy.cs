namespace Moxi.Core.Notch;

/// <summary>
/// Discrete activity state of the collapsed Moxi notch.
/// </summary>
public enum CollapsedActivityKind
{
    Idle = 0,
    MediaPlaying = 1,
    MediaPaused = 2,
    TimerRunning = 3,
    TimerPaused = 4,
    CombinedPlaying = 5,
    CombinedPaused = 6,
}

/// <summary>
/// Pure inputs required to resolve the collapsed notch presentation and stable width category.
/// </summary>
public readonly record struct CollapsedPresentationInput(
    double BaseCollapsedWidth,
    double MaxDisplayWidth,
    bool HasActiveMedia,
    bool IsMediaPlaying,
    bool ShowMediaTitle,
    string? MediaTitle,
    bool HasActiveTimer,
    bool IsTimerRunning,
    bool IsTimerBreak);

/// <summary>
/// Deterministic collapsed presentation output avoiding per-tick or per-character width jitter.
/// </summary>
public readonly record struct CollapsedPresentationSpec(
    CollapsedActivityKind ActivityKind,
    double TargetWidth,
    bool ShowClock,
    bool ShowMediaArtwork,
    bool ShowMediaTitle,
    string SafeMediaTitle,
    bool ShowPlaybackBars,
    bool ShowMediaPausedGlyph,
    bool ShowTimer,
    string TimerStatusLabel,
    bool IsTimerAccentRunning);

/// <summary>
/// Resolves adaptive collapsed notch layout, width categories, and media-title privacy rules.
/// </summary>
public static class CollapsedPresentationPolicy
{
    public const double TimerOnlyMinWidth = 176.0;
    public const double CombinedPrivateMinWidth = 196.0;

    public static CollapsedPresentationSpec Resolve(CollapsedPresentationInput input)
    {
        var baseW = Math.Max(40.0, input.BaseCollapsedWidth);
        var maxW = input.MaxDisplayWidth > 0 && !double.IsNaN(input.MaxDisplayWidth) && !double.IsInfinity(input.MaxDisplayWidth)
            ? Math.Max(40.0, input.MaxDisplayWidth)
            : NotchGeometrySpec.AdaptiveCombinedMaxWidth;

        var safeTitle = input.ShowMediaTitle && !string.IsNullOrWhiteSpace(input.MediaTitle)
            ? input.MediaTitle.Trim()
            : string.Empty;

        CollapsedActivityKind kind;
        double desiredWidth;

        if (input.HasActiveMedia && input.HasActiveTimer)
        {
            kind = input.IsMediaPlaying ? CollapsedActivityKind.CombinedPlaying : CollapsedActivityKind.CombinedPaused;
            desiredWidth = input.ShowMediaTitle
                ? Math.Max(baseW, NotchGeometrySpec.AdaptiveCombinedMaxWidth)
                : Math.Max(baseW, CombinedPrivateMinWidth);
        }
        else if (input.HasActiveMedia)
        {
            kind = input.IsMediaPlaying ? CollapsedActivityKind.MediaPlaying : CollapsedActivityKind.MediaPaused;
            desiredWidth = input.ShowMediaTitle
                ? Math.Max(baseW, NotchGeometrySpec.AdaptiveMediaMaxWidth)
                : baseW;
        }
        else if (input.HasActiveTimer)
        {
            kind = input.IsTimerRunning ? CollapsedActivityKind.TimerRunning : CollapsedActivityKind.TimerPaused;
            desiredWidth = Math.Max(baseW, TimerOnlyMinWidth);
        }
        else
        {
            kind = CollapsedActivityKind.Idle;
            desiredWidth = baseW;
        }

        var clampedWidth = Math.Min(desiredWidth, maxW);
        var showMedia = input.HasActiveMedia;
        var showTimer = input.HasActiveTimer;
        var showClock = !showTimer && (!showMedia || !input.ShowMediaTitle);
        var timerLabel = !showTimer
            ? string.Empty
            : (!input.IsTimerRunning ? "PAUSED" : (input.IsTimerBreak ? "BREAK" : "FOCUS"));

        return new CollapsedPresentationSpec(
            ActivityKind: kind,
            TargetWidth: clampedWidth,
            ShowClock: showClock,
            ShowMediaArtwork: showMedia,
            ShowMediaTitle: showMedia && input.ShowMediaTitle && safeTitle.Length > 0,
            SafeMediaTitle: safeTitle,
            ShowPlaybackBars: showMedia && input.IsMediaPlaying,
            ShowMediaPausedGlyph: showMedia && !input.IsMediaPlaying,
            ShowTimer: showTimer,
            TimerStatusLabel: timerLabel,
            IsTimerAccentRunning: showTimer && input.IsTimerRunning);
    }
}
