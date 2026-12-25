namespace Moxi.Core.Configuration;

/// <summary>
/// User-configurable appearance and personalization preferences for Moxi.
/// Defaults preserve Moxi's original near-black dynamic notch identity.
/// </summary>
public sealed record AppearanceSettings
{
    public const string DefaultAccentHex = "#7A97FF";
    public const string DefaultBackgroundHex = "#07080A";
    public const double DefaultBackgroundOpacity = 1.0;
    public const double MinBackgroundOpacity = 0.60;
    public const double MaxBackgroundOpacity = 1.00;

    public const int DefaultCollapsedWidth = 164;
    public const int MinCollapsedWidth = 136;
    public const int MaxCollapsedWidth = 268;

    public const int DefaultCollapsedHeight = 34;
    public const int MinCollapsedHeight = 28;
    public const int MaxCollapsedHeight = 48;

    public const int DefaultCollapsedCornerRadius = 16;
    public const int MinCollapsedCornerRadius = 8;
    public const int MaxCollapsedCornerRadius = 24;

    public const int DefaultExpandedCornerRadius = 24;
    public const int MinExpandedCornerRadius = 14;
    public const int MaxExpandedCornerRadius = 36;

    public const string DefaultMotionMode = "Default";

    public static readonly IReadOnlyList<(string Name, string Hex)> CuratedAccents =
    [
        ("Periwinkle", "#7A97FF"),
        ("Electric Blue", "#4361EE"),
        ("Mint", "#4ADE80"),
        ("Sky", "#6BB8FF"),
        ("Amber", "#EAB96A"),
        ("Coral", "#FB7185"),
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

    /// <summary>
    /// Gets a value indicating whether active media track titles are shown in the collapsed notch.
    /// Defaults to <c>false</c> to protect user privacy during screen sharing.
    /// </summary>
    public bool ShowCollapsedMediaTitle { get; init; }
}
