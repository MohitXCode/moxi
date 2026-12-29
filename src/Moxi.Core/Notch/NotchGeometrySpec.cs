using Moxi.Core.Configuration;

namespace Moxi.Core.Notch;

/// <summary>
/// Pure, platform-agnostic geometric coordinates for Moxi's Signature top-edge notch silhouette.
/// </summary>
public readonly record struct NotchPoint(double X, double Y);

/// <summary>
/// Value-type specification of a symmetrical top-attached notch silhouette (zero heap allocation).
/// </summary>
public readonly record struct NotchGeometryMetrics(
    double BodyWidth,
    double Height,
    double CornerRadius,
    double ShoulderWidth,
    double TotalWidth,
    NotchPoint RightShoulderP1,
    NotchPoint RightShoulderP2,
    NotchPoint RightShoulderEnd,
    NotchPoint LeftShoulderP1,
    NotchPoint LeftShoulderP2,
    NotchPoint LeftShoulderEnd);

/// <summary>
/// Single source of truth for Signature notch geometry, adaptive collapsed bounds, and curve tangents.
/// References <see cref="AppearanceSettings"/> defaults directly so runtime and Core share one definition.
/// </summary>
public static class NotchGeometrySpec
{
    public const double DefaultHostWidthDip = 440.0;
    public const double DefaultHostHeightDip = 340.0;
    public const double DefaultShoulderWidth = 16.0;
    public const double DefaultCollapsedWidth = AppearanceSettings.DefaultCollapsedWidth;
    public const double DefaultCollapsedHeight = AppearanceSettings.DefaultCollapsedHeight;
    public const double DefaultCollapsedRadius = AppearanceSettings.DefaultCollapsedCornerRadius;
    public const double DefaultExpandedWidth = 380.0;
    public const double DefaultExpandedHeight = 224.0;
    public const double DefaultExpandedClipboardHeight = 304.0;
    public const double DefaultExpandedRadius = AppearanceSettings.DefaultExpandedCornerRadius;

    public const double AdaptiveCollapsedMinWidth = AppearanceSettings.DefaultCollapsedWidth;
    public const double AdaptiveMediaMaxWidth = 244.0;
    public const double AdaptiveCombinedMaxWidth = 268.0;

    /// <summary>
    /// Computes symmetrical Signature notch coordinates with G1-continuous concave shoulders
    /// (horizontal tangent at the top display edge and vertical tangent entering the notch wall).
    /// </summary>
    public static NotchGeometryMetrics CalculateSignatureGeometry(
        double bodyWidth,
        double height,
        double cornerRadius,
        double shoulderWidth = DefaultShoulderWidth)
    {
        var s = Math.Max(4.0, shoulderWidth);
        var w = Math.Max(s * 2.0, bodyWidth);
        var h = Math.Max(s + 8.0, height);
        var maxRadius = Math.Max(4.0, Math.Min(h - s, w / 2.0));
        var r = Math.Clamp(cornerRadius, 4.0, maxRadius);
        var totalWidth = w + (s * 2.0);

        // Cubic Bezier control points preserve horizontal tangent at y=0 and vertical tangent at x=totalWidth-s / x=s.
        var rightP1 = new NotchPoint(totalWidth - (s * 0.52), 0);
        var rightP2 = new NotchPoint(totalWidth - s, s * 0.42);
        var rightEnd = new NotchPoint(totalWidth - s, s);

        var leftP1 = new NotchPoint(s, s * 0.42);
        var leftP2 = new NotchPoint(s * 0.52, 0);
        var leftEnd = new NotchPoint(0, 0);

        return new NotchGeometryMetrics(
            BodyWidth: w,
            Height: h,
            CornerRadius: r,
            ShoulderWidth: s,
            TotalWidth: totalWidth,
            RightShoulderP1: rightP1,
            RightShoulderP2: rightP2,
            RightShoulderEnd: rightEnd,
            LeftShoulderP1: leftP1,
            LeftShoulderP2: leftP2,
            LeftShoulderEnd: leftEnd);
    }

    /// <summary>
    /// Computes deterministic bounded collapsed width for idle, media, timer, and combined states.
    /// <see cref="AppearanceSettings.MinCollapsedWidth"/> (136 DIP) governs user-configured minimums,
    /// while <see cref="AdaptiveCollapsedMinWidth"/> (164 DIP) is the Signature idle target.
    /// When <paramref name="maxAllowedWidth"/> is narrower than the preferred width, the result is
    /// safely clamped to fit the available display space.
    /// </summary>
    public static double ComputeAdaptiveCollapsedWidth(
        int preferredIdleWidth,
        bool hasMedia,
        bool hasTimer,
        double maxAllowedWidth = AdaptiveCombinedMaxWidth)
    {
        var safeMax = double.IsNaN(maxAllowedWidth) || double.IsInfinity(maxAllowedWidth)
            ? AdaptiveCombinedMaxWidth
            : Math.Max(40.0, maxAllowedWidth);
        var idle = Math.Clamp(preferredIdleWidth, AppearanceSettings.MinCollapsedWidth, AdaptiveCombinedMaxWidth);
        var target = (hasMedia, hasTimer) switch
        {
            (true, true) => Math.Max(idle, AdaptiveCombinedMaxWidth),
            (true, false) => Math.Max(idle, AdaptiveMediaMaxWidth),
            (false, true) => Math.Max(idle, 176.0),
            _ => idle,
        };

        return Math.Min(target, safeMax);
    }
}
