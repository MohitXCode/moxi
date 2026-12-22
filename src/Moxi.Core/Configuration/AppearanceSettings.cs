namespace Moxi.Core.Configuration;

/// <summary>
/// User-configurable appearance and personalization preferences for Moxi.
/// Defaults preserve Moxi's original near-black dynamic notch identity.
/// </summary>
public sealed record AppearanceSettings
{
    public const string DefaultAccentHex = "#8B9CFF";
    public const string DefaultBackgroundHex = "#050505";
    public const double DefaultBackgroundOpacity = 1.0;
    public const double MinBackgroundOpacity = 0.60;
    public const double MaxBackgroundOpacity = 1.00;

    public const int DefaultCollapsedWidth = 176;
    public const int MinCollapsedWidth = 136;
    public const int MaxCollapsedWidth = 260;

    public const int DefaultCollapsedHeight = 34;
    public const int MinCollapsedHeight = 28;
    public const int MaxCollapsedHeight = 48;

    public const int DefaultCollapsedCornerRadius = 16;
    public const int MinCollapsedCornerRadius = 8;
    public const int MaxCollapsedCornerRadius = 24;

    public const int DefaultExpandedCornerRadius = 26;
    public const int MinExpandedCornerRadius = 14;
    public const int MaxExpandedCornerRadius = 36;

    public const string DefaultMotionMode = "Default";

    public static readonly IReadOnlyList<(string Name, string Hex)> CuratedAccents =
    [
        ("Periwinkle", "#8B9CFF"),
        ("Mint", "#66D9B3"),
        ("Sky", "#6BB8FF"),
        ("Amber", "#EAB96A"),
        ("Coral", "#F08080"),
        ("Silver", "#D4D4D8"),
    ];

    public string AccentColorHex { get; init; } = DefaultAccentHex;

    public string NotchBackgroundHex { get; init; } = DefaultBackgroundHex;

    public double NotchBackgroundOpacity { get; init; } = DefaultBackgroundOpacity;

    public int CollapsedWidth { get; init; } = DefaultCollapsedWidth;

    public int CollapsedHeight { get; init; } = DefaultCollapsedHeight;

    public int CollapsedCornerRadius { get; init; } = DefaultCollapsedCornerRadius;

    public int ExpandedCornerRadius { get; init; } = DefaultExpandedCornerRadius;

    /// <summary>Gets the motion intensity preference (Default, Subtle, or Off).</summary>
    public string MotionMode { get; init; } = DefaultMotionMode;
}
