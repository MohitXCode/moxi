namespace Moxi.Core.Motion;

/// <summary>
/// Effective motion intensity resolved from user preferences and Windows reduced-motion state.
/// </summary>
public enum MotionMode
{
    Full = 0,
    Subtle = 1,
    Off = 2,
}

/// <summary>
/// Centralized motion durations, travel distances, and pure easing functions for Moxi.
/// </summary>
public static class MotionTokens
{
    public const double NotchExpandMs = 240.0;
    public const double NotchCollapseMs = 190.0;
    public const double ContentEntranceMs = 140.0;
    public const double ContentExitMs = 90.0;
    public const double WidgetSwitchMs = 150.0;
    public const double NavSelectionMs = 120.0;
    public const double ButtonHoverMs = 100.0;
    public const double ButtonPressMs = 65.0;
    public const double ButtonReleaseMs = 110.0;
    public const double PopupEntranceMs = 130.0;
    public const double PopupExitMs = 90.0;
    public const double CopyConfirmationMs = 130.0;
    public const double ArtworkTransitionMs = 180.0;
    public const double AdaptiveSizeMs = 180.0;

    public const double WidgetSwitchTravelDip = 6.0;
    private const double SubtleDurationScale = 0.55;
    private const double SubtleTravelScale = 0.50;
    private const double MinProportionalRatio = 0.25;

    /// <summary>
    /// Resolves the effective <see cref="MotionMode"/> from settings and OS reduced-motion state.
    /// </summary>
    public static MotionMode ResolveMode(string? configuredMode, bool respectSystemReducedMotion, bool systemReduceMotion)
    {
        if (string.Equals(configuredMode, "Off", StringComparison.OrdinalIgnoreCase)
            || (respectSystemReducedMotion && systemReduceMotion))
        {
            return MotionMode.Off;
        }

        if (string.Equals(configuredMode, "Subtle", StringComparison.OrdinalIgnoreCase))
        {
            return MotionMode.Subtle;
        }

        return MotionMode.Full;
    }

    /// <summary>
    /// Computes the effective transition duration in milliseconds for a given mode and travel ratio.
    /// </summary>
    public static double ResolveDurationMs(double baseMs, MotionMode mode, double travelRatio = 1.0)
    {
        if (mode == MotionMode.Off || baseMs <= 0)
        {
            return 0.0;
        }

        var clampedRatio = Math.Clamp(travelRatio, MinProportionalRatio, 1.0);
        var duration = baseMs * clampedRatio;
        if (mode == MotionMode.Subtle)
        {
            duration *= SubtleDurationScale;
        }

        return Math.Max(40.0, duration);
    }

    /// <summary>
    /// Computes effective positional travel in DIPs for the active motion mode.
    /// </summary>
    public static double ResolveTravelDip(double baseDip, MotionMode mode) => mode switch
    {
        MotionMode.Off => 0.0,
        MotionMode.Subtle => baseDip * SubtleTravelScale,
        _ => baseDip,
    };

    /// <summary>
    /// Cubic ease-out with exact endpoint guarantees and zero overshoot.
    /// </summary>
    public static double EaseOutCubic(double t)
    {
        if (t <= 0.0)
        {
            return 0.0;
        }

        if (t >= 1.0)
        {
            return 1.0;
        }

        var inv = 1.0 - t;
        return 1.0 - (inv * inv * inv);
    }

    /// <summary>
    /// Cubic ease-in-out with exact endpoint guarantees and zero overshoot.
    /// </summary>
    public static double EaseInOutCubic(double t)
    {
        if (t <= 0.0)
        {
            return 0.0;
        }

        if (t >= 1.0)
        {
            return 1.0;
        }

        return t < 0.5
            ? 4.0 * t * t * t
            : 1.0 - (Math.Pow((-2.0 * t) + 2.0, 3.0) / 2.0);
    }
}
