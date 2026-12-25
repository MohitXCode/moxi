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
    bool IsTimerAccentRunning,
    bool IsNarrowConstrained);

/// <summary>
/// Resolves adaptive collapsed notch layout, width categories, narrow-display fallbacks,
/// and media-title privacy rules.
/// </summary>
public static class CollapsedPresentationPolicy
{
    public const double TimerOnlyMinWidth = 176.0;
    public const double CombinedPrivateMinWidth = 168.0;
    public const double CompactMarginThresholdWidth = 156.0;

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
        var isNarrow = clampedWidth < desiredWidth - 0.5;
        var showMedia = input.HasActiveMedia;
        var showTimer = input.HasActiveTimer;

        // Content-priority fallbacks when constrained below standard adaptive widths:
        // 1. Combined: >=236 DIP allows title; >=180 DIP drops title; >=148 DIP drops artwork; <148 DIP keeps timer + status only.
        // 2. Media-only: >=156 DIP allows artwork + (title or clock) + status; 132..155 DIP drops artwork & title; <132 DIP keeps clock + status.
        // 3. Timer-only: >=160 DIP shows timer + status label; <160 DIP hides status label to preserve tabular countdown.
        var showMediaArtwork = showMedia && (!showTimer
            ? clampedWidth >= 156.0
            : clampedWidth >= 148.0);
        var showMediaTitle = showMedia
            && input.ShowMediaTitle
            && safeTitle.Length > 0
            && (!showTimer ? clampedWidth >= 156.0 : clampedWidth >= 236.0);
        var showClock = !showTimer && (!showMedia || !showMediaTitle);
        var showTimerStatusLabel = showTimer && !showMedia && clampedWidth >= 160.0;
        var timerLabel = !showTimerStatusLabel
            ? string.Empty
            : (!input.IsTimerRunning ? "PAUSED" : (input.IsTimerBreak ? "BREAK" : "FOCUS"));

        return new CollapsedPresentationSpec(
            ActivityKind: kind,
            TargetWidth: clampedWidth,
            ShowClock: showClock,
            ShowMediaArtwork: showMediaArtwork,
            ShowMediaTitle: showMediaTitle,
            SafeMediaTitle: showMediaTitle ? safeTitle : string.Empty,
            ShowPlaybackBars: showMedia && input.IsMediaPlaying,
            ShowMediaPausedGlyph: showMedia && !input.IsMediaPlaying,
            ShowTimer: showTimer,
            TimerStatusLabel: timerLabel,
            IsTimerAccentRunning: showTimer && input.IsTimerRunning,
            IsNarrowConstrained: isNarrow || clampedWidth < CompactMarginThresholdWidth);
    }
}
